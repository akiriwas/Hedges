using System.Runtime.InteropServices;
using Hedges.Platform.Win32.Watchers;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Hedges.Platform.Win32.Shell;

public sealed record WallpaperLayerBgra(int Width, int Height, byte[] PremultipliedBgra);

public sealed record WallpaperBackdropSet(
    long Version,
    WallpaperLayerBgra MicaBlur,
    WallpaperLayerBgra AcrylicBlur,
    WallpaperLayerBgra GlassBlur);

/// <summary>
/// Decodes the current Windows desktop wallpaper via WIC to sRGB 32bppPBGRA (Arch 03 §3.1),
/// pre-computes compact 1/4-res Mica, Acrylic (frosted + micro-grain), and BlurBehind backdrop textures
/// with hard-border clamping (zero dark edge vignettes), and watches %APPDATA%\Microsoft\Windows\Themes
/// for automatic Slideshow / Spotlight updates.
/// </summary>
public sealed unsafe class WallpaperBackdropService : IDisposable
{
    private const int MaxBackdropWidth = 640;
    private const int MaxBackdropHeight = 360;
    private static readonly Guid ThemesWatchId = new("77777777-1111-2222-3333-444444444444");

    private readonly Action? _onWallpaperUpdated;
    private readonly Action<string>? _log;
    private readonly DirectoryWatcherService _themeWatcher;
    private long _version;
    private volatile WallpaperBackdropSet? _current;
    private bool _disposed;

    public WallpaperBackdropSet? Current => _current;

    public WallpaperBackdropService(Action? onWallpaperUpdated = null, Action<string>? log = null)
    {
        _onWallpaperUpdated = onWallpaperUpdated;
        _log = log;
        _themeWatcher = new DirectoryWatcherService(
            onDirectoryChanged: (_, _) => RefreshAsync(),
            onDirectoryError: null,
            debounceMs: 350);
    }

    public void StartWatchingAndLoad()
    {
        var themesDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Themes");
        if (Directory.Exists(themesDir))
        {
            _themeWatcher.WatchDirectory(ThemesWatchId, themesDir, isNetworkPath: false);
        }

        RefreshAsync();
    }

    public void RefreshAsync()
    {
        if (_disposed) return;
        Task.Run(() =>
        {
            try
            {
                var path = ResolveWallpaperPath();
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    _log?.Invoke($"WallpaperBackdrop: no readable wallpaper found (path='{path}').");
                    return;
                }

                var decoded = DecodeScaledPbgra(path);
                if (decoded is null)
                {
                    _log?.Invoke($"WallpaperBackdrop: WIC decode returned null for '{path}'.");
                    return;
                }

                var (w, h, basePixels) = decoded.Value;
                var glass = BuildBlurredLayer(w, h, basePixels, radius: 3, passes: 2, addAcrylicNoise: false);
                var acrylic = BuildBlurredLayer(w, h, basePixels, radius: 8, passes: 3, addAcrylicNoise: true);
                var mica = BuildBlurredLayer(w, h, basePixels, radius: 22, passes: 3, addAcrylicNoise: false);

                long nextVer = Interlocked.Increment(ref _version);
                _current = new WallpaperBackdropSet(nextVer, mica, acrylic, glass);
                _log?.Invoke($"WallpaperBackdrop: refreshed v{nextVer} ({w}x{h}) from '{path}'.");
                _onWallpaperUpdated?.Invoke();
            }
            catch (Exception ex)
            {
                _log?.Invoke($"WallpaperBackdrop refresh error: {ex.Message}");
            }
        });
    }

    public static string? ResolveWallpaperPath()
    {
        var buf = new char[512];
        fixed (char* pBuf = buf)
        {
            if (PInvoke.SystemParametersInfo(
                    SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETDESKWALLPAPER,
                    (uint)buf.Length,
                    pBuf,
                    0))
            {
                var path = new string(pBuf).TrimEnd('\0');
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    return path;
            }
        }

        var transcoded = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
        return File.Exists(transcoded) ? transcoded : null;
    }

    private static (int Width, int Height, byte[] Pixels)? DecodeScaledPbgra(string filePath)
    {
        IWICImagingFactory* factory = null;
        IWICBitmapDecoder* decoder = null;
        IWICBitmapFrameDecode* frame = null;
        IWICBitmapScaler* scaler = null;
        IWICFormatConverter* converter = null;

        try
        {
            Guid clsid = PInvoke.CLSID_WICImagingFactory;
            Guid iid = typeof(IWICImagingFactory).GUID;
            if (PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, (void**)&factory).Failed || factory is null)
                return null;

            fixed (char* pFile = filePath)
            {
                decoder = factory->CreateDecoderFromFilename(
                    pFile,
                    null,
                    GENERIC_ACCESS_RIGHTS.GENERIC_READ,
                    WICDecodeOptions.WICDecodeMetadataCacheOnLoad);
            }
            if (decoder is null) return null;

            decoder->GetFrame(0, &frame);
            if (frame is null) return null;

            uint srcW = 0, srcH = 0;
            frame->GetSize(&srcW, &srcH);
            if (srcW == 0 || srcH == 0) return null;

            double scale = Math.Min(1.0, Math.Min((double)MaxBackdropWidth / srcW, (double)MaxBackdropHeight / srcH));
            uint dstW = Math.Max(16, (uint)Math.Round(srcW * scale));
            uint dstH = Math.Max(16, (uint)Math.Round(srcH * scale));

            factory->CreateBitmapScaler(&scaler);
            if (scaler is null) return null;
            scaler->Initialize((IWICBitmapSource*)frame, dstW, dstH, WICBitmapInterpolationMode.WICBitmapInterpolationModeFant);

            factory->CreateFormatConverter(&converter);
            if (converter is null) return null;
            Guid pbgra = PInvoke.GUID_WICPixelFormat32bppPBGRA;
            converter->Initialize(
                (IWICBitmapSource*)scaler,
                &pbgra,
                WICBitmapDitherType.WICBitmapDitherTypeNone,
                null,
                0.0,
                WICBitmapPaletteType.WICBitmapPaletteTypeCustom);

            uint stride = dstW * 4;
            var pixels = new byte[stride * dstH];
            fixed (byte* pOut = pixels)
            {
                converter->CopyPixels((WICRect*)null, stride, (uint)pixels.Length, pOut);
            }

            // Guarantee opaque alpha = 255 for clean desktop backdrop sampling.
            for (int i = 3; i < pixels.Length; i += 4)
                pixels[i] = 255;

            return ((int)dstW, (int)dstH, pixels);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (converter is not null) converter->Release();
            if (scaler is not null) scaler->Release();
            if (frame is not null) frame->Release();
            if (decoder is not null) decoder->Release();
            if (factory is not null) factory->Release();
        }
    }

    /// <summary>
    /// Fast multi-pass separable box blur (converges closely to Gaussian blur) with hard-border clamping
    /// so edge-snapped containers never exhibit dark edge vignettes (Arch 03 §3.1).
    /// </summary>
    internal static WallpaperLayerBgra BuildBlurredLayer(int width, int height, byte[] source, int radius, int passes, bool addAcrylicNoise)
    {
        var cur = new byte[source.Length];
        var tmp = new byte[source.Length];
        Buffer.BlockCopy(source, 0, cur, 0, source.Length);

        int r = Math.Clamp(radius, 1, Math.Max(1, Math.Min(width, height) / 3));
        for (int p = 0; p < passes; p++)
        {
            BoxBlurHorizontal(cur, tmp, width, height, r);
            BoxBlurVertical(tmp, cur, width, height, r);
        }

        if (addAcrylicNoise)
        {
            // Subtle deterministic frosted Acrylic grain (+/- 6 luminance) for authentic Win11 glass texture.
            uint seed = 0x9E3779B9u;
            for (int i = 0; i < cur.Length; i += 4)
            {
                seed ^= seed << 13;
                seed ^= seed >> 17;
                seed ^= seed << 5;
                int grain = (int)(seed & 0x0F) - 7;
                cur[i] = (byte)Math.Clamp(cur[i] + grain, 0, 255);
                cur[i + 1] = (byte)Math.Clamp(cur[i + 1] + grain, 0, 255);
                cur[i + 2] = (byte)Math.Clamp(cur[i + 2] + grain, 0, 255);
                cur[i + 3] = 255;
            }
        }

        return new WallpaperLayerBgra(width, height, cur);
    }

    private static void BoxBlurHorizontal(byte[] src, byte[] dst, int width, int height, int radius)
    {
        int window = radius * 2 + 1;
        for (int y = 0; y < height; y++)
        {
            int rowBase = y * width * 4;
            int sumB = 0, sumG = 0, sumR = 0;

            for (int k = -radius; k <= radius; k++)
            {
                int sx = Math.Clamp(k, 0, width - 1);
                int idx = rowBase + sx * 4;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
            }

            for (int x = 0; x < width; x++)
            {
                int outIdx = rowBase + x * 4;
                dst[outIdx] = (byte)(sumB / window);
                dst[outIdx + 1] = (byte)(sumG / window);
                dst[outIdx + 2] = (byte)(sumR / window);
                dst[outIdx + 3] = 255;

                int remX = Math.Clamp(x - radius, 0, width - 1);
                int addX = Math.Clamp(x + radius + 1, 0, width - 1);
                int remIdx = rowBase + remX * 4;
                int addIdx = rowBase + addX * 4;
                sumB += src[addIdx] - src[remIdx];
                sumG += src[addIdx + 1] - src[remIdx + 1];
                sumR += src[addIdx + 2] - src[remIdx + 2];
            }
        }
    }

    private static void BoxBlurVertical(byte[] src, byte[] dst, int width, int height, int radius)
    {
        int window = radius * 2 + 1;
        int stride = width * 4;
        for (int x = 0; x < width; x++)
        {
            int colOffset = x * 4;
            int sumB = 0, sumG = 0, sumR = 0;

            for (int k = -radius; k <= radius; k++)
            {
                int sy = Math.Clamp(k, 0, height - 1);
                int idx = sy * stride + colOffset;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
            }

            for (int y = 0; y < height; y++)
            {
                int outIdx = y * stride + colOffset;
                dst[outIdx] = (byte)(sumB / window);
                dst[outIdx + 1] = (byte)(sumG / window);
                dst[outIdx + 2] = (byte)(sumR / window);
                dst[outIdx + 3] = 255;

                int remY = Math.Clamp(y - radius, 0, height - 1);
                int addY = Math.Clamp(y + radius + 1, 0, height - 1);
                int remIdx = remY * stride + colOffset;
                int addIdx = addY * stride + colOffset;
                sumB += src[addIdx] - src[remIdx];
                sumG += src[addIdx + 1] - src[remIdx + 1];
                sumR += src[addIdx + 2] - src[remIdx + 2];
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _themeWatcher.Dispose();
    }
}
