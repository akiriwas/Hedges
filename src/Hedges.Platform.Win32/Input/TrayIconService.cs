using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Hedges.Platform.Win32.Input;

public enum TrayCommandId : uint
{
    OpenSettings = 1000,
    ToggleQuickHide = 1001,
    TogglePause = 1002,
    CreateNewHedge = 1003,
    CreateNewPortal = 1006,
    TogglePrivacy = 1007,
    TogglePeek = 1008,
    AddDesktopPage = 1009,
    NextDesktopPage = 1010,
    CycleThemeMode = 1011,
    SaveSnapshot = 1012,
    RestoreLatestSnapshot = 1013,
    ToggleLaunchAtSignIn = 1014,
    QuickSearch = 1015,
    GatherOffScreen = 1004,
    RefreshDesktopItems = 1005,
    ExitHedges = 1099
}

/// <summary>
/// Lightweight Win32 Shell_NotifyIconW System Tray service providing FR-114 quick actions
/// (Quick-Hide, Pause/Resume, New Hedge, Gather Off-Screen, Refresh, Clean Exit).
/// </summary>
public sealed unsafe class TrayIconService : IDisposable
{
    public const uint WmTrayCallback = PInvoke.WM_USER + 42;
    private const uint TrayIconUid = 1;

    private nint _ownerHwnd;
    private HICON _loadedIcon;
    private bool _added;
    private bool _disposed;

    public bool Install(nint ownerHwnd, string tooltip = "Hedges — Desktop Organizer")
    {
        _ownerHwnd = ownerHwnd;
        if (_loadedIcon != HICON.Null)
        {
            PInvoke.DestroyIcon(_loadedIcon);
            _loadedIcon = default;
        }

        // Load our embedded Win32 application icon (#32512) at exact System Tray DPI metrics; fallback to system default.
        HMODULE hMod = PInvoke.GetModuleHandle((PCWSTR)null);
        int cx = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON);
        int cy = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSMICON);
        HANDLE hImg = PInvoke.LoadImage(
            new HINSTANCE(hMod.Value),
            PInvoke.IDI_APPLICATION,
            GDI_IMAGE_TYPE.IMAGE_ICON,
            cx > 0 ? cx : 16,
            cy > 0 ? cy : 16,
            IMAGE_FLAGS.LR_DEFAULTCOLOR);

        HICON iconHandle;
        if (hImg != HANDLE.Null)
        {
            _loadedIcon = new HICON(hImg.Value);
            iconHandle = _loadedIcon;
        }
        else
        {
            iconHandle = PInvoke.LoadIcon(new HINSTANCE(hMod.Value), PInvoke.IDI_APPLICATION);
            if (iconHandle == HICON.Null)
                iconHandle = PInvoke.LoadIcon(HINSTANCE.Null, PInvoke.IDI_APPLICATION);
        }

        NOTIFYICONDATAW nid = default;
        nid.cbSize = (uint)sizeof(NOTIFYICONDATAW);
        nid.hWnd = new HWND((void*)ownerHwnd);
        nid.uID = TrayIconUid;
        nid.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP;
        nid.uCallbackMessage = WmTrayCallback;
        nid.hIcon = iconHandle;

        var tipSpan = tooltip.AsSpan();
        int len = Math.Min(tipSpan.Length, 127);
        for (int i = 0; i < len; i++)
            nid.szTip[i] = tipSpan[i];
        nid.szTip[len] = '\0';

        _added = PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, &nid);
        return _added;
    }

    public void UpdateTooltip(string tooltip)
    {
        if (!_added || _ownerHwnd == nint.Zero) return;
        NOTIFYICONDATAW nid = default;
        nid.cbSize = (uint)sizeof(NOTIFYICONDATAW);
        nid.hWnd = new HWND((void*)_ownerHwnd);
        nid.uID = TrayIconUid;
        nid.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_TIP;

        var tipSpan = tooltip.AsSpan();
        int len = Math.Min(tipSpan.Length, 127);
        for (int i = 0; i < len; i++)
            nid.szTip[i] = tipSpan[i];
        nid.szTip[len] = '\0';

        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, &nid);
    }

    public void ReinstallAfterExplorerRestart()
    {
        if (_ownerHwnd != nint.Zero)
            Install(_ownerHwnd);
    }

    public static TrayCommandId? ShowContextMenu(
        nint ownerHwnd,
        bool isQuickHidden,
        bool isPaused,
        bool isPrivacyActive = false,
        bool isPeeking = false,
        string themeModeLabel = "Auto",
        int activePageNumber = 1,
        int pageCount = 1,
        bool launchAtSignIn = false)
    {
        HMENU menu = PInvoke.CreatePopupMenu();
        if (menu == HMENU.Null) return null;

        try
        {
            AppendItem(menu, (uint)TrayCommandId.OpenSettings, "Open Control Center (Settings)...");
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
            AppendItem(menu, (uint)TrayCommandId.QuickSearch, "Global Quick Search (Ctrl+Shift+Space)");
            AppendItem(menu, (uint)TrayCommandId.CreateNewHedge, "Create New Hedge");
            AppendItem(menu, (uint)TrayCommandId.CreateNewPortal, "Create Folder Portal...");
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
            AppendItem(menu, (uint)TrayCommandId.ToggleQuickHide, isQuickHidden ? "✓ Quick-Hide Desktop (Ctrl+Alt+H)" : "Quick-Hide Desktop (Ctrl+Alt+H)");
            AppendItem(menu, (uint)TrayCommandId.TogglePeek, isPeeking ? "✓ Dismiss Peek Overlay (Ctrl+Alt+Space)" : "Peek Over Windows (Ctrl+Alt+Space)");
            AppendItem(menu, (uint)TrayCommandId.TogglePrivacy, isPrivacyActive ? "✓ Privacy Mode Active (Ctrl+Alt+P)" : "Privacy Mode (Ctrl+Alt+P)");
            AppendItem(menu, (uint)TrayCommandId.TogglePause, isPaused ? "✓ Paused — Resume Hedges" : "Pause Hedges (Show Native Desktop)");
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
            AppendItem(menu, (uint)TrayCommandId.AddDesktopPage, $"Add Desktop Page (Current: {activePageNumber}/{pageCount})");
            if (pageCount > 1)
                AppendItem(menu, (uint)TrayCommandId.NextDesktopPage, "Next Desktop Page (Ctrl+Alt+Right)");
            AppendItem(menu, (uint)TrayCommandId.CycleThemeMode, $"Theme: {themeModeLabel} (Click to Cycle)");
            AppendItem(menu, (uint)TrayCommandId.SaveSnapshot, "Save Layout Snapshot");
            AppendItem(menu, (uint)TrayCommandId.RestoreLatestSnapshot, "Restore Latest Snapshot");
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
            AppendItem(menu, (uint)TrayCommandId.ToggleLaunchAtSignIn, launchAtSignIn ? "✓ Launch Hedges at Sign-In" : "Launch Hedges at Sign-In");
            AppendItem(menu, (uint)TrayCommandId.GatherOffScreen, "Gather Off-Screen Containers");
            AppendItem(menu, (uint)TrayCommandId.RefreshDesktopItems, "Refresh Desktop & Portals");
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
            AppendItem(menu, (uint)TrayCommandId.ExitHedges, "Exit Hedges (Restore Native Icons)");

            System.Drawing.Point pt = default;
            PInvoke.GetCursorPos(&pt);
            var hwnd = new HWND((void*)ownerHwnd);
            PInvoke.SetForegroundWindow(hwnd);

            var selected = PInvoke.TrackPopupMenu(
                menu,
                TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON | TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_NONOTIFY,
                pt.X,
                pt.Y,
                0,
                hwnd,
                (RECT*)null);

            PInvoke.PostMessage(hwnd, 0, 0, 0);
            return selected.Value != 0 ? (TrayCommandId)(uint)selected.Value : null;
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    public static uint? ShowPopupMenuAtCursor(nint ownerHwnd, IReadOnlyList<(uint Id, string Label)> items)
    {
        HMENU menu = PInvoke.CreatePopupMenu();
        if (menu == HMENU.Null) return null;

        try
        {
            foreach (var (id, label) in items)
            {
                if (id == 0)
                    PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
                else
                    AppendItem(menu, id, label);
            }

            System.Drawing.Point pt = default;
            PInvoke.GetCursorPos(&pt);
            var hwnd = new HWND((void*)ownerHwnd);
            PInvoke.SetForegroundWindow(hwnd);

            var selected = PInvoke.TrackPopupMenu(
                menu,
                TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON | TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_NONOTIFY,
                pt.X,
                pt.Y,
                0,
                hwnd,
                (RECT*)null);

            PInvoke.PostMessage(hwnd, 0, 0, 0);
            return selected.Value != 0 ? (uint)selected.Value : null;
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    private static void AppendItem(HMENU menu, uint id, string text)
    {
        fixed (char* pText = text)
        {
            PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, id, pText);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added && _ownerHwnd != nint.Zero)
        {
            NOTIFYICONDATAW nid = default;
            nid.cbSize = (uint)sizeof(NOTIFYICONDATAW);
            nid.hWnd = new HWND((void*)_ownerHwnd);
            nid.uID = TrayIconUid;
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &nid);
            _added = false;
        }

        if (_loadedIcon != HICON.Null)
        {
            PInvoke.DestroyIcon(_loadedIcon);
            _loadedIcon = default;
        }
    }
}
