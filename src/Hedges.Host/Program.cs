using System.Text.Json;
using Hedges.Core.Domain;
using Hedges.Core.Persistence;
using Hedges.Core.StateMachine;
using Hedges.Ipc.Contracts;
using Hedges.Platform.Win32.Desktop;
using Hedges.Platform.Win32.Display;
using Hedges.Platform.Win32.Input;
using Hedges.Platform.Win32.Ipc;
using Hedges.Platform.Win32.Shell;
using Hedges.Rendering.DComp;
using Hedges.Settings.Host;

namespace Hedges.Host;

/// <summary>
/// Multi-mode NativeAOT GUI executable (ADR-002):
/// - default: Interactive Desktop Organizer (hedges-host.exe)
/// - --spike: Minimal Spike 2.0 sample card harness
/// - --settings [--onboarding]: Isolated on-demand Control Center process (exits to 0 MB idle RAM)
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
            bool onboarding = args.Any(a => a.Equals("--onboarding", StringComparison.OrdinalIgnoreCase));
            return RunSettingsMode(onboarding);
        }

        bool spikeMode = args.Any(a => a.Equals("--spike", StringComparison.OrdinalIgnoreCase));
        return RunDesktopHostMode(spikeMode);
    }

    private static int RunSettingsMode(bool onboarding)
    {
        using var mutex = new Mutex(initiallyOwned: true, HardenedNamedPipeServer.GetSettingsMutexName(), out bool createdNew);
        if (!createdNew)
        {
            SettingsWindow.FocusExistingWindowIfOpen();
            return CliExitCodes.Success;
        }

        var logPath = Path.Combine(AppContext.BaseDirectory, "hedges-settings.log");
        Action<string> log = msg =>
        {
            try { File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}"); }
            catch { }
        };
        try { File.WriteAllText(logPath, $"=== Hedges Control Center Startup (onboarding={onboarding}) ==={Environment.NewLine}"); }
        catch { }

        try
        {
            return SettingsWindow.Run(onboarding, log);
        }
        catch (Exception ex)
        {
            log($"UNHANDLED EXCEPTION: {ex}");
            return CliExitCodes.RuntimeError;
        }
    }

    private static int RunDesktopHostMode(bool spikeMode)
    {
        using var hostMutex = new Mutex(initiallyOwned: true, HardenedNamedPipeServer.GetHostMutexName(), out bool createdNew);
        if (!createdNew)
            return CliExitCodes.Success;

        var logPath = Path.Combine(AppContext.BaseDirectory, "hedges-host.log");
        Action<string> log = msg =>
        {
            try { File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}"); }
            catch { }
        };
        try { File.WriteAllText(logPath, $"=== Hedges Host Startup ({(spikeMode ? "Spike" : "Interactive")}) ==={Environment.NewLine}"); }
        catch { }

        var dataDir = ResolveDataDirectory();
        var store = new AtomicFileStore(dataDir);
        var loaded = store.LoadWorkspaceOrDefault();
        var workspace = loaded.Workspace;
        var stateMachine = new DesktopStateMachine();
        stateMachine.SetQuickHide(workspace.IsQuickHidden);
        if (workspace.IsPaused) stateMachine.Pause();

        using var desktopWindow = new DesktopHostWindow(log);
        using var dcomp = new DirectCompositionHost(log);
        using var tray = new TrayIconService();
        using var hotkeys = new GlobalHotkeyService(log);
        var display = new DisplayTopologyService();

        using var controller = spikeMode
            ? null
            : new InteractiveDesktopController(workspace, stateMachine, store, desktopWindow, dcomp, display, tray, log);

        if (controller is not null)
            desktopWindow.RenderRequested += controller.RenderNow;

        desktopWindow.HostCreatedOrRecreated += hwnd =>
        {
            tray.Install(hwnd);
            if (!spikeMode) hotkeys.RegisterAll(hwnd, workspace.Hotkeys);
            if (!dcomp.InitializeForHwnd(hwnd)) return;

            if (spikeMode)
            {
                float primaryX = -desktopWindow.VirtualLeftPx + 80f;
                float primaryY = -desktopWindow.VirtualTopPx + 80f;
                dcomp.RenderSampleSpikeContainer(primaryX, primaryY, 400, 260, 14);
                if (desktopWindow.VirtualLeftPx < 0 || desktopWindow.VirtualTopPx < 0)
                    dcomp.RenderSampleSpikeContainer(80f, 80f, 400, 260, 14);
            }
            else if (controller is not null)
            {
                controller.BootstrapDesktopItemsIfEmpty();
                controller.RenderNow();
            }
        };

        desktopWindow.ExplorerLost += () =>
        {
            log("ExplorerLost received — releasing DComp resources.");
            hotkeys.UnregisterAll();
            dcomp.ReleaseDeviceResources();
        };

        if (!desktopWindow.CreateAndAttach())
        {
            log("CreateAndAttach returned false — exiting.");
            return CliExitCodes.RuntimeError;
        }

        StyleProfile? activePreviewCheckpoint = null;

        var ipcServer = new HardenedNamedPipeServer(
            handler: (req, ct) => desktopWindow.InvokeOnUiThreadAsync(() =>
            {
                var resp = DispatchIpc(req, workspace, stateMachine, store, desktopWindow, hotkeys, controller, ref activePreviewCheckpoint);
                if (!spikeMode) controller?.RenderNow();
                return resp;
            }, ct),
            onSessionDisconnected: _ => desktopWindow.PostUiAction(() =>
            {
                if (activePreviewCheckpoint is not null)
                {
                    var idx = workspace.StyleProfiles.FindIndex(p => p.Id == activePreviewCheckpoint.Id);
                    if (idx >= 0) workspace.StyleProfiles[idx] = activePreviewCheckpoint;
                    activePreviewCheckpoint = null;
                    if (!spikeMode) controller?.RenderNow();
                }
            }));

        ipcServer.Start();

        using var readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, HardenedNamedPipeServer.GetHostReadyEventName());
        readyEvent.Set();

        DesktopHostWindow.RunMessageLoop();

        ipcServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return CliExitCodes.Success;
    }

    private static JsonRpcResponse DispatchIpc(
        JsonRpcRequest req,
        Workspace workspace,
        DesktopStateMachine stateMachine,
        AtomicFileStore store,
        DesktopHostWindow desktopWindow,
        GlobalHotkeyService hotkeys,
        InteractiveDesktopController? controller,
        ref StyleProfile? previewCheckpoint)
    {
        var activeLayout = workspace.Layouts.FirstOrDefault(l => l.Id == workspace.ActiveLayoutId) ?? workspace.Layouts[0];
        var activeProfile = workspace.StyleProfiles.FirstOrDefault(p => p.Id == workspace.ActiveStyleProfileId) ?? workspace.StyleProfiles[0];

        switch (req.Method)
        {
            case IpcMethods.SettingsGetState:
            {
                var leaves = WorkspaceOperations.EnumerateAllLeafContainers(activeLayout).ToList();
                var portals = leaves.OfType<FolderPortal>()
                    .Select(p => new PortalSummaryDto(
                        p.Id, p.Title, p.RootPath, p.EffectivePath, p.BoundsDip.MonitorKey,
                        (int)p.BoundsDip.OffsetX, (int)p.BoundsDip.OffsetY, (int)p.BoundsDip.Width, (int)p.BoundsDip.Height))
                    .ToList();

                var snapshot = new ControlCenterSnapshotDto(
                    IsPaused: stateMachine.IsPaused,
                    IsQuickHidden: stateMachine.IsUnderlyingQuickHidden,
                    LaunchAtSignIn: StartupRegistryService.IsEnabled(),
                    IsPortableMode: StartupRegistryService.IsPortableMode(),
                    OnboardingCompleted: workspace.OnboardingCompleted,
                    ActiveLayoutName: activeLayout.Name,
                    ActivePageName: activeLayout.ActivePage.Name,
                    PageCount: activeLayout.Pages.Count,
                    HedgeCount: leaves.OfType<HedgeGroup>().Count(),
                    PortalCount: portals.Count,
                    Style: new ControlCenterStyleDto(
                        activeProfile.Id,
                        activeProfile.Name,
                        activeProfile.ThemeMode.ToString(),
                        activeProfile.Material.ToString(),
                        activeProfile.MaterialStrength,
                        activeProfile.CornerRadiusPx,
                        activeProfile.Opacity,
                        activeProfile.DefaultTabStyle.ToString(),
                        activeProfile.HideCloudBadges,
                        activeProfile.HideShortcutArrows,
                        activeProfile.AdaptiveFade.Enabled),
                    Privacy: new PrivacyUpdateParams(
                        workspace.PrivacyPolicy.Enabled,
                        workspace.PrivacyPolicy.StrictLockActive,
                        workspace.PrivacyPolicy.MaskFileNames,
                        workspace.PrivacyPolicy.MaskIconImages,
                        workspace.PrivacyPolicy.MaskContainerTitles,
                        workspace.PrivacyPolicy.UnmaskDuringPeek,
                        workspace.PrivacyPolicy.RevealTrigger.ToString()),
                    Hotkeys: new HotkeysUpdateParams(
                        workspace.Hotkeys.QuickHide,
                        workspace.Hotkeys.Peek,
                        workspace.Hotkeys.PrivacyToggle,
                        workspace.Hotkeys.GlobalQuickSearch,
                        workspace.Hotkeys.GlobalPagePrevious,
                        workspace.Hotkeys.GlobalPageNext),
                    Layouts: workspace.Layouts.Select(l => new NamedSummaryDto(l.Id, l.Name, l.Id == workspace.ActiveLayoutId)).ToList(),
                    Profiles: workspace.StyleProfiles.Select(p => new NamedSummaryDto(p.Id, p.Name, p.Id == workspace.ActiveStyleProfileId)).ToList(),
                    Portals: portals,
                    Rules: workspace.SortRules.OrderBy(r => r.PriorityOrder).Select(r => new SortRuleSummaryDto(
                        r.Id, r.Name, r.PriorityOrder, r.Enabled, string.Join(", ", r.Criteria.Extensions), r.TargetHedgeName, r.AutoCreateTarget)).ToList(),
                    Snapshots: controller?.ListSnapshots() ?? []);

                return JsonRpcResponse.Ok(req.Id, JsonSerializer.SerializeToElement(snapshot, IpcJsonContext.Default.ControlCenterSnapshotDto));
            }
            case IpcMethods.SettingsUpdateGeneral:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.GeneralSettingsUpdateParams);
                if (p is null) return JsonRpcResponse.Fail(req.Id, -32602, "Missing general settings payload.", CliExitCodes.InvalidArguments);

                if (p.LaunchAtSignIn.HasValue && StartupRegistryService.SetEnabled(p.LaunchAtSignIn.Value))
                    workspace.LaunchAtSignIn = p.LaunchAtSignIn.Value;
                if (p.OnboardingCompleted.HasValue)
                    workspace.OnboardingCompleted = p.OnboardingCompleted.Value;
                if (p.IsPaused.HasValue && controller is not null)
                    controller.SetPaused(p.IsPaused.Value);

                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.SettingsUpdatePrivacy:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.PrivacyUpdateParams);
                if (p is null) return JsonRpcResponse.Fail(req.Id, -32602, "Missing privacy payload.", CliExitCodes.InvalidArguments);

                workspace.PrivacyPolicy.Enabled = p.Enabled;
                workspace.PrivacyPolicy.StrictLockActive = p.StrictLockActive;
                workspace.PrivacyPolicy.MaskFileNames = p.MaskFileNames;
                workspace.PrivacyPolicy.MaskIconImages = p.MaskIconImages;
                workspace.PrivacyPolicy.MaskContainerTitles = p.MaskContainerTitles;
                workspace.PrivacyPolicy.UnmaskDuringPeek = p.UnmaskDuringPeek;
                if (Enum.TryParse<RevealTrigger>(p.RevealTrigger, true, out var rt))
                    workspace.PrivacyPolicy.RevealTrigger = rt;

                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.SettingsUpdateHotkeys:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.HotkeysUpdateParams);
                if (p is null) return JsonRpcResponse.Fail(req.Id, -32602, "Missing hotkeys payload.", CliExitCodes.InvalidArguments);

                workspace.Hotkeys.QuickHide = p.QuickHide;
                workspace.Hotkeys.Peek = p.Peek;
                workspace.Hotkeys.PrivacyToggle = p.PrivacyToggle;
                workspace.Hotkeys.GlobalQuickSearch = p.GlobalQuickSearch;
                workspace.Hotkeys.GlobalPagePrevious = p.GlobalPagePrevious;
                workspace.Hotkeys.GlobalPageNext = p.GlobalPageNext;
                hotkeys.RegisterAll(desktopWindow.Hwnd, workspace.Hotkeys);
                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.SettingsRuleUpsert:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.SortRuleUpsertParams);
                if (p is null || string.IsNullOrWhiteSpace(p.Name) || string.IsNullOrWhiteSpace(p.TargetHedgeName))
                    return JsonRpcResponse.Fail(req.Id, -32602, "Rule requires name and target Hedge.", CliExitCodes.InvalidArguments);

                var exts = (p.ExtensionsCsv ?? string.Empty)
                    .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(e => e.StartsWith('.') ? e : "." + e)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var existing = p.Id.HasValue ? workspace.SortRules.FirstOrDefault(r => r.Id == p.Id.Value) : null;
                if (existing is not null)
                {
                    existing.Name = p.Name.Trim();
                    existing.TargetHedgeName = p.TargetHedgeName.Trim();
                    existing.Enabled = p.Enabled;
                    existing.AutoCreateTarget = p.AutoCreateTarget;
                    existing.Criteria.Extensions = exts;
                }
                else
                {
                    workspace.SortRules.Add(new SortRule
                    {
                        Name = p.Name.Trim(),
                        PriorityOrder = workspace.SortRules.Count + 1,
                        Enabled = p.Enabled,
                        TargetHedgeName = p.TargetHedgeName.Trim(),
                        AutoCreateTarget = p.AutoCreateTarget,
                        Criteria = new RuleCriteria { Extensions = exts }
                    });
                }

                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.SettingsRuleDelete:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.IdTargetParams);
                if (p is null) return JsonRpcResponse.Fail(req.Id, -32602, "Missing rule ID.", CliExitCodes.InvalidArguments);
                workspace.SortRules.RemoveAll(r => r.Id == p.Id);
                store.SaveWorkspace(workspace);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.SettingsSnapshotCreate:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.SnapshotCreateParams);
                if (controller is null) return JsonRpcResponse.Fail(req.Id, -32000, "Interactive host required.", CliExitCodes.RuntimeError);
                var dto = controller.CreateManualSnapshot(p?.Label);
                return JsonRpcResponse.Ok(req.Id, JsonSerializer.SerializeToElement(dto, IpcJsonContext.Default.SnapshotSummaryDto));
            }
            case IpcMethods.SettingsSnapshotRestore:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.SnapshotRestoreParams);
                if (controller is null || p is null || !controller.RestoreSnapshotByFileName(p.FileName))
                    return JsonRpcResponse.Fail(req.Id, -32004, "Snapshot not found.", CliExitCodes.NotFound);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.SettingsOnboardingApply:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.OnboardingApplyParams);
                if (p is null) return JsonRpcResponse.Fail(req.Id, -32602, "Missing onboarding preset.", CliExitCodes.InvalidArguments);
                if (StartupRegistryService.SetEnabled(p.LaunchAtSignIn))
                    workspace.LaunchAtSignIn = p.LaunchAtSignIn;
                controller?.ApplyOnboardingPreset(p.Preset);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.SettingsExportBundle:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.BundlePathParams);
                if (p is null || string.IsNullOrWhiteSpace(p.Path))
                    return JsonRpcResponse.Fail(req.Id, -32602, "Missing bundle export path.", CliExitCodes.InvalidArguments);
                try
                {
                    var appVer = typeof(Program).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";
                    store.ExportPortableBundle(workspace, p.Path, appVer, DateTimeOffset.UtcNow);
                    var res = new BundleOperationResultDto(true, p.Path, $"Exported bundle to {p.Path}");
                    return JsonRpcResponse.Ok(req.Id, JsonSerializer.SerializeToElement(res, IpcJsonContext.Default.BundleOperationResultDto));
                }
                catch (Exception ex)
                {
                    return JsonRpcResponse.Fail(req.Id, -32000, ex.Message, CliExitCodes.RuntimeError);
                }
            }
            case IpcMethods.SettingsImportBundle:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.BundlePathParams);
                if (p is null || string.IsNullOrWhiteSpace(p.Path) || !File.Exists(p.Path))
                    return JsonRpcResponse.Fail(req.Id, -32004, "Bundle file not found.", CliExitCodes.NotFound);
                try
                {
                    controller?.CreateManualSnapshot("Auto Pre-Import Backup");
                    var imported = store.ImportPortableBundle(p.Path);
                    controller?.ReplaceWorkspaceContents(imported);
                    hotkeys.RegisterAll(desktopWindow.Hwnd, workspace.Hotkeys);
                    var res = new BundleOperationResultDto(true, p.Path, $"Imported bundle from {p.Path}");
                    return JsonRpcResponse.Ok(req.Id, JsonSerializer.SerializeToElement(res, IpcJsonContext.Default.BundleOperationResultDto));
                }
                catch (Exception ex)
                {
                    return JsonRpcResponse.Fail(req.Id, -32000, ex.Message, CliExitCodes.RuntimeError);
                }
            }
            case IpcMethods.PortalCreate:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.PortalCreateParams);
                if (p is null || string.IsNullOrWhiteSpace(p.Path))
                    return JsonRpcResponse.Fail(req.Id, -32602, "Missing portal create path.", CliExitCodes.InvalidArguments);

                if (controller is null)
                    return JsonRpcResponse.Fail(req.Id, -32000, "Portal creation requires interactive host mode.", CliExitCodes.RuntimeError);

                var created = controller.CreatePortalProgrammatically(p.Path, p.Monitor, p.X, p.Y, p.Width, p.Height, p.CreateDir);
                var dto = new PortalSummaryDto(
                    created.Id, created.Title, created.RootPath, created.EffectivePath, created.BoundsDip.MonitorKey,
                    (int)created.BoundsDip.OffsetX, (int)created.BoundsDip.OffsetY, (int)created.BoundsDip.Width, (int)created.BoundsDip.Height);
                return JsonRpcResponse.Ok(req.Id, JsonSerializer.SerializeToElement(dto, IpcJsonContext.Default.PortalSummaryDto));
            }
            case IpcMethods.PortalList:
            {
                var portals = WorkspaceOperations.EnumerateAllLeafContainers(activeLayout)
                    .OfType<FolderPortal>()
                    .Select(p => new PortalSummaryDto(
                        p.Id, p.Title, p.RootPath, p.EffectivePath, p.BoundsDip.MonitorKey,
                        (int)p.BoundsDip.OffsetX, (int)p.BoundsDip.OffsetY, (int)p.BoundsDip.Width, (int)p.BoundsDip.Height))
                    .ToList();
                return JsonRpcResponse.Ok(req.Id, JsonSerializer.SerializeToElement(portals, IpcJsonContext.Default.ListPortalSummaryDto));
            }
            case IpcMethods.PortalClose:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.PortalCloseParams);
                if (controller is null || p is null || !controller.ClosePortal(p.Id, p.Path))
                    return JsonRpcResponse.Fail(req.Id, -32004, "Portal not found.", CliExitCodes.NotFound);
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.RulesRun:
            {
                var p = req.Params?.Deserialize(IpcJsonContext.Default.RulesRunParams) ?? new RulesRunParams(false);
                var decisions = WorkspaceOperations.EvaluateAndApplyRules(
                    activeLayout, workspace, DateTimeOffset.UtcNow, p.DryRun);

                if (!p.DryRun && decisions.Count > 0)
                    store.SaveWorkspace(workspace);

                var moves = decisions.Select(d => new RuleMovePreviewDto(
                    d.Item.FileName, "Desktop", d.TargetHedgeName, d.MatchedRule.Name)).ToList();

                var resultDto = new RulesRunResultDto(p.DryRun, moves.Count, moves);
                return JsonRpcResponse.Ok(req.Id, JsonSerializer.SerializeToElement(resultDto, IpcJsonContext.Default.RulesRunResultDto));
            }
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
                controller?.StartWatchingAllPortals();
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
                if (controller is not null)
                    controller.TogglePeek();
                else if (stateMachine.IsPeeking)
                    stateMachine.DismissPeek();
                else
                    stateMachine.TriggerPeek();
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.PreviewBegin:
            {
                previewCheckpoint = activeProfile with { AdaptiveFade = activeProfile.AdaptiveFade with { } };
                return JsonRpcResponse.Ok(req.Id);
            }
            case IpcMethods.PreviewStylePatch:
            {
                var patch = req.Params?.Deserialize(IpcJsonContext.Default.StylePatchParams);
                if (patch is null)
                    return JsonRpcResponse.Fail(req.Id, -32602, "Invalid style patch payload.", CliExitCodes.InvalidArguments);

                if (patch.CornerRadiusPx.HasValue)
                    activeProfile.CornerRadiusPx = Math.Clamp(patch.CornerRadiusPx.Value, 0, 28);
                if (patch.Opacity.HasValue)
                    activeProfile.Opacity = Math.Clamp(patch.Opacity.Value, 0.25f, 1.0f);
                if (patch.MaterialStrength.HasValue)
                    activeProfile.MaterialStrength = Math.Clamp(patch.MaterialStrength.Value, 0f, 1.0f);
                if (!string.IsNullOrWhiteSpace(patch.ThemeMode) && Enum.TryParse<ThemeMode>(patch.ThemeMode, true, out var tm))
                    activeProfile.ThemeMode = tm;
                if (!string.IsNullOrWhiteSpace(patch.Material) && Enum.TryParse<BackdropMaterial>(patch.Material, true, out var mat))
                    activeProfile.Material = mat;
                if (!string.IsNullOrWhiteSpace(patch.DefaultTabStyle) && Enum.TryParse<TabStyle>(patch.DefaultTabStyle, true, out var ts))
                    activeProfile.DefaultTabStyle = ts;
                if (patch.HideCloudBadges.HasValue)
                    activeProfile.HideCloudBadges = patch.HideCloudBadges.Value;
                if (patch.HideShortcutArrows.HasValue)
                    activeProfile.HideShortcutArrows = patch.HideShortcutArrows.Value;
                if (patch.AdaptiveFadeEnabled.HasValue)
                    activeProfile.AdaptiveFade = activeProfile.AdaptiveFade with { Enabled = patch.AdaptiveFadeEnabled.Value };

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
