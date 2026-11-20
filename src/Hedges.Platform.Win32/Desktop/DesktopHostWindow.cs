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
/// Dual-path Win10 / Win11 24H2+ Desktop Host Window (Spike 2.0 Rev 2):
/// Uses a true top-level WS_POPUP window (WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)
/// owned by the desktop shell host via GWLP_HWNDPARENT and clamped to HWND_BOTTOM.
///
/// Why owned top-level instead of cross-process SetParent(WS_CHILD):
/// 1. DirectComposition CreateTargetForHwnd requires a top-level HWND owned by the calling process (otherwise E_ACCESSDENIED).
/// 2. Eliminates cross-process AttachThreadInput deadlocks with explorer.exe.
/// 3. Survives Win+D (Show Desktop) because Windows raises the desktop host together with its owned windows.
/// 4. Works consistently on Windows 10, Windows 11 23H2, and Windows 11 24H2+.
/// </summary>
public sealed unsafe class DesktopHostWindow : IDisposable
{
    private const string WindowClassName = "HedgesDesktopHostClass";
    private const int Windows1124H2Build = 26100;

    private static DesktopHostWindow? s_activeInstance;

    private readonly uint _taskbarCreatedMsg;
    private readonly Action<string>? _log;
    private bool _disposed;
    private bool _nativeListViewHiddenByUs;
    private ExplorerDesktopFlags _recordedExplorerFlags = new(false, false, true);

    public nint Hwnd { get; private set; }
    public int VirtualLeftPx { get; private set; }
    public int VirtualTopPx { get; private set; }
    public DesktopHostHandles CurrentHandles { get; private set; }
    public event Action<nint>? HostCreatedOrRecreated;
    public event Action? ExplorerLost;

    public DesktopHostWindow(Action<string>? log = null)
    {
        _log = log;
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
            workerW = FindChildByClass(progman, "WorkerW");
        }
        else if (defView == HWND.Null)
        {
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

    public bool CreateAndAttach()
    {
        RegisterWindowClassOnce();
        _recordedExplorerFlags = ReadExplorerDesktopFlags();
        CurrentHandles = DiscoverDesktopHandles();

        _log?.Invoke($"OS={Environment.OSVersion.Version}, IsWin11_24H2={CurrentHandles.IsWindows1124H2OrLater}, " +
                     $"Progman=0x{CurrentHandles.ProgmanHwnd:X}, DefView=0x{CurrentHandles.ShellDefViewHwnd:X}, " +
                     $"SysListView=0x{CurrentHandles.SysListViewHwnd:X}, WorkerW=0x{CurrentHandles.WallpaperWorkerWHwnd:X}");

        int vLeft = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_XVIRTUALSCREEN);
        int vTop = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_YVIRTUALSCREEN);
        int vWidth = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXVIRTUALSCREEN);
        int vHeight = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYVIRTUALSCREEN);
        VirtualLeftPx = vLeft;
        VirtualTopPx = vTop;
        _log?.Invoke($"VirtualScreen=({vLeft},{vTop} {vWidth}x{vHeight}), PrimaryOriginInHost=({-vLeft},{-vTop})");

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
        {
            _log?.Invoke($"CreateWindowEx FAILED, LastError={Marshal.GetLastWin32Error()}");
            return false;
        }

        Hwnd = (nint)hwnd.Value;
        _log?.Invoke($"Created top-level HedgesDesktopHost HWND=0x{Hwnd:X}");

        // Set desktop owner (NOT WS_CHILD!) via GWLP_HWNDPARENT so DirectComposition works natively
        // and the window survives Win+D Show Desktop alongside Progman/WorkerW.
        nint desktopOwner = CurrentHandles.IsWindows1124H2OrLater
            ? CurrentHandles.ProgmanHwnd
            : (CurrentHandles.WallpaperWorkerWHwnd != nint.Zero
                ? CurrentHandles.WallpaperWorkerWHwnd
                : CurrentHandles.ProgmanHwnd);

        if (desktopOwner != nint.Zero)
        {
            PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_HWNDPARENT, desktopOwner);
            _log?.Invoke($"Set GWLP_HWNDPARENT owner=0x{desktopOwner:X}");
        }

        // Anchor strictly at HWND_BOTTOM (right above Progman, behind all normal app windows).
        PInvoke.SetWindowPos(
            hwnd,
            new HWND((void*)1), // HWND_BOTTOM
            vLeft, vTop, vWidth, vHeight,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);

        if (!_recordedExplorerFlags.HideIcons && CurrentHandles.SysListViewHwnd != nint.Zero)
        {
            PInvoke.ShowWindow(new HWND((void*)CurrentHandles.SysListViewHwnd), SHOW_WINDOW_CMD.SW_HIDE);
            _nativeListViewHiddenByUs = true;
            _log?.Invoke("Hid native SysListView32 via ShowWindow(SW_HIDE)");
        }

        HostCreatedOrRecreated?.Invoke(Hwnd);
        return true;
    }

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
        HCURSOR arrowCursor = PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_ARROW);
        fixed (char* cls = WindowClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &StaticWndProc,
                hInstance = new HINSTANCE(hInstance.Value),
                hCursor = arrowCursor,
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
            if (msg == PInvoke.WM_WINDOWPOSCHANGING && lParam.Value != 0)
            {
                // Clamp desktop host strictly to HWND_BOTTOM so clicking it never raises it over normal apps.
                var wp = (WINDOWPOS*)lParam.Value;
                wp->hwndInsertAfter = new HWND((void*)1); // HWND_BOTTOM
                return new LRESULT(0);
            }

            if (msg == inst._taskbarCreatedMsg && inst._taskbarCreatedMsg != 0)
            {
                inst._log?.Invoke("TaskbarCreated received — re-discovering desktop handles & re-binding owner.");
                inst.CurrentHandles = DiscoverDesktopHandles();
                nint owner = inst.CurrentHandles.IsWindows1124H2OrLater
                    ? inst.CurrentHandles.ProgmanHwnd
                    : (inst.CurrentHandles.WallpaperWorkerWHwnd != nint.Zero
                        ? inst.CurrentHandles.WallpaperWorkerWHwnd
                        : inst.CurrentHandles.ProgmanHwnd);
                if (owner != nint.Zero)
                    PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_HWNDPARENT, owner);
                if (!inst._recordedExplorerFlags.HideIcons && inst.CurrentHandles.SysListViewHwnd != nint.Zero)
                {
                    PInvoke.ShowWindow(new HWND((void*)inst.CurrentHandles.SysListViewHwnd), SHOW_WINDOW_CMD.SW_HIDE);
                    inst._nativeListViewHiddenByUs = true;
                }
                PInvoke.SetWindowPos(hwnd, new HWND((void*)1), 0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
                return new LRESULT(0);
            }

            if (msg == PInvoke.WM_DESTROY)
            {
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
