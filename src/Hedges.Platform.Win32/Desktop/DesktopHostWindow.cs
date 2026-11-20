using System.Runtime.InteropServices;
using Hedges.Core.Domain;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Hedges.Platform.Win32.Desktop;

public readonly record struct DesktopHostHandles(
    nint ProgmanHwnd,
    nint ShellDefViewHwnd,
    nint SysListViewHwnd,
    nint WallpaperWorkerWHwnd,
    bool IsWindows1124H2OrLater);

/// <summary>
/// Dual-path Win10 / Win11 24H2+ Progman desktop parenting &amp; Explorer crash recovery host (ADR-004, Arch 02 §1, Spike 2.0).
/// Never mutates SSF_HIDEICONS in registry (uses ShowWindow SW_HIDE) and never issues synchronous SendMessage to Progman.
/// </summary>
public sealed unsafe class DesktopHostWindow : IDisposable
{
    private const string WindowClassName = "HedgesDesktopHostClass";
    private const int Windows1124H2Build = 26100;

    private static DesktopHostWindow? s_activeInstance;

    private readonly uint _taskbarCreatedMsg;
    private bool _disposed;
    private bool _nativeListViewHiddenByUs;
    private ExplorerDesktopFlags _recordedExplorerFlags = new(false, false, true);

    public nint Hwnd { get; private set; }
    public DesktopHostHandles CurrentHandles { get; private set; }
    public event Action<nint>? HostCreatedOrRecreated;
    public event Action? ExplorerLost;

    public DesktopHostWindow()
    {
        _taskbarCreatedMsg = PInvoke.RegisterWindowMessage("TaskbarCreated");
    }

    public static bool IsWin1124H2OrLater() => Environment.OSVersion.Version.Build >= Windows1124H2Build;

    public static ExplorerDesktopFlags ReadExplorerDesktopFlags()
    {
        SHELLSTATEA state = default;
        const uint SsfAutoArrange = 0x00001000;
        PInvoke.SHGetSetSettings(
            &state,
            (SSF_MASK)((uint)(SSF_MASK.SSF_HIDEICONS | SSF_MASK.SSF_DOUBLECLICKINWEBVIEW) | SsfAutoArrange),
            false);

        return new ExplorerDesktopFlags(
            HideIcons: state.fHideIcons,
            AutoArrange: (state._bitfield1 & 0x00001000) != 0,
            DoubleClickInWebView: state.fDoubleClickInWebView);
    }

    private struct DefViewSearchState
    {
        public HWND DefView;
        public HWND WorkerW;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static BOOL FindDefViewEnumCallback(HWND hwnd, LPARAM lParam)
    {
        var state = (DefViewSearchState*)lParam.Value;
        HWND dv = FindChildByClass(hwnd, "SHELLDLL_DefView");
        if (dv != HWND.Null)
        {
            state->DefView = dv;
            state->WorkerW = hwnd;
            return false;
        }
        return true;
    }

    public static DesktopHostHandles DiscoverDesktopHandles()
    {
        bool is24H2 = IsWin1124H2OrLater();
        HWND progman = PInvoke.FindWindow("Progman", "Program Manager");
        HWND defView = FindChildByClass(progman, "SHELLDLL_DefView");
        HWND workerW = default;

        if (is24H2)
        {
            // Win11 24H2+: WorkerW (wallpaper surface) is a direct child of Progman alongside SHELLDLL_DefView.
            workerW = FindChildByClass(progman, "WorkerW");
        }
        else if (defView == HWND.Null)
        {
            // Win10 / Win11 <= 23H2: SHELLDLL_DefView may be hosted inside a top-level WorkerW.
            DefViewSearchState search = default;
            PInvoke.EnumWindows(&FindDefViewEnumCallback, new LPARAM((nint)(&search)));
            defView = search.DefView;
            workerW = search.WorkerW;
        }

        HWND sysListView = defView != HWND.Null ? FindChildByClass(defView, "SysListView32") : default;

        return new DesktopHostHandles(
            (nint)progman.Value,
            (nint)defView.Value,
            (nint)sysListView.Value,
            (nint)workerW.Value,
            is24H2);
    }

    /// <summary>
    /// Creates HedgesDesktopHost (WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW), parents it cleanly under Progman/WorkerW,
    /// and hides SysListView32 non-destructively via ShowWindow(SW_HIDE).
    /// </summary>
    public bool CreateAndAttach()
    {
        RegisterWindowClassOnce();
        _recordedExplorerFlags = ReadExplorerDesktopFlags();
        CurrentHandles = DiscoverDesktopHandles();

        if (CurrentHandles.ProgmanHwnd == nint.Zero)
            return false;

        int vLeft = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN);
        int vTop = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_YVIRTUALSCREEN);
        int vWidth = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN);
        int vHeight = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN);

        HMODULE hInstance = PInvoke.GetModuleHandle((PCWSTR)null);
        s_activeInstance = this;

        HWND hwnd;
        fixed (char* cls = WindowClassName)
        fixed (char* title = "Hedges Desktop Host")
        {
            hwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_NOREDIRECTIONBITMAP | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE,
                cls,
                title,
                WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_VISIBLE,
                vLeft, vTop, vWidth, vHeight,
                HWND.Null,
                HMENU.Null,
                hInstance,
                null);
        }

        if (hwnd == HWND.Null)
            return false;

        Hwnd = (nint)hwnd.Value;

        // Attach to Progman (Win11 24H2+) or parent of SHELLDLL_DefView (Win10 / Win11 <= 23H2).
        HWND targetParent = CurrentHandles.IsWindows1124H2OrLater
            ? new HWND((void*)CurrentHandles.ProgmanHwnd)
            : (CurrentHandles.WallpaperWorkerWHwnd != nint.Zero
                ? new HWND((void*)CurrentHandles.WallpaperWorkerWHwnd)
                : new HWND((void*)CurrentHandles.ProgmanHwnd));

        nint style = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        style = (style & ~unchecked((nint)(uint)WINDOW_STYLE.WS_POPUP)) | unchecked((nint)(uint)WINDOW_STYLE.WS_CHILD);
        PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE, style);
        PInvoke.SetParent(hwnd, targetParent);

        // Asynchronous Z-order positioning (never synchronous SendMessage to Progman!).
        HWND insertAfter = CurrentHandles.IsWindows1124H2OrLater && CurrentHandles.ShellDefViewHwnd != nint.Zero
            ? new HWND((void*)CurrentHandles.ShellDefViewHwnd)
            : new HWND(null); // HWND_TOP

        PInvoke.SetWindowPos(
            hwnd,
            insertAfter,
            0, 0, vWidth, vHeight,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW | SET_WINDOW_POS_FLAGS.SWP_ASYNCWINDOWPOS);

        if (!_recordedExplorerFlags.HideIcons && CurrentHandles.SysListViewHwnd != nint.Zero)
        {
            PInvoke.ShowWindow(new HWND((void*)CurrentHandles.SysListViewHwnd), SHOW_WINDOW_CMD.SW_HIDE);
            _nativeListViewHiddenByUs = true;
        }

        HostCreatedOrRecreated?.Invoke(Hwnd);
        return true;
    }

    /// <summary>Restores native SysListView32 visibility cleanly (FR-115 Pause, FR-120 Uninstall, NFR-032).</summary>
    public void RestoreNativeDesktopIcons()
    {
        if (_nativeListViewHiddenByUs && CurrentHandles.SysListViewHwnd != nint.Zero)
        {
            var lv = new HWND((void*)CurrentHandles.SysListViewHwnd);
            if (PInvoke.IsWindow(lv))
            {
                PInvoke.ShowWindow(lv, SHOW_WINDOW_CMD.SW_SHOW);
            }
            _nativeListViewHiddenByUs = false;
        }
    }

    /// <summary>Headless restoration helper invoked by hedges-host.exe --uninstall-restore.</summary>
    public static void ForceRestoreNativeDesktopOnUninstall()
    {
        var flags = ReadExplorerDesktopFlags();
        if (flags.HideIcons) return;

        var handles = DiscoverDesktopHandles();
        if (handles.SysListViewHwnd != nint.Zero)
        {
            var lv = new HWND((void*)handles.SysListViewHwnd);
            if (PInvoke.IsWindow(lv))
            {
                PInvoke.ShowWindow(lv, SHOW_WINDOW_CMD.SW_SHOW);
            }
        }
    }

    private static HWND FindChildByClass(HWND parent, string className)
    {
        if (parent == HWND.Null) return default;
        fixed (char* cls = className)
        {
            return PInvoke.FindWindowEx(parent, HWND.Null, cls, (PCWSTR)null);
        }
    }

    private static bool s_classRegistered;

    private static void RegisterWindowClassOnce()
    {
        if (s_classRegistered) return;

        HMODULE hInstance = PInvoke.GetModuleHandle((PCWSTR)null);
        fixed (char* cls = WindowClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &StaticWndProc,
                hInstance = new HINSTANCE(hInstance.Value),
                lpszClassName = cls
            };
            PInvoke.RegisterClassEx(wc);
        }
        s_classRegistered = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        var inst = s_activeInstance;
        if (inst is not null)
        {
            if (msg == inst._taskbarCreatedMsg && inst._taskbarCreatedMsg != 0)
            {
                // Explorer restarted: recreate desktop host from scratch (Arch 02 §1.3, NFR-009).
                inst.Hwnd = nint.Zero;
                inst.CreateAndAttach();
                return new LRESULT(0);
            }

            if (msg == PInvoke.WM_DESTROY)
            {
                // On explorer.exe crash, win32k forcibly destroys cross-process WS_CHILD HWNDs.
                if (!inst._disposed)
                {
                    inst.Hwnd = nint.Zero;
                    inst.ExplorerLost?.Invoke();
                }
                return new LRESULT(0);
            }
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    /// <summary>Runs the Win32 STA message pump on Thread 1 until WM_QUIT (Arch 02 §1.1).</summary>
    public static void RunMessageLoop()
    {
        MSG msg;
        while (PInvoke.GetMessage(&msg, HWND.Null, 0, 0) > 0)
        {
            PInvoke.TranslateMessage(&msg);
            PInvoke.DispatchMessage(&msg);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RestoreNativeDesktopIcons();
        if (Hwnd != nint.Zero)
        {
            var hwnd = new HWND((void*)Hwnd);
            Hwnd = nint.Zero;
            if (PInvoke.IsWindow(hwnd))
            {
                PInvoke.DestroyWindow(hwnd);
            }
        }
    }
}
