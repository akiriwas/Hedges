using System.Runtime.InteropServices;
using Hedges.Core.Domain;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Controls;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Hedges.Platform.Win32.Shell;

public sealed record ExtractedIconBgra(int Width, int Height, byte[] PremultipliedBgra);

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
