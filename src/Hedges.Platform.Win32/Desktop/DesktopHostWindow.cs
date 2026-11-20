using System.Runtime.InteropServices;
using Hedges.Core.Domain;
using Hedges.Platform.Win32.Input;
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

public readonly record struct DesktopPointerInfo(int X, int Y, bool AltHeld);

/// <summary>
/// Hardware-verified Win10 / Win11 24H2/25H2+ Desktop Host Window (ADR-004):
/// Owned top-level WS_POPUP window (GWLP_HWNDPARENT = Progman/WorkerW, clamped to HWND_BOTTOM, CS_DBLCLKS, IDC_ARROW),
/// forwarding pointer, double-click, right-drag, wheel, theme-change, and System Tray events to the controller.
/// </summary>
public sealed unsafe class DesktopHostWindow : IDisposable
{
    private const string WindowClassName = "HedgesDesktopHostClass";
    private const int Windows1124H2Build = 26100;
    public const uint WmRequestRender = PInvoke.WM_USER + 100;

    private static DesktopHostWindow? s_activeInstance;

    private readonly uint _taskbarCreatedMsg;
    private readonly Action<string>? _log;
    private bool _disposed;
    private bool _nativeListViewHiddenByUs;
    private ExplorerDesktopFlags _recordedExplorerFlags = new(false, false, true);

    public nint Hwnd { get; private set; }
    public int VirtualLeftPx { get; private set; }
    public int VirtualTopPx { get; private set; }
    public int VirtualWidthPx { get; private set; }
    public int VirtualHeightPx { get; private set; }
    public DesktopHostHandles CurrentHandles { get; private set; }

    public event Action<nint>? HostCreatedOrRecreated;
    public event Action? ExplorerRestarted;
    public event Action? ExplorerLost;
    public event Action<DesktopPointerInfo>? LeftButtonDown;
    public event Action<DesktopPointerInfo>? LeftButtonUp;
    public event Action<DesktopPointerInfo>? LeftDoubleClick;
    public event Action<DesktopPointerInfo>? RightButtonDown;
    public event Action<DesktopPointerInfo>? RightButtonUp;
    public event Action<DesktopPointerInfo>? PointerMove;
    public event Action<int, int, int>? MouseWheel;
    public event Action? TrayRightClick;
    public event Action? TrayLeftClick;
    public event Action? SystemThemeChanged;
    public event Action? RenderRequested;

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
        VirtualWidthPx = vWidth;
        VirtualHeightPx = vHeight;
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

        PInvoke.SetWindowPos(
            hwnd,
            new HWND((void*)1), // HWND_BOTTOM
            vLeft, vTop, vWidth, vHeight,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);

        SetNativeDesktopIconsHidden(true);

        HostCreatedOrRecreated?.Invoke(Hwnd);
        return true;
    }

    public void SetNativeDesktopIconsHidden(bool hide)
    {
        if (CurrentHandles.SysListViewHwnd == nint.Zero) return;
        var lv = new HWND((void*)CurrentHandles.SysListViewHwnd);
        if (!PInvoke.IsWindow(lv)) return;

        if (hide)
        {
            if (!_recordedExplorerFlags.HideIcons)
            {
                PInvoke.ShowWindow(lv, SHOW_WINDOW_CMD.SW_HIDE);
                _nativeListViewHiddenByUs = true;
            }
        }
        else if (_nativeListViewHiddenByUs)
        {
            PInvoke.ShowWindow(lv, SHOW_WINDOW_CMD.SW_SHOW);
            _nativeListViewHiddenByUs = false;
        }
    }

    public void SetHostVisible(bool visible)
    {
        if (Hwnd == nint.Zero) return;
        PInvoke.ShowWindow(new HWND((void*)Hwnd), visible ? SHOW_WINDOW_CMD.SW_SHOWNA : SHOW_WINDOW_CMD.SW_HIDE);
    }

    public void CapturePointer()
    {
        if (Hwnd != nint.Zero) PInvoke.SetCapture(new HWND((void*)Hwnd));
    }

    public static void ReleasePointer() => PInvoke.ReleaseCapture();

    public static void RequestQuit() => PInvoke.PostQuitMessage(0);

    /// <summary>Thread-safe marshal from background IPC threads onto Thread 1 STA message loop.</summary>
    public void PostRenderRequest()
    {
        if (Hwnd != nint.Zero)
            PInvoke.PostMessage(new HWND((void*)Hwnd), WmRequestRender, 0, 0);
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
                style = WNDCLASS_STYLES.CS_DBLCLKS,
                lpfnWndProc = &StaticWndProc,
                hInstance = new HINSTANCE(hInstance.Value),
                hCursor = arrowCursor,
                lpszClassName = cls
            };
            PInvoke.RegisterClassEx(wc);
        }
        s_classRegistered = true;
    }

    private static DesktopPointerInfo MakePointerArgs(LPARAM lParam)
    {
        int raw = unchecked((int)(nint)lParam.Value);
        int x = (short)(raw & 0xFFFF);
        int y = (short)((raw >> 16) & 0xFFFF);
        bool alt = (PInvoke.GetKeyState((int)Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_MENU) & 0x8000) != 0;
        return new DesktopPointerInfo(x, y, alt);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        var inst = s_activeInstance;
        if (inst is not null)
        {
            if (msg == PInvoke.WM_WINDOWPOSCHANGING && lParam.Value != 0)
            {
                var wp = (WINDOWPOS*)lParam.Value;
                wp->hwndInsertAfter = new HWND((void*)1); // HWND_BOTTOM
                return new LRESULT(0);
            }

            if (msg == TrayIconService.WmTrayCallback)
            {
                uint trayEvent = unchecked((uint)(nint)lParam.Value);
                if (trayEvent == PInvoke.WM_RBUTTONUP)
                    inst.TrayRightClick?.Invoke();
                else if (trayEvent == PInvoke.WM_LBUTTONUP)
                    inst.TrayLeftClick?.Invoke();
                return new LRESULT(0);
            }

            if (msg == inst._taskbarCreatedMsg && inst._taskbarCreatedMsg != 0)
            {
                inst._log?.Invoke("TaskbarCreated received — re-binding desktop owner & tray icon.");
                inst.CurrentHandles = DiscoverDesktopHandles();
                nint owner = inst.CurrentHandles.IsWindows1124H2OrLater
                    ? inst.CurrentHandles.ProgmanHwnd
                    : (inst.CurrentHandles.WallpaperWorkerWHwnd != nint.Zero
                        ? inst.CurrentHandles.WallpaperWorkerWHwnd
                        : inst.CurrentHandles.ProgmanHwnd);
                if (owner != nint.Zero)
                    PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_HWNDPARENT, owner);
                inst.SetNativeDesktopIconsHidden(true);
                PInvoke.SetWindowPos(hwnd, new HWND((void*)1), 0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
                inst.ExplorerRestarted?.Invoke();
                return new LRESULT(0);
            }

            switch (msg)
            {
                case PInvoke.WM_LBUTTONDOWN:
                    inst.LeftButtonDown?.Invoke(MakePointerArgs(lParam));
                    return new LRESULT(0);
                case PInvoke.WM_LBUTTONUP:
                    inst.LeftButtonUp?.Invoke(MakePointerArgs(lParam));
                    return new LRESULT(0);
                case PInvoke.WM_LBUTTONDBLCLK:
                    inst.LeftDoubleClick?.Invoke(MakePointerArgs(lParam));
                    return new LRESULT(0);
                case PInvoke.WM_RBUTTONDOWN:
                    inst.RightButtonDown?.Invoke(MakePointerArgs(lParam));
                    return new LRESULT(0);
                case PInvoke.WM_RBUTTONUP:
                    inst.RightButtonUp?.Invoke(MakePointerArgs(lParam));
                    return new LRESULT(0);
                case PInvoke.WM_MOUSEMOVE:
                    inst.PointerMove?.Invoke(MakePointerArgs(lParam));
                    return new LRESULT(0);
                case PInvoke.WM_MOUSEWHEEL:
                {
                    int raw = unchecked((int)(nint)lParam.Value);
                    int screenX = (short)(raw & 0xFFFF);
                    int screenY = (short)((raw >> 16) & 0xFFFF);
                    int delta = (short)((unchecked((uint)(nuint)wParam.Value) >> 16) & 0xFFFF);
                    inst.MouseWheel?.Invoke(screenX - inst.VirtualLeftPx, screenY - inst.VirtualTopPx, delta);
                    return new LRESULT(0);
                }
                case PInvoke.WM_SETTINGCHANGE:
                    inst.SystemThemeChanged?.Invoke();
                    return new LRESULT(0);
                case WmRequestRender:
                    inst.RenderRequested?.Invoke();
                    return new LRESULT(0);
                case PInvoke.WM_DESTROY:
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
        SetNativeDesktopIconsHidden(false);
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
