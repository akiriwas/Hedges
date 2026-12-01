using System.Runtime.InteropServices;
using Hedges.Core.Domain;
using Hedges.Platform.Win32.Desktop;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Controls;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Hedges.Platform.Win32.Shell;

public sealed record ExtractedIconBgra(int Width, int Height, byte[] PremultipliedBgra);

public sealed record PortalDirectoryEntry(
    string FullPath,
    string FileName,
    string DisplayName,
    string Extension,
    bool IsFolder,
    long FileSizeBytes,
    DateTimeOffset LastModifiedUtc,
    bool IsCloudPlaceholder);

public sealed record PortalEnumerationResult(
    PortalHealthState Health,
    List<PortalDirectoryEntry> Entries);

/// <summary>
/// Windows Shell enumeration, High-DPI icon extraction (zero cloud hydration per NFR-031),
/// native ShellExecuteW launching, and OS Light/Dark theme detection (FR-012, FR-066).
/// </summary>
public static unsafe class DesktopShellService
{
    public static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val != 0;
        }
        catch { }
        return false;
    }

    public static string? GetKnownFolderPath(Guid folderId)
    {
        PWSTR pathPtr = default;
        HRESULT hr = PInvoke.SHGetKnownFolderPath(&folderId, 0, HANDLE.Null, &pathPtr);
        if (hr.Failed || pathPtr.Value is null)
            return null;

        try
        {
            return new string(pathPtr.Value);
        }
        finally
        {
            PInvoke.CoTaskMemFree(pathPtr.Value);
        }
    }

    /// <summary>
    /// Enumerates real desktop items from FOLDERID_Desktop (OneDrive KFM safe) and FOLDERID_PublicDesktop (FR-012),
    /// skipping desktop.ini and never opening cloud-placeholder file contents (NFR-031).
    /// </summary>
    public static List<DesktopItemRef> EnumerateDesktopItems()
    {
        var items = new List<DesktopItemRef>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? userDesktop = GetKnownFolderPath(PInvoke.FOLDERID_Desktop);
        string? publicDesktop = GetKnownFolderPath(PInvoke.FOLDERID_PublicDesktop);

        foreach (var root in new[] { userDesktop, publicDesktop })
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(root))
                {
                    var fileName = Path.GetFileName(entry);
                    if (string.IsNullOrWhiteSpace(fileName) ||
                        fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                        fileName.StartsWith("~$", StringComparison.Ordinal))
                        continue;

                    if (!seen.Add(entry))
                        continue;

                    FileAttributes attrs;
                    try { attrs = File.GetAttributes(entry); }
                    catch { continue; }

                    if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        continue;

                    bool isFolder = (attrs & FileAttributes.Directory) != 0;
                    string displayName = GetFriendlyDesktopLabel(fileName, isFolder);

                    items.Add(new DesktopItemRef
                    {
                        ShellPidlOrParsingName = entry,
                        DisplayName = displayName,
                        IsFolder = isFolder,
                        IsVirtualShellObject = false
                    });
                }
            }
            catch
            {
                // Ignore inaccessible entries cleanly (NFR-012).
            }
        }

        return items;
    }

    public static string GetFriendlyDesktopLabel(string fileName, bool isFolder)
    {
        if (isFolder) return fileName;
        var ext = Path.GetExtension(fileName);
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFileNameWithoutExtension(fileName);
        }
        return fileName;
    }

    public static bool LaunchItem(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        string? workDir = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);

        fixed (char* verb = "open")
        fixed (char* file = fullPath)
        fixed (char* dir = workDir)
        {
            var res = PInvoke.ShellExecute(HWND.Null, verb, file, (PCWSTR)null, dir, SHOW_WINDOW_CMD.SW_SHOWNORMAL);
            return (nint)res.Value > 32;
        }
    }

    /// <summary>FR-035: Opens a Folder Portal's currently browsed directory in Windows File Explorer.</summary>
    public static bool OpenFolderInExplorer(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath)) return false;
        fixed (char* verb = "open")
        fixed (char* exe = "explorer.exe")
        fixed (char* args = $"\"{directoryPath}\"")
        {
            var res = PInvoke.ShellExecute(HWND.Null, verb, exe, args, (PCWSTR)null, SHOW_WINDOW_CMD.SW_SHOWNORMAL);
            return (nint)res.Value > 32;
        }
    }

    private static IContextMenu3* s_activeCtxMenu3;
    private static IContextMenu2* s_activeCtxMenu2;

    private static LRESULT? ForwardShellContextMenuMsg(uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (s_activeCtxMenu3 is not null)
            {
                LRESULT lr = default;
                s_activeCtxMenu3->HandleMenuMsg2(msg, wParam, lParam, &lr);
                return lr;
            }
            if (s_activeCtxMenu2 is not null)
            {
                s_activeCtxMenu2->HandleMenuMsg(msg, wParam, lParam);
                return new LRESULT(0);
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Shows the real native Windows Desktop background Shell context menu (Display settings, Personalize,
    /// New -> Folder/Document, Paste, Terminal, third-party Shell extensions) with Hedges actions prepended at the top.
    /// Returns the chosen custom Hedges command ID (1..999) if a Hedges item was selected, 0 if a native Windows Shell
    /// command was invoked, or null if cancelled/failed.
    /// </summary>
    public static uint? ShowDesktopBackgroundContextMenu(
        nint ownerHwnd,
        IReadOnlyList<(uint Id, string Label)> customTopItems)
    {
        const uint ShellCmdFirst = 1000;
        const uint ShellCmdLast = 0x7FFF;

        IShellFolder* desktopFolder = null;
        IContextMenu* ctxMenu = null;
        IContextMenu2* ctxMenu2 = null;
        IContextMenu3* ctxMenu3 = null;
        HMENU menu = PInvoke.CreatePopupMenu();
        if (menu == HMENU.Null) return null;

        try
        {
            var hwnd = new HWND((void*)ownerHwnd);
            PInvoke.SHGetDesktopFolder(&desktopFolder);
            if (desktopFolder is null) return null;

            Guid iidCtx = typeof(IContextMenu).GUID;
            desktopFolder->CreateViewObject(hwnd, &iidCtx, (void**)&ctxMenu);
            if (ctxMenu is null) return null;

            // Populate native Windows Desktop background menu items starting at ID 1000.
            ctxMenu->QueryContextMenu(menu, 0, ShellCmdFirst, ShellCmdLast, 0 /* CMF_NORMAL */);

            // Query IContextMenu3 / IContextMenu2 so lazy submenus like "New ->" initialize cleanly.
            Guid iidCtx3 = typeof(IContextMenu3).GUID;
            if (ctxMenu->QueryInterface(&iidCtx3, (void**)&ctxMenu3).Failed)
                ctxMenu3 = null;
            if (ctxMenu3 is null)
            {
                Guid iidCtx2 = typeof(IContextMenu2).GUID;
                if (ctxMenu->QueryInterface(&iidCtx2, (void**)&ctxMenu2).Failed)
                    ctxMenu2 = null;
            }

            // Prepend Hedges actions cleanly at the top (IDs 1..999).
            uint insertPos = 0;
            foreach (var (id, label) in customTopItems)
            {
                if (id == 0)
                {
                    PInvoke.InsertMenu(menu, insertPos++, MENU_ITEM_FLAGS.MF_BYPOSITION | MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
                }
                else
                {
                    fixed (char* pLabel = label)
                    {
                        PInvoke.InsertMenu(menu, insertPos++, MENU_ITEM_FLAGS.MF_BYPOSITION | MENU_ITEM_FLAGS.MF_STRING, id, pLabel);
                    }
                }
            }
            if (customTopItems.Count > 0)
            {
                PInvoke.InsertMenu(menu, insertPos, MENU_ITEM_FLAGS.MF_BYPOSITION | MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
            }

            System.Drawing.Point pt = default;
            PInvoke.GetCursorPos(&pt);
            PInvoke.SetForegroundWindow(hwnd);

            s_activeCtxMenu3 = ctxMenu3;
            s_activeCtxMenu2 = ctxMenu2;
            DesktopHostWindow.ActiveShellMenuHook = &ForwardShellContextMenuMsg;

            uint selected;
            try
            {
                var res = PInvoke.TrackPopupMenu(
                    menu,
                    TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON | TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_NONOTIFY,
                    pt.X,
                    pt.Y,
                    0,
                    hwnd,
                    (RECT*)null);
                selected = unchecked((uint)res.Value);
            }
            finally
            {
                DesktopHostWindow.ActiveShellMenuHook = null;
                s_activeCtxMenu3 = null;
                s_activeCtxMenu2 = null;
            }

            PInvoke.PostMessage(hwnd, 0, 0, 0);

            if (selected == 0) return null;
            if (selected < ShellCmdFirst) return selected;

            var ici = new CMINVOKECOMMANDINFO
            {
                cbSize = (uint)sizeof(CMINVOKECOMMANDINFO),
                hwnd = hwnd,
                lpVerb = new PCSTR((byte*)(nuint)(selected - ShellCmdFirst)),
                nShow = (int)SHOW_WINDOW_CMD.SW_SHOWNORMAL
            };
            ctxMenu->InvokeCommand(&ici);
            return 0; // Native Windows Shell command executed
        }
        catch
        {
            return null;
        }
        finally
        {
            if (ctxMenu3 is not null) ctxMenu3->Release();
            if (ctxMenu2 is not null) ctxMenu2->Release();
            if (ctxMenu is not null) ctxMenu->Release();
            if (desktopFolder is not null) desktopFolder->Release();
            PInvoke.DestroyMenu(menu);
        }
    }

    /// <summary>FR-026 / NFR-008: Sends a file or folder safely to the Windows Recycle Bin.</summary>
    public static bool RecycleItem(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        string doubleNull = fullPath + "\0\0";
        fixed (char* pFrom = doubleNull)
        {
            var op = new SHFILEOPSTRUCTW
            {
                wFunc = PInvoke.FO_DELETE,
                pFrom = pFrom,
                fFlags = (ushort)(FILEOPERATION_FLAGS.FOF_ALLOWUNDO | FILEOPERATION_FLAGS.FOF_NOCONFIRMATION | FILEOPERATION_FLAGS.FOF_SILENT)
            };
            return PInvoke.SHFileOperation(&op) == 0 && !op.fAnyOperationsAborted;
        }
    }

    /// <summary>FR-024: Opens the native Windows IFileOpenDialog folder picker (FOS_PICKFOLDERS).</summary>
    public static string? PickFolderDialog(nint ownerHwnd)
    {
        IFileOpenDialog* dialog = null;
        IShellItem* item = null;
        PWSTR pathPtr = default;
        try
        {
            Guid clsid = typeof(FileOpenDialog).GUID;
            Guid iid = typeof(IFileOpenDialog).GUID;
            HRESULT hr = PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, (void**)&dialog);
            if (hr.Failed || dialog is null) return null;

            dialog->GetOptions(out FILEOPENDIALOGOPTIONS opts);
            dialog->SetOptions(opts | FILEOPENDIALOGOPTIONS.FOS_PICKFOLDERS | FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM | FILEOPENDIALOGOPTIONS.FOS_PATHMUSTEXIST);

            fixed (char* title = "Select Folder for Hedges Portal")
            {
                dialog->SetTitle(title);
            }

            try
            {
                dialog->Show(new HWND((void*)ownerHwnd));
            }
            catch (COMException)
            {
                return null; // User cancelled (ERROR_CANCELLED)
            }

            dialog->GetResult(&item);
            if (item is null) return null;

            item->GetDisplayName(SIGDN.SIGDN_FILESYSPATH, &pathPtr);
            return pathPtr.Value is not null ? new string(pathPtr.Value) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (pathPtr.Value is not null) PInvoke.CoTaskMemFree(pathPtr.Value);
            if (item is not null) item->Release();
            if (dialog is not null) dialog->Release();
        }
    }

    /// <summary>
    /// FR-023 / FR-034 / FR-036 / NFR-031: Enumerates a live Folder Portal directory safely without hydrating
    /// cloud-only placeholder files and reports Offline/Missing/AccessDenied health cleanly.
    /// </summary>
    public static PortalEnumerationResult EnumerateDirectoryEntries(
        string directoryPath,
        bool showHiddenFiles,
        bool showSystemFiles)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return new(PortalHealthState.Missing, []);

        if (!Directory.Exists(directoryPath))
        {
            var health = directoryPath.StartsWith(@"\\", StringComparison.Ordinal)
                ? PortalHealthState.Offline
                : PortalHealthState.Missing;
            return new(health, []);
        }

        var entries = new List<PortalDirectoryEntry>();
        try
        {
            var dirInfo = new DirectoryInfo(directoryPath);
            foreach (var fsi in dirInfo.EnumerateFileSystemInfos())
            {
                FileAttributes attrs;
                try { attrs = fsi.Attributes; }
                catch { continue; }

                if (!showHiddenFiles && (attrs & FileAttributes.Hidden) != 0)
                    continue;
                if (!showSystemFiles && (attrs & FileAttributes.System) != 0)
                    continue;
                if (fsi.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool isFolder = (attrs & FileAttributes.Directory) != 0;
                bool isCloudPlaceholder = !isFolder && CloudPlaceholderGuard.IsCloudPlaceholder((uint)attrs);
                long size = 0;
                if (!isFolder && fsi is FileInfo fi)
                {
                    try { size = fi.Length; } catch { }
                }

                DateTimeOffset modified = DateTimeOffset.MinValue;
                try { modified = new DateTimeOffset(fsi.LastWriteTimeUtc, TimeSpan.Zero); } catch { }

                entries.Add(new PortalDirectoryEntry(
                    FullPath: fsi.FullName,
                    FileName: fsi.Name,
                    DisplayName: GetFriendlyDesktopLabel(fsi.Name, isFolder),
                    Extension: isFolder ? string.Empty : fsi.Extension,
                    IsFolder: isFolder,
                    FileSizeBytes: size,
                    LastModifiedUtc: modified,
                    IsCloudPlaceholder: isCloudPlaceholder));
            }

            return new(PortalHealthState.Online, entries);
        }
        catch (UnauthorizedAccessException)
        {
            return new(PortalHealthState.AccessDenied, []);
        }
        catch (IOException)
        {
            return new(PortalHealthState.Offline, []);
        }
    }

    /// <summary>
    /// Extracts a crisp 48x48 (SHIL_EXTRALARGE) premultiplied 32bpp BGRA icon bitmap via Win32 IImageList / SHGetFileInfoW.
    /// For cloud placeholders (NFR-031), passes SHGFI_USEFILEATTRIBUTES so 0 bytes are downloaded.
    /// </summary>
    public static ExtractedIconBgra? ExtractIconBgra(string path, bool isFolder, bool hideOverlays = false)
    {
        bool isCloudPlaceholder = !isFolder && CloudPlaceholderGuard.IsCloudPlaceholderPath(path);
        var flags = SHGFI_FLAGS.SHGFI_SYSICONINDEX;
        uint fileAttrs = isFolder ? 0x10u : 0x80u;

        if (isCloudPlaceholder)
            flags |= SHGFI_FLAGS.SHGFI_USEFILEATTRIBUTES;

        SHFILEINFOW sfi = default;
        nuint ok;
        fixed (char* pPath = path)
        {
            ok = PInvoke.SHGetFileInfo(pPath, (Windows.Win32.Storage.FileSystem.FILE_FLAGS_AND_ATTRIBUTES)fileAttrs, &sfi, (uint)sizeof(SHFILEINFOW), flags);
        }

        HICON hIcon = default;
        if (ok != 0)
        {
            // Try SHIL_EXTRALARGE (48x48) first for crisp High-DPI rendering (Arch 03 §4).
            Guid iidImageList = typeof(IImageList).GUID;
            IImageList* imageList = null;
            if (PInvoke.SHGetImageList((int)PInvoke.SHIL_EXTRALARGE, &iidImageList, (void**)&imageList).Succeeded && imageList is not null)
            {
                try
                {
                    uint ildFlags = 0x00000001; // ILD_TRANSPARENT
                    if (hideOverlays) ildFlags |= 0x00000000;
                    imageList->GetIcon(sfi.iIcon, ildFlags, &hIcon);
                }
                catch { hIcon = default; }
                finally
                {
                    imageList->Release();
                }
            }
        }

        if (hIcon == HICON.Null)
        {
            // Fallback to SHGFI_ICON | SHGFI_LARGEICON (32x32).
            var fallbackFlags = SHGFI_FLAGS.SHGFI_ICON | SHGFI_FLAGS.SHGFI_LARGEICON;
            if (isCloudPlaceholder) fallbackFlags |= SHGFI_FLAGS.SHGFI_USEFILEATTRIBUTES;
            fixed (char* pPath = path)
            {
                if (PInvoke.SHGetFileInfo(pPath, (Windows.Win32.Storage.FileSystem.FILE_FLAGS_AND_ATTRIBUTES)fileAttrs, &sfi, (uint)sizeof(SHFILEINFOW), fallbackFlags) != 0)
                    hIcon = sfi.hIcon;
            }
        }

        if (hIcon == HICON.Null)
            return null;

        try
        {
            return ConvertHIconToPremultipliedBgra(hIcon);
        }
        finally
        {
            PInvoke.DestroyIcon(hIcon);
        }
    }

    private static ExtractedIconBgra? ConvertHIconToPremultipliedBgra(HICON hIcon)
    {
        ICONINFO iconInfo = default;
        if (!PInvoke.GetIconInfo(hIcon, &iconInfo))
            return null;

        try
        {
            HBITMAP colorBmp = iconInfo.hbmColor;
            if (colorBmp == HBITMAP.Null)
                return null;

            BITMAP bmp = default;
            if (PInvoke.GetObject(new HGDIOBJ(colorBmp.Value), sizeof(BITMAP), &bmp) == 0)
                return null;

            int width = bmp.bmWidth;
            int height = Math.Abs(bmp.bmHeight);
            if (width <= 0 || height <= 0 || width > 256 || height > 256)
                return null;

            var pixels = new byte[width * height * 4];
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)sizeof(BITMAPINFOHEADER),
                    biWidth = width,
                    biHeight = -height, // Top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };

            HDC hdc = PInvoke.CreateCompatibleDC(HDC.Null);
            if (hdc == HDC.Null) return null;

            try
            {
                fixed (byte* pPixels = pixels)
                {
                    int lines = PInvoke.GetDIBits(hdc, colorBmp, 0, (uint)height, pPixels, &bmi, DIB_USAGE.DIB_RGB_COLORS);
                    if (lines == 0) return null;
                }

                // Ensure valid premultiplied alpha for Direct2D (handle legacy 0-alpha icons via mask check).
                bool hasAnyAlpha = false;
                for (int i = 3; i < pixels.Length; i += 4)
                {
                    if (pixels[i] != 0) { hasAnyAlpha = true; break; }
                }

                if (!hasAnyAlpha)
                {
                    for (int i = 3; i < pixels.Length; i += 4)
                        pixels[i] = 255;
                }
                else
                {
                    for (int i = 0; i < pixels.Length; i += 4)
                    {
                        byte a = pixels[i + 3];
                        if (a < 255)
                        {
                            pixels[i] = (byte)((pixels[i] * a) / 255);
                            pixels[i + 1] = (byte)((pixels[i + 1] * a) / 255);
                            pixels[i + 2] = (byte)((pixels[i + 2] * a) / 255);
                        }
                    }
                }

                return new ExtractedIconBgra(width, height, pixels);
            }
            finally
            {
                PInvoke.DeleteDC(hdc);
            }
        }
        finally
        {
            if (iconInfo.hbmColor != HBITMAP.Null) PInvoke.DeleteObject(new HGDIOBJ(iconInfo.hbmColor.Value));
            if (iconInfo.hbmMask != HBITMAP.Null) PInvoke.DeleteObject(new HGDIOBJ(iconInfo.hbmMask.Value));
        }
    }
}
