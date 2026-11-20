using System.Text.Json;
using Hedges.Core.Domain;
using Hedges.Core.Persistence;
using Hedges.Core.StateMachine;
using Hedges.Ipc.Contracts;
using Hedges.Platform.Win32.Desktop;
using Hedges.Platform.Win32.Ipc;
using Hedges.Rendering.DComp;

namespace Hedges.Host;

/// <summary>
/// Multi-mode NativeAOT GUI executable (ADR-002):
/// - default: Resident desktop host (hedges-host.exe)
/// - --spike: Spike 2.0 Win10/Win11 24H2 Progman + DirectComposition validation harness
/// - --settings: Isolated on-demand Control Center process (exits to 0 MB idle RAM)
/// - --uninstall-restore: Headless native desktop restoration for WiX v5 MSI &amp; Portable Mode
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--uninstall-restore", StringComparison.OrdinalIgnoreCase)))
        {
            DesktopHostWindow.ForceRestoreNativeDesktopOnUninstall();
            return CliExitCodes.Success;
        }

        if (args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase)))
        {
            return RunSettingsMode();
        }

        bool spikeMode = args.Any(a => a.Equals("--spike", StringComparison.OrdinalIgnoreCase));
        return RunDesktopHostMode(spikeMode);
    }

    private static int RunSettingsMode()
    {
        using var mutex = new Mutex(initiallyOwned: true, HardenedNamedPipeServer.GetSettingsMutexName(), out bool createdNew);
        if (!createdNew)
            return CliExitCodes.Success;

        // Milestone 3 wires the native WebView2Loader.dll + [GeneratedComInterface] host window here (ADR-003).
        return CliExitCodes.Success;
    }

    private static int RunDesktopHostMode(bool spikeMode)
    {
        using var hostMutex = new Mutex(initiallyOwned: true, HardenedNamedPipeServer.GetHostMutexName(), out bool createdNew);
        if (!createdNew)
            return CliExitCodes.Success;

        var logPath = Path.Combine(AppContext.BaseDirectory, "spike-diagnostics.log");
        Action<string> log = msg =>
        {
            try { File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}"); }
            catch { }
        };
        if (spikeMode)
        {
            try { File.WriteAllText(logPath, $"=== Hedges Spike 2.0 Diagnostics ==={Environment.NewLine}"); }
            catch { }
        }

        var dataDir = ResolveDataDirectory();
        var store = new AtomicFileStore(dataDir);
        var loaded = store.LoadWorkspaceOrDefault();
        var workspace = loaded.Workspace;
        var stateMachine = new DesktopStateMachine();
        stateMachine.SetQuickHide(workspace.IsQuickHidden);

        using var desktopWindow = new DesktopHostWindow(log);
        using var dcomp = new DirectCompositionHost(log);

        desktopWindow.HostCreatedOrRecreated += hwnd =>
        {
            if (dcomp.InitializeForHwnd(hwnd) && spikeMode)
            {
                // Draw on the PRIMARY monitor (origin = -VirtualLeftPx, -VirtualTopPx inside the virtual-desktop host window)
                float primaryX = -desktopWindow.VirtualLeftPx + 80f;
                float primaryY = -desktopWindow.VirtualTopPx + 80f;
                dcomp.RenderSampleSpikeContainer(xPx: primaryX, yPx: primaryY, widthPx: 400, heightPx: 260, cornerRadiusPx: 14);

                // If there is a monitor left/above primary (negative virtual origin), also draw a second card there!
                if (desktopWindow.VirtualLeftPx < 0 || desktopWindow.VirtualTopPx < 0)
                {
                    dcomp.RenderSampleSpikeContainer(xPx: 80f, yPx: 80f, widthPx: 400, heightPx: 260, cornerRadiusPx: 14);
                }
            }
        };

        desktopWindow.ExplorerLost += () =>
        {
            log("ExplorerLost event received — releasing DComp resources.");
            dcomp.ReleaseDeviceResources();
        };

        if (!desktopWindow.CreateAndAttach())
        {
            log("CreateAndAttach returned false — exiting.");
            return CliExitCodes.RuntimeError;
        }

        // Live preview undo checkpoint bound to duplex Settings pipe session (Arch 04 §3.2).
        StyleProfile? activePreviewCheckpoint = null;

        var ipcServer = new HardenedNamedPipeServer(
            handler: (req, _) => Task.FromResult(DispatchIpc(req, workspace, stateMachine, store, ref activePreviewCheckpoint)),
            onSessionDisconnected: _ =>
            {
                if (activePreviewCheckpoint is not null)
                {
                    // Auto-revert uncommitted live preview if Settings crashes (FR-079, Arch 04 §3.2).
                    var idx = workspace.StyleProfiles.FindIndex(p => p.Id == activePreviewCheckpoint.Id);
                    if (idx >= 0) workspace.StyleProfiles[idx] = activePreviewCheckpoint;
                    activePreviewCheckpoint = null;
                }
            });

        ipcServer.Start();

        using var readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, HardenedNamedPipeServer.GetHostReadyEventName());
        readyEvent.Set();

        // Standard Win32 STA message pump runs on Thread 1 until WM_QUIT.
        DesktopHostWindow.RunMessageLoop();

        ipcServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return CliExitCodes.Success;
    }

    private static JsonRpcResponse DispatchIpc(
        JsonRpcRequest req,
        Workspace workspace,
        DesktopStateMachine stateMachine,
        AtomicFileStore store,
        ref StyleProfile? previewCheckpoint)
    {
        switch (req.Method)
        {
            case IpcMethods.LayoutList:
            {
                var list = workspace.Layouts
                    .Select(l => new NamedSummaryDto(l.Id, l.Name, l.Id == workspace.ActiveLayoutId))
                    .ToList();
                var elem = JsonSerializer.SerializeToElement(list, IpcJsonContext.Default.ListNamedSummaryDto);
                return JsonRpcResponse.Ok(req.Id, elem);
            }
            case IpcMethods.LayoutApply:
            {
                var target = req.Params?.Deserialize(IpcJsonContext.Default.NamedTargetParams);
                var layout = target is not null ? workspace.FindLayoutByName(target.Name) : null;
                if (layout is null)
                    return JsonRpcResponse.Fail(req.Id, -32004, $"Layout '{target?.Name}' not found.", CliExitCodes.NotFound);

                workspace.ActiveLayoutId = layout.Id;
                if (layout.LinkedStyleProfileId.HasValue)
                    workspace.ActiveStyleProfileId = layout.LinkedStyleProfileId.Value;
                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.ProfileList:
            {
                var list = workspace.StyleProfiles
                    .Select(p => new NamedSummaryDto(p.Id, p.Name, p.Id == workspace.ActiveStyleProfileId))
                    .ToList();
                var elem = JsonSerializer.SerializeToElement(list, IpcJsonContext.Default.ListNamedSummaryDto);
                return JsonRpcResponse.Ok(req.Id, elem);
            }
            case IpcMethods.ProfileApply:
            {
                var target = req.Params?.Deserialize(IpcJsonContext.Default.NamedTargetParams);
                var profile = target is not null ? workspace.FindProfileByName(target.Name) : null;
                if (profile is null)
                    return JsonRpcResponse.Fail(req.Id, -32004, $"Style profile '{target?.Name}' not found.", CliExitCodes.NotFound);

                workspace.ActiveStyleProfileId = profile.Id;
                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.StatePrivacy:
            {
                var toggle = req.Params?.Deserialize(IpcJsonContext.Default.StateToggleParams);
                bool next = toggle?.Action switch
                {
                    "on" => true,
                    "off" => false,
                    _ => !workspace.PrivacyPolicy.StrictLockActive
                };
                workspace.PrivacyPolicy.Enabled = next || workspace.PrivacyPolicy.Enabled;
                workspace.PrivacyPolicy.StrictLockActive = next;
                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.StateQuickHide:
            {
                var toggle = req.Params?.Deserialize(IpcJsonContext.Default.StateToggleParams);
                switch (toggle?.Action)
                {
                    case "on": stateMachine.SetQuickHide(true); break;
                    case "off": stateMachine.SetQuickHide(false); break;
                    default: stateMachine.ToggleQuickHide(); break;
                }
                workspace.IsQuickHidden = stateMachine.IsUnderlyingQuickHidden;
                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.StatePeek:
            {
                if (stateMachine.IsPeeking) stateMachine.DismissPeek();
                else stateMachine.TriggerPeek();
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.PreviewBegin:
            {
                var active = workspace.StyleProfiles.FirstOrDefault(p => p.Id == workspace.ActiveStyleProfileId);
                previewCheckpoint = active is not null ? active with { } : null;
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.PreviewCommit:
            {
                previewCheckpoint = null;
                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.PreviewRevert:
            {
                var checkpoint = previewCheckpoint;
                if (checkpoint is not null)
                {
                    var idx = workspace.StyleProfiles.FindIndex(p => p.Id == checkpoint.Id);
                    if (idx >= 0) workspace.StyleProfiles[idx] = checkpoint;
                    previewCheckpoint = null;
                }
                return JsonRpcResponse.Ok(req.Id);
            }
            default:
                return JsonRpcResponse.Fail(req.Id, -32601, $"Method '{req.Method}' not implemented yet.", CliExitCodes.RuntimeError);
        }
    }

    private static string ResolveDataDirectory()
    {
        var portableMarker = Path.Combine(AppContext.BaseDirectory, ".portable");
        if (File.Exists(portableMarker))
            return Path.Combine(AppContext.BaseDirectory, "data");

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Hedges");
    }
}
