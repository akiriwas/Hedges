using System.Collections.Concurrent;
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

public readonly record struct DesktopPointerInfo(int X, int Y, bool AltHeld, bool ShiftHeld = false);

/// <summary>
/// Hardware-verified Win10 / Win11 24H2/25H2+ Desktop Host Window (ADR-004):
/// Owned top-level WS_POPUP window (GWLP_HWNDPARENT = Progman/WorkerW, clamped to HWND_BOTTOM normally or
/// HWND_TOPMOST during Peek elevation, CS_DBLCLKS, IDC_ARROW),
/// forwarding pointer, double-click, right-drag, wheel/hwheel, hotkeys, keys, theme-change, and System Tray events.
/// </summary>
public sealed unsafe class DesktopHostWindow : IDisposable
{
    private const string WindowClassName = "HedgesDesktopHostClass";
    private const int Windows1124H2Build = 26100;
    public const uint WmRequestRender = PInvoke.WM_USER + 100;
    public const uint WmInvokeUi = PInvoke.WM_USER + 101;

    private static DesktopHostWindow? s_activeInstance;
    internal static delegate*<uint, WPARAM, LPARAM, LRESULT?> ActiveShellMenuHook;

    private readonly uint _taskbarCreatedMsg;
    private readonly Action<string>? _log;
    private readonly ConcurrentQueue<Action> _uiQueue = new();
    private bool _disposed;
    private bool _nativeListViewHiddenByUs;
    private bool _isPeekElevated;
    private ExplorerDesktopFlags _recordedExplorerFlags = new(false, false, true);

    public nint Hwnd { get; private set; }
    public int VirtualLeftPx { get; private set; }
    public int VirtualTopPx { get; private set; }
    public int VirtualWidthPx { get; private set; }
    public int VirtualHeightPx { get; private set; }
    public bool IsPeekElevated => _isPeekElevated;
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
    public event Action<int, int, int>? MouseHWheel;
    public event Action<int>? HotkeyPressed;
    public event Action<uint>? KeyDown;
    public event Action? CaptureLost;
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

        ApplyWorkAreaWindowRegion();
        SetNativeDesktopIconsHidden(true);

        HostCreatedOrRecreated?.Invoke(Hwnd);
        return true;
    }

    /// <summary>
    /// Clips the host HWND's Win32 hit-test region strictly to the union of all monitors' rcWork rectangles
    /// so the Windows Taskbar &amp; System Tray can NEVER have clicks intercepted by HedgesDesktopHost.
    /// </summary>
    public void ApplyWorkAreaWindowRegion()
    {
        if (Hwnd == nint.Zero) return;

        var rects = new List<RECT>();
        var gc = GCHandle.Alloc(rects);
        try
        {
            PInvoke.EnumDisplayMonitors(
                Windows.Win32.Graphics.Gdi.HDC.Null,
                (RECT*)null,
                &CollectWorkAreaCallback,
                new LPARAM(GCHandle.ToIntPtr(gc)));
        }
        finally
        {
            gc.Free();
        }

        if (rects.Count == 0) return;

        Windows.Win32.Graphics.Gdi.HRGN combined = PInvoke.CreateRectRgn(0, 0, 0, 0);
        if (combined == Windows.Win32.Graphics.Gdi.HRGN.Null) return;

        foreach (var r in rects)
        {
            // Convert virtual screen coordinates into host-window client coordinates.
            int l = r.left - VirtualLeftPx;
            int t = r.top - VirtualTopPx;
            int ri = r.right - VirtualLeftPx;
            int b = r.bottom - VirtualTopPx;
            var monRgn = PInvoke.CreateRectRgn(l, t, ri, b);
            if (monRgn != Windows.Win32.Graphics.Gdi.HRGN.Null)
            {
                PInvoke.CombineRgn(combined, combined, monRgn, Windows.Win32.Graphics.Gdi.RGN_COMBINE_MODE.RGN_OR);
                PInvoke.DeleteObject(new Windows.Win32.Graphics.Gdi.HGDIOBJ(monRgn.Value));
            }
        }

        // SetWindowRgn takes ownership of 'combined' on success.
        if (PInvoke.SetWindowRgn(new HWND((void*)Hwnd), combined, true) == 0)
        {
            PInvoke.DeleteObject(new Windows.Win32.Graphics.Gdi.HGDIOBJ(combined.Value));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static BOOL CollectWorkAreaCallback(
        Windows.Win32.Graphics.Gdi.HMONITOR hMonitor,
        Windows.Win32.Graphics.Gdi.HDC hdc,
        RECT* lprcMonitor,
        LPARAM dwData)
    {
        var list = (List<RECT>)GCHandle.FromIntPtr(dwData.Value).Target!;
        Windows.Win32.Graphics.Gdi.MONITORINFO mi = default;
        mi.cbSize = (uint)sizeof(Windows.Win32.Graphics.Gdi.MONITORINFO);
        if (PInvoke.GetMonitorInfo(hMonitor, &mi))
            list.Add(mi.rcWork);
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

    /// <summary>
    /// FR-044: Elevates the host window above normal apps (yet directly BELOW the Windows Taskbar Shell_TrayWnd)
    /// during Peek, and clamps strictly back to HWND_BOTTOM on dismiss.
    /// </summary>
    public void SetPeekElevated(bool elevated)
    {
        _isPeekElevated = elevated;
        if (Hwnd == nint.Zero) return;
        var hwnd = new HWND((void*)Hwnd);

        HWND insertAfter;
        if (elevated)
        {
            HWND taskbar = PInvoke.FindWindow("Shell_TrayWnd", (string?)null);
            insertAfter = taskbar != HWND.Null ? taskbar : new HWND((void*)-1); // Below Taskbar, above all normal apps
        }
        else
        {
            insertAfter = new HWND((void*)1); // HWND_BOTTOM
        }

        var flags = SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;
        PInvoke.SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0, flags);
    }

    /// <summary>Ensures the host stays strictly pinned at HWND_BOTTOM after popup menus or theme changes.</summary>
    public void EnsureBottomZOrder()
    {
        if (Hwnd == nint.Zero || _isPeekElevated) return;
        PInvoke.SetWindowPos(
            new HWND((void*)Hwnd),
            new HWND((void*)1), // HWND_BOTTOM
            0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    private static bool IsPointOverTaskbarOrOutsideWorkArea(int screenX, int screenY)
    {
        var pt = new System.Drawing.Point(screenX, screenY);
        var hMon = PInvoke.MonitorFromPoint(pt, Windows.Win32.Graphics.Gdi.MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (hMon == Windows.Win32.Graphics.Gdi.HMONITOR.Null)
            return false;

        Windows.Win32.Graphics.Gdi.MONITORINFO mi = default;
        mi.cbSize = (uint)sizeof(Windows.Win32.Graphics.Gdi.MONITORINFO);
        if (!PInvoke.GetMonitorInfo(hMon, &mi))
            return false;

        // Anything outside rcWork (e.g., Windows Taskbar & System Tray on any edge) must pass straight through!
        var w = mi.rcWork;
        return screenX < w.left || screenX >= w.right || screenY < w.top || screenY >= w.bottom;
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

    /// <summary>Posts a state-mutating action to execute sequentially on Thread 1 STA.</summary>
    public void PostUiAction(Action action)
    {
        if (Hwnd == nint.Zero) return;
        _uiQueue.Enqueue(action);
        PInvoke.PostMessage(new HWND((void*)Hwnd), WmInvokeUi, 0, 0);
    }

    /// <summary>Runs a function on Thread 1 STA and awaits its result cleanly from background IPC threads.</summary>
    public Task<T> InvokeOnUiThreadAsync<T>(Func<T> func, CancellationToken ct = default)
    {
        if (Hwnd == nint.Zero)
            return Task.FromResult(func());

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (ct.CanBeCanceled)
            ct.Register(() => tcs.TrySetCanceled(ct));

        _uiQueue.Enqueue(() =>
        {
            if (tcs.Task.IsCanceled) return;
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });

        PInvoke.PostMessage(new HWND((void*)Hwnd), WmInvokeUi, 0, 0);
        return tcs.Task;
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
        bool shift = (PInvoke.GetKeyState((int)Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_SHIFT) & 0x8000) != 0;
        return new DesktopPointerInfo(x, y, alt, shift);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        var inst = s_activeInstance;
        if (ActiveShellMenuHook is not null &&
            (msg == PInvoke.WM_INITMENUPOPUP || msg == PInvoke.WM_DRAWITEM || msg == PInvoke.WM_MEASUREITEM || msg == PInvoke.WM_MENUCHAR))
        {
            var handled = ActiveShellMenuHook(msg, wParam, lParam);
            if (handled.HasValue)
                return handled.Value;
        }

        if (inst is not null)
        {
            if (msg == PInvoke.WM_NCHITTEST)
            {
                int raw = unchecked((int)(nint)lParam.Value);
                int screenX = (short)(raw & 0xFFFF);
                int screenY = (short)((raw >> 16) & 0xFFFF);
                if (IsPointOverTaskbarOrOutsideWorkArea(screenX, screenY))
                {
                    return new LRESULT(-1); // HTTRANSPARENT: never block Taskbar or System Tray clicks!
                }
                return new LRESULT(1); // HTCLIENT
            }

            if (msg == PInvoke.WM_MOUSEACTIVATE && !inst._isPeekElevated)
            {
                return new LRESULT(3); // MA_NOACTIVATE: never steal activation or disturb Z-order on desktop click
            }

            if (msg == PInvoke.WM_WINDOWPOSCHANGING && lParam.Value != 0)
            {
                var wp = (WINDOWPOS*)lParam.Value;
                if (inst._isPeekElevated)
                {
                    HWND taskbar = PInvoke.FindWindow("Shell_TrayWnd", (string?)null);
                    wp->hwndInsertAfter = taskbar != HWND.Null ? taskbar : new HWND((void*)-1);
                }
                else
                {
                    wp->hwndInsertAfter = new HWND((void*)1); // HWND_BOTTOM
                    wp->flags &= ~SET_WINDOW_POS_FLAGS.SWP_NOZORDER;
                    wp->flags |= SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;
                }
                return new LRESULT(0);
            }

            if (msg == PInvoke.WM_CAPTURECHANGED || msg == PInvoke.WM_CANCELMODE)
            {
                inst.CaptureLost?.Invoke();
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
                inst.ApplyWorkAreaWindowRegion();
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
                case PInvoke.WM_MOUSEHWHEEL:
                {
                    int raw = unchecked((int)(nint)lParam.Value);
                    int screenX = (short)(raw & 0xFFFF);
                    int screenY = (short)((raw >> 16) & 0xFFFF);
                    int delta = (short)((unchecked((uint)(nuint)wParam.Value) >> 16) & 0xFFFF);
                    inst.MouseHWheel?.Invoke(screenX - inst.VirtualLeftPx, screenY - inst.VirtualTopPx, delta);
                    return new LRESULT(0);
                }
                case PInvoke.WM_HOTKEY:
                    inst.HotkeyPressed?.Invoke(unchecked((int)(nuint)wParam.Value));
                    return new LRESULT(0);
                case PInvoke.WM_KEYDOWN:
                    inst.KeyDown?.Invoke(unchecked((uint)(nuint)wParam.Value));
                    return new LRESULT(0);
                case PInvoke.WM_SETTINGCHANGE:
                    inst.ApplyWorkAreaWindowRegion();
                    inst.SystemThemeChanged?.Invoke();
                    return new LRESULT(0);
                case PInvoke.WM_DISPLAYCHANGE:
                    inst.ApplyWorkAreaWindowRegion();
                    inst.PostRenderRequest();
                    return new LRESULT(0);
                case WmRequestRender:
                    inst.RenderRequested?.Invoke();
                    return new LRESULT(0);
                case WmInvokeUi:
                    while (inst._uiQueue.TryDequeue(out var action))
                    {
                        action();
                    }
                    return new LRESULT(0);
                case PInvoke.WM_CLOSE:
                    inst._log?.Invoke("WM_CLOSE received — restoring native desktop icons and exiting cleanly.");
                    inst.SetNativeDesktopIconsHidden(false);
                    PInvoke.PostQuitMessage(0);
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
