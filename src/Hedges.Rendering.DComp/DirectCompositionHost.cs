using System.Drawing;
using System.Runtime.InteropServices;
using Hedges.Core.Geometry;
using Hedges.Platform.Win32.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.DirectComposition;
using Windows.Win32.Graphics.DirectWrite;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;

namespace Hedges.Rendering.DComp;

/// <summary>
/// Single shared minimum-power D3D11 + Direct2D 1.3 + DirectWrite + DirectComposition
/// retained per-container scene renderer (ADR-005, Arch 03 §1-4, FR-066, FR-067).
/// </summary>
public sealed unsafe class DirectCompositionHost : IDisposable
{
    public const float HeaderHeightPx = 36f;
    public const float ItemCellWidthPx = 88f;
    public const float ItemCellHeightPx = 92f;
    public const float ListRowHeightPx = 28f;
    public const float IconDrawSizePx = 44f;
    public const float ListIconSizePx = 18f;
    public const float GridPaddingPx = 10f;
    public const float PortalNavButtonSizePx = 26f;
    public const float TabPaddingLeftPx = 10f;
    public const float TabGapPx = 4f;
    public const float PageIndicatorHeightPx = 28f;
    public const float PageIndicatorDotSpacingPx = 18f;

    public static (float StartX, float TabWidth) ComputeTabStripMetrics(
        float containerWidthPx,
        int tabCount,
        bool activeIsPortal,
        bool canGoBack,
        bool canReturnHome)
    {
        float startX = TabPaddingLeftPx;
        if (activeIsPortal)
        {
            if (canGoBack) startX += PortalNavButtonSizePx;
            if (canReturnHome) startX += PortalNavButtonSizePx;
        }
        float rightReserve = activeIsPortal ? 72f : 44f;
        float avail = Math.Max(60f, containerWidthPx - startX - rightReserve);
        int count = Math.Max(1, tabCount);
        float tabW = Math.Clamp((avail - TabGapPx * (count - 1)) / count, 48f, 132f);
        return (startX, tabW);
    }

    private readonly Action<string>? _log;
    private readonly List<nint> _activeChildVisuals = [];

    private ID3D11Device* _d3dDevice;
    private IDXGIDevice* _dxgiDevice;
    private ID2D1Factory2* _d2dFactory;
    private ID2D1Device1* _d2dDevice;
    private IDWriteFactory* _dwriteFactory;
    private IDWriteTextFormat* _titleFormat;
    private IDWriteTextFormat* _itemLabelFormat;
    private IDWriteTextFormat* _listRowFormat;
    private IDWriteTextFormat* _listMetaFormat;
    private IDCompositionDesktopDevice* _dcompDevice;
    private IDCompositionTarget* _target;
    private IDCompositionVisual2* _rootVisual;
    private bool _disposed;

    public DirectCompositionHost(Action<string>? log = null)
    {
        _log = log;
    }

    public bool IsInitialized => _dcompDevice is not null;

    public bool InitializeForHwnd(nint hwnd)
    {
        ReleaseDeviceResources();

        try
        {
            IDXGIAdapter1* selectedAdapter = null;
            IDXGIFactory6* factory6 = null;
            Guid iidFactory6 = typeof(IDXGIFactory6).GUID;
            if (PInvoke.CreateDXGIFactory2(0, &iidFactory6, (void**)&factory6).Succeeded && factory6 is not null)
            {
                try
                {
                    Guid iidAdapter1 = typeof(IDXGIAdapter1).GUID;
                    factory6->EnumAdapterByGpuPreference(0, DXGI_GPU_PREFERENCE.DXGI_GPU_PREFERENCE_MINIMUM_POWER, &iidAdapter1, (void**)&selectedAdapter);
                }
                catch (COMException)
                {
                    selectedAdapter = null;
                }
                finally
                {
                    factory6->Release();
                }
            }

            D3D_DRIVER_TYPE driverType = selectedAdapter is not null
                ? D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_UNKNOWN
                : D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE;

            D3D_FEATURE_LEVEL[] levels = [D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0];
            HRESULT hr;
            fixed (D3D_FEATURE_LEVEL* pLevels = levels)
            fixed (ID3D11Device** ppD3d = &_d3dDevice)
            {
                hr = PInvoke.D3D11CreateDevice(
                    (IDXGIAdapter*)selectedAdapter,
                    driverType,
                    HMODULE.Null,
                    D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    pLevels,
                    (uint)levels.Length,
                    PInvoke.D3D11_SDK_VERSION,
                    ppD3d,
                    null,
                    null);
            }

            if (selectedAdapter is not null)
                selectedAdapter->Release();

            if (hr.Failed || _d3dDevice is null)
            {
                fixed (D3D_FEATURE_LEVEL* pLevels = levels)
                fixed (ID3D11Device** ppD3d = &_d3dDevice)
                {
                    hr = PInvoke.D3D11CreateDevice(
                        null,
                        D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP,
                        HMODULE.Null,
                        D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                        pLevels,
                        (uint)levels.Length,
                        PInvoke.D3D11_SDK_VERSION,
                        ppD3d,
                        null,
                        null);
                }
            }

            if (hr.Failed || _d3dDevice is null) return false;

            Guid iidDxgiDevice = typeof(IDXGIDevice).GUID;
            fixed (IDXGIDevice** ppDxgi = &_dxgiDevice)
            {
                hr = _d3dDevice->QueryInterface(&iidDxgiDevice, (void**)ppDxgi);
            }
            if (hr.Failed || _dxgiDevice is null) return false;

            Guid iidD2dFactory2 = typeof(ID2D1Factory2).GUID;
            D2D1_FACTORY_OPTIONS factoryOptions = new() { debugLevel = D2D1_DEBUG_LEVEL.D2D1_DEBUG_LEVEL_NONE };
            fixed (ID2D1Factory2** ppFactory = &_d2dFactory)
            {
                hr = PInvoke.D2D1CreateFactory(
                    D2D1_FACTORY_TYPE.D2D1_FACTORY_TYPE_SINGLE_THREADED,
                    &iidD2dFactory2,
                    &factoryOptions,
                    (void**)ppFactory);
            }
            if (hr.Failed || _d2dFactory is null) return false;

            fixed (ID2D1Device1** ppD2dDev = &_d2dDevice)
            {
                _d2dFactory->CreateDevice(_dxgiDevice, ppD2dDev);
            }
            if (_d2dDevice is null) return false;

            // DirectWrite factory + crisp Segoe UI text formats.
            Guid iidDWrite = typeof(IDWriteFactory).GUID;
            hr = PInvoke.DWriteCreateFactory(DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED, in iidDWrite, out void* dwriteUnknown);
            if (hr.Succeeded && dwriteUnknown is not null)
            {
                _dwriteFactory = (IDWriteFactory*)dwriteUnknown;
                CreateTextFormats();
            }

            Guid iidDComp = typeof(IDCompositionDesktopDevice).GUID;
            fixed (IDCompositionDesktopDevice** ppDComp = &_dcompDevice)
            {
                hr = PInvoke.DCompositionCreateDevice2((Windows.Win32.System.Com.IUnknown*)_d2dDevice, &iidDComp, (void**)ppDComp);
            }
            if (hr.Failed || _dcompDevice is null) return false;

            fixed (IDCompositionTarget** ppTarget = &_target)
            {
                _dcompDevice->CreateTargetForHwnd(new HWND((void*)hwnd), true, ppTarget);
            }
            if (_target is null) return false;

            fixed (IDCompositionVisual2** ppRoot = &_rootVisual)
            {
                _dcompDevice->CreateVisual(ppRoot);
            }
            if (_rootVisual is null) return false;

            _target->SetRoot((IDCompositionVisual*)_rootVisual);
            _dcompDevice->Commit();
            _log?.Invoke($"DirectComposition + DirectWrite initialized on HWND=0x{hwnd:X}.");
            return true;
        }
        catch (COMException ex)
        {
            _log?.Invoke($"DirectCompositionHost.InitializeForHwnd COMException: 0x{ex.HResult:X8} {ex.Message}");
            ReleaseDeviceResources();
            return false;
        }
    }

    private void CreateTextFormats()
    {
        if (_dwriteFactory is null) return;
        fixed (char* font = "Segoe UI")
        fixed (char* locale = "en-us")
        fixed (IDWriteTextFormat** ppTitle = &_titleFormat)
        fixed (IDWriteTextFormat** ppItem = &_itemLabelFormat)
        fixed (IDWriteTextFormat** ppList = &_listRowFormat)
        fixed (IDWriteTextFormat** ppMeta = &_listMetaFormat)
        {
            _dwriteFactory->CreateTextFormat(
                font, null,
                DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD,
                DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL,
                13.5f, locale, ppTitle);

            if (_titleFormat is not null)
            {
                _titleFormat->SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING);
                _titleFormat->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
                _titleFormat->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);
                var trim = new DWRITE_TRIMMING { granularity = DWRITE_TRIMMING_GRANULARITY.DWRITE_TRIMMING_GRANULARITY_CHARACTER };
                _titleFormat->SetTrimming(&trim, null);
            }

            _dwriteFactory->CreateTextFormat(
                font, null,
                DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL,
                DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL,
                11.5f, locale, ppItem);

            if (_itemLabelFormat is not null)
            {
                _itemLabelFormat->SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
                _itemLabelFormat->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_NEAR);
                _itemLabelFormat->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_WRAP);
                var trim = new DWRITE_TRIMMING { granularity = DWRITE_TRIMMING_GRANULARITY.DWRITE_TRIMMING_GRANULARITY_CHARACTER };
                _itemLabelFormat->SetTrimming(&trim, null);
            }

            _dwriteFactory->CreateTextFormat(
                font, null,
                DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL,
                DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL,
                12f, locale, ppList);

            if (_listRowFormat is not null)
            {
                _listRowFormat->SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING);
                _listRowFormat->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
                _listRowFormat->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);
                var trim = new DWRITE_TRIMMING { granularity = DWRITE_TRIMMING_GRANULARITY.DWRITE_TRIMMING_GRANULARITY_CHARACTER };
                _listRowFormat->SetTrimming(&trim, null);
            }

            _dwriteFactory->CreateTextFormat(
                font, null,
                DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL,
                DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL,
                11f, locale, ppMeta);

            if (_listMetaFormat is not null)
            {
                _listMetaFormat->SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING);
                _listMetaFormat->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
                _listMetaFormat->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);
            }
        }
    }

    /// <summary>Renders the full interactive scene using per-container IDCompositionSurfaces.</summary>
    public bool RenderScene(SceneRenderModel scene)
    {
        if (_dcompDevice is null || _rootVisual is null) return false;

        try
        {
            ClearChildVisuals();

            foreach (var container in scene.Containers)
            {
                AddContainerVisual(
                    container,
                    scene.IsLightTheme,
                    scene.IsHighContrast,
                    scene.Wallpaper,
                    scene.VirtualWidthPx,
                    scene.VirtualHeightPx);
            }

            if (scene.RubberBand is { Width: >= 8, Height: >= 8 } rb)
            {
                AddRubberBandVisual(rb);
            }

            if (scene.PageIndicator is { PageCount: > 1 } pi)
            {
                AddPageIndicatorVisual(pi, scene.IsLightTheme, scene.IsHighContrast);
            }

            if (scene.QuickSearch is { } qs)
            {
                AddQuickSearchOverlayVisual(qs, scene.IsLightTheme, scene.IsHighContrast);
            }

            _dcompDevice->Commit();
            return true;
        }
        catch (COMException ex)
        {
            _log?.Invoke($"RenderScene COMException: 0x{ex.HResult:X8} {ex.Message}");
            return false;
        }
    }

    public bool RenderSampleSpikeContainer(float xPx, float yPx, uint widthPx, uint heightPx, float cornerRadiusPx)
    {
        var model = new SceneRenderModel(
            IsLightTheme: false,
            IsHighContrast: false,
            Containers:
            [
                new RenderedContainerModel(
                    Guid.NewGuid(),
                    "Hedges Spike 2.0",
                    xPx, yPx, widthPx, heightPx, cornerRadiusPx,
                    IsRolledUp: false,
                    IsLocked: false,
                    IsDropTarget: true,
                    IsPrivacyMasked: false,
                    ScrollOffsetPx: 0,
                    Items: [])
            ]);
        return RenderScene(model);
    }

    private void ClearChildVisuals()
    {
        if (_rootVisual is not null)
            _rootVisual->RemoveAllVisuals();

        foreach (var ptr in _activeChildVisuals)
        {
            ((IDCompositionVisual2*)ptr)->Release();
        }
        _activeChildVisuals.Clear();
    }

    private void AddContainerVisual(
        RenderedContainerModel c,
        bool lightTheme,
        bool highContrast,
        WallpaperBackdropSet? wallpaper,
        float virtualWidthPx,
        float virtualHeightPx)
    {
        uint widthPx = (uint)Math.Max(64, Math.Ceiling(c.WidthPx));
        uint heightPx = (uint)Math.Max(32, Math.Ceiling(c.HeightPx));
        bool effectiveLight = c.ForceLightTheme ?? lightTheme;

        IDCompositionVisual2* visual = null;
        IDCompositionSurface* surface = null;
        IDCompositionRectangleClip* clip = null;

        try
        {
            _dcompDevice->CreateVisual(&visual);
            if (visual is null) return;

            _dcompDevice->CreateSurface(widthPx, heightPx, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_PREMULTIPLIED, &surface);
            if (surface is null) return;

            _dcompDevice->CreateRectangleClip(&clip);
            if (clip is not null)
            {
                clip->SetLeft(0);
                clip->SetTop(0);
                clip->SetRight(widthPx);
                clip->SetBottom(heightPx);
                clip->SetTopLeftRadiusX(c.CornerRadius);
                clip->SetTopLeftRadiusY(c.CornerRadius);
                clip->SetTopRightRadiusX(c.CornerRadius);
                clip->SetTopRightRadiusY(c.CornerRadius);
                clip->SetBottomLeftRadiusX(c.CornerRadius);
                clip->SetBottomLeftRadiusY(c.CornerRadius);
                clip->SetBottomRightRadiusX(c.CornerRadius);
                clip->SetBottomRightRadiusY(c.CornerRadius);
                visual->SetClip((IDCompositionClip*)clip);
            }

            PaintContainerSurface(surface, c, widthPx, heightPx, effectiveLight, highContrast, wallpaper, virtualWidthPx, virtualHeightPx);

            visual->SetOffsetX(c.HostX);
            visual->SetOffsetY(c.HostY);
            visual->SetContent((Windows.Win32.System.Com.IUnknown*)surface);
            _rootVisual->AddVisual((IDCompositionVisual*)visual, false, null);

            // Keep visual alive until next scene commit.
            _activeChildVisuals.Add((nint)visual);
            visual = null;
        }
        finally
        {
            if (clip is not null) clip->Release();
            if (surface is not null) surface->Release();
            if (visual is not null) visual->Release();
        }
    }

    private void PaintContainerSurface(
        IDCompositionSurface* surface,
        RenderedContainerModel c,
        uint widthPx,
        uint heightPx,
        bool lightTheme,
        bool highContrast,
        WallpaperBackdropSet? wallpaper,
        float virtualWidthPx,
        float virtualHeightPx)
    {
        ID2D1DeviceContext* dc = null;
        Point offset = default;
        Guid iidDc = typeof(ID2D1DeviceContext).GUID;
        surface->BeginDraw((RECT*)null, &iidDc, (void**)&dc, &offset);
        if (dc is null) return;

        ID2D1SolidColorBrush* headerBrush = null;
        ID2D1SolidColorBrush* borderBrush = null;
        ID2D1SolidColorBrush* textBrush = null;
        ID2D1SolidColorBrush* subtleBrush = null;
        ID2D1SolidColorBrush* hoverBrush = null;
        ID2D1SolidColorBrush* selectBrush = null;
        ID2D1SolidColorBrush* veilBrush = null;
        ID2D1SolidColorBrush* specularBrush = null;

        try
        {
            float ox = offset.X;
            float oy = offset.Y;
            float strength = Math.Clamp(c.MaterialStrength, 0f, 1f);

            // Theme-aware premultiplied colors + BackdropMaterial pipeline (FR-064..FR-067, FR-073, NFR-026).
            float bodyAlpha = c.CustomOpacity is { } co
                ? Math.Clamp(co, 0.25f, 1f)
                : (lightTheme ? 0.86f : 0.85f);

            WallpaperLayerBgra? sampledLayer = (!highContrast && wallpaper is not null)
                ? c.Material switch
                {
                    Hedges.Core.Domain.BackdropMaterial.Mica => wallpaper.MicaBlur,
                    Hedges.Core.Domain.BackdropMaterial.MicaAlt => wallpaper.MicaBlur,
                    Hedges.Core.Domain.BackdropMaterial.Acrylic => wallpaper.AcrylicBlur,
                    Hedges.Core.Domain.BackdropMaterial.BlurBehind => wallpaper.GlassBlur,
                    _ => null
                }
                : null;

            if (highContrast)
            {
                var hcBg = new D2D1_COLOR_F { r = 0f, g = 0f, b = 0f, a = 1f };
                dc->Clear(&hcBg);
            }
            else if (sampledLayer is not null)
            {
                var transparent = new D2D1_COLOR_F { r = 0f, g = 0f, b = 0f, a = 0f };
                dc->Clear(&transparent);

                var destRect = new D2D_RECT_F { left = ox, top = oy, right = ox + widthPx, bottom = oy + heightPx };
                DrawWallpaperSlice(dc, sampledLayer, c.WallpaperU0, c.WallpaperV0, c.WallpaperU1, c.WallpaperV1, destRect, bodyAlpha);

                // Luminosity tint veil varies distinctly across Mica / MicaAlt / Acrylic / BlurBehind & MaterialStrength.
                float veilFactor = c.Material switch
                {
                    Hedges.Core.Domain.BackdropMaterial.Mica => 0.84f - (0.30f * strength),
                    Hedges.Core.Domain.BackdropMaterial.MicaAlt => 0.68f - (0.34f * strength),
                    Hedges.Core.Domain.BackdropMaterial.Acrylic => 0.66f - (0.36f * strength),
                    Hedges.Core.Domain.BackdropMaterial.BlurBehind => 0.50f - (0.34f * strength),
                    _ => 1f
                };
                float veilAlpha = Math.Clamp(veilFactor * bodyAlpha, 0.08f, 0.96f);

                D2D1_COLOR_F veilColor = lightTheme
                    ? (c.Material == Hedges.Core.Domain.BackdropMaterial.Acrylic
                        ? new D2D1_COLOR_F { r = 0.95f, g = 0.96f, b = 0.98f, a = veilAlpha }
                        : new D2D1_COLOR_F { r = 0.90f, g = 0.92f, b = 0.95f, a = veilAlpha })
                    : (c.Material == Hedges.Core.Domain.BackdropMaterial.MicaAlt
                        ? new D2D1_COLOR_F { r = 0.06f, g = 0.08f, b = 0.12f, a = veilAlpha }
                        : new D2D1_COLOR_F { r = 0.11f, g = 0.13f, b = 0.17f, a = veilAlpha });

                dc->CreateSolidColorBrush(&veilColor, null, &veilBrush);
                if (veilBrush is not null)
                    dc->FillRectangle(&destRect, (ID2D1Brush*)veilBrush);
            }
            else
            {
                // Solid material (or solid-color desktop fallback) with distinct tint per material.
                float effectiveAlpha = c.Material == Hedges.Core.Domain.BackdropMaterial.Solid
                    ? bodyAlpha
                    : Math.Clamp(bodyAlpha * (1f - 0.35f * strength), 0.25f, 1f);

                D2D1_COLOR_F bodyColor = lightTheme
                    ? new D2D1_COLOR_F { r = 0.88f * effectiveAlpha, g = 0.90f * effectiveAlpha, b = 0.93f * effectiveAlpha, a = effectiveAlpha }
                    : new D2D1_COLOR_F { r = 0.10f * effectiveAlpha, g = 0.12f * effectiveAlpha, b = 0.16f * effectiveAlpha, a = effectiveAlpha };
                dc->Clear(&bodyColor);
            }

            float headerAlpha = c.Material switch
            {
                Hedges.Core.Domain.BackdropMaterial.Solid => Math.Clamp(bodyAlpha + 0.08f, 0.4f, 1f),
                Hedges.Core.Domain.BackdropMaterial.BlurBehind => Math.Clamp(bodyAlpha * 0.42f, 0.20f, 0.65f),
                Hedges.Core.Domain.BackdropMaterial.Acrylic => Math.Clamp(bodyAlpha * 0.52f, 0.25f, 0.72f),
                Hedges.Core.Domain.BackdropMaterial.MicaAlt => Math.Clamp(bodyAlpha * 0.62f, 0.30f, 0.82f),
                _ => Math.Clamp(bodyAlpha * 0.48f, 0.24f, 0.75f)
            };

            D2D1_COLOR_F headerColor = highContrast
                ? new D2D1_COLOR_F { r = 0.05f, g = 0.05f, b = 0.05f, a = 1f }
                : (c.IsClassicTheme
                    ? (lightTheme
                        ? new D2D1_COLOR_F { r = 0.72f, g = 0.78f, b = 0.88f, a = 0.95f }
                        : new D2D1_COLOR_F { r = 0.16f, g = 0.22f, b = 0.34f, a = 0.95f })
                    : (lightTheme
                        ? new D2D1_COLOR_F { r = 0.80f, g = 0.83f, b = 0.88f, a = headerAlpha }
                        : new D2D1_COLOR_F { r = 0.14f, g = 0.18f, b = 0.25f, a = headerAlpha }));

            D2D1_COLOR_F borderColor = c.IsDropTarget
                ? new D2D1_COLOR_F { r = 0.22f, g = 0.74f, b = 0.97f, a = 0.98f }
                : (highContrast
                    ? new D2D1_COLOR_F { r = 1f, g = 1f, b = 0f, a = 1f }
                    : (c.Material == Hedges.Core.Domain.BackdropMaterial.Acrylic || c.Material == Hedges.Core.Domain.BackdropMaterial.BlurBehind
                        ? (lightTheme
                            ? new D2D1_COLOR_F { r = 1f, g = 1f, b = 1f, a = 0.72f }
                            : new D2D1_COLOR_F { r = 0.75f, g = 0.84f, b = 0.96f, a = 0.48f })
                        : (lightTheme
                            ? new D2D1_COLOR_F { r = 0.30f, g = 0.33f, b = 0.38f, a = 0.42f }
                            : new D2D1_COLOR_F { r = 0.60f, g = 0.70f, b = 0.85f, a = 0.32f })));

            D2D1_COLOR_F textColor = highContrast
                ? new D2D1_COLOR_F { r = 1f, g = 1f, b = 1f, a = 1f }
                : (lightTheme
                    ? new D2D1_COLOR_F { r = 0.08f, g = 0.10f, b = 0.14f, a = 0.98f }
                    : new D2D1_COLOR_F { r = 0.94f, g = 0.96f, b = 0.99f, a = 0.98f });

            D2D1_COLOR_F subtleColor = lightTheme
                ? new D2D1_COLOR_F { r = 0.25f, g = 0.28f, b = 0.34f, a = 0.72f }
                : new D2D1_COLOR_F { r = 0.68f, g = 0.75f, b = 0.86f, a = 0.72f };

            D2D1_COLOR_F hoverColor = lightTheme
                ? new D2D1_COLOR_F { r = 0.18f, g = 0.48f, b = 0.85f, a = 0.18f }
                : new D2D1_COLOR_F { r = 0.35f, g = 0.68f, b = 0.98f, a = 0.22f };

            D2D1_COLOR_F selectColor = new D2D1_COLOR_F { r = 0.22f, g = 0.62f, b = 0.95f, a = 0.38f };

            dc->CreateSolidColorBrush(&headerColor, null, &headerBrush);
            dc->CreateSolidColorBrush(&borderColor, null, &borderBrush);
            dc->CreateSolidColorBrush(&textColor, null, &textBrush);
            dc->CreateSolidColorBrush(&subtleColor, null, &subtleBrush);
            dc->CreateSolidColorBrush(&hoverColor, null, &hoverBrush);
            dc->CreateSolidColorBrush(&selectColor, null, &selectBrush);

            // Subtle frosted top specular sheen for Acrylic & Mica
            if (!highContrast && c.Material is Hedges.Core.Domain.BackdropMaterial.Acrylic or Hedges.Core.Domain.BackdropMaterial.Mica or Hedges.Core.Domain.BackdropMaterial.BlurBehind)
            {
                float sheenAlpha = c.Material == Hedges.Core.Domain.BackdropMaterial.Acrylic ? 0.22f : 0.12f;
                var sheenColor = new D2D1_COLOR_F { r = 1f, g = 1f, b = 1f, a = sheenAlpha };
                dc->CreateSolidColorBrush(&sheenColor, null, &specularBrush);
                if (specularBrush is not null)
                {
                    var topSheen = new D2D_RECT_F { left = ox, top = oy, right = ox + widthPx, bottom = oy + 1.5f };
                    dc->FillRectangle(&topSheen, (ID2D1Brush*)specularBrush);
                }
            }

            // Header bar
            var headerRect = new D2D_RECT_F { left = ox, top = oy, right = ox + widthPx, bottom = oy + HeaderHeightPx };
            if (headerBrush is not null)
                dc->FillRectangle(&headerRect, (ID2D1Brush*)headerBrush);

            // Header title + Portal nav buttons (←, ⌂, View toggle) + status chevron
            string displayTitle = c.IsPrivacyMasked
                ? (c.IsPortal ? "Protected Portal" : "Protected Hedge")
                : (string.IsNullOrWhiteSpace(c.Title) ? "Untitled" : c.Title);
            float titleLeft = ox + 12f;
            float titleRight = ox + widthPx - 44f;

            if (c.IsPortal && _titleFormat is not null && textBrush is not null)
            {
                if (c.CanGoBack)
                {
                    var backRect = new D2D_RECT_F { left = titleLeft, top = oy, right = titleLeft + PortalNavButtonSizePx, bottom = oy + HeaderHeightPx };
                    DrawText(dc, "←", _titleFormat, backRect, textBrush);
                    titleLeft += PortalNavButtonSizePx;
                }
                if (c.CanReturnHome)
                {
                    var homeRect = new D2D_RECT_F { left = titleLeft, top = oy, right = titleLeft + PortalNavButtonSizePx, bottom = oy + HeaderHeightPx };
                    DrawText(dc, "⌂", _titleFormat, homeRect, textBrush);
                    titleLeft += PortalNavButtonSizePx;
                }

                // View mode switcher glyph right before the Roll-Up chevron (FR-122)
                string viewGlyph = c.ViewMode switch
                {
                    Hedges.Core.Domain.PortalViewMode.CompactList => "≡",
                    Hedges.Core.Domain.PortalViewMode.Details => "▤",
                    _ => "⊞"
                };
                var viewRect = new D2D_RECT_F { left = ox + widthPx - 64f, top = oy, right = ox + widthPx - 38f, bottom = oy + HeaderHeightPx };
                DrawText(dc, viewGlyph, _titleFormat, viewRect, subtleBrush is not null ? subtleBrush : textBrush);
                titleRight = ox + widthPx - 68f;
            }

            string glyph = (c.IsPinned ? "📌 " : string.Empty) + (c.IsLocked ? "🔒 " : string.Empty) + (c.IsRolledUp ? "▸" : "▾");
            if (c.Tabs is { Count: > 0 } tabs && _titleFormat is not null && textBrush is not null)
            {
                // TabStack header strip supporting Rounded / Squared / Pill / MinimalUnderline styles (FR-015, FR-017)
                var (startX, tabW) = ComputeTabStripMetrics(widthPx, tabs.Count, c.IsPortal, c.CanGoBack, c.CanReturnHome);
                float curX = ox + startX;

                for (int ti = 0; ti < tabs.Count; ti++)
                {
                    var tab = tabs[ti];
                    var tabRect = new D2D_RECT_F
                    {
                        left = curX,
                        top = oy + 5f,
                        right = curX + tabW,
                        bottom = oy + HeaderHeightPx - 4f
                    };

                    if (tab.IsActive)
                    {
                        if (c.TabStyle == Hedges.Core.Domain.TabStyle.Flat || c.TabStyle == Hedges.Core.Domain.TabStyle.MenuOnly)
                        {
                            var lineRect = new D2D_RECT_F { left = tabRect.left + 4f, top = oy + HeaderHeightPx - 3f, right = tabRect.right - 4f, bottom = oy + HeaderHeightPx - 1f };
                            if (selectBrush is not null) dc->FillRectangle(&lineRect, (ID2D1Brush*)selectBrush);
                        }
                        else
                        {
                            float r = c.TabStyle == Hedges.Core.Domain.TabStyle.Segmented ? 4f : 10f;
                            var tabPill = new D2D1_ROUNDED_RECT { rect = tabRect, radiusX = r, radiusY = r };
                            if (selectBrush is not null) dc->FillRoundedRectangle(&tabPill, (ID2D1Brush*)selectBrush);
                        }
                    }
                    else if (hoverBrush is not null && c.TabStyle is Hedges.Core.Domain.TabStyle.Segmented or Hedges.Core.Domain.TabStyle.Rounded)
                    {
                        float r = c.TabStyle == Hedges.Core.Domain.TabStyle.Segmented ? 4f : 10f;
                        var inactivePill = new D2D1_ROUNDED_RECT { rect = tabRect, radiusX = r, radiusY = r };
                        dc->FillRoundedRectangle(&inactivePill, (ID2D1Brush*)hoverBrush);
                    }

                    var labelRect = new D2D_RECT_F { left = tabRect.left + 7f, top = oy, right = tabRect.right - 5f, bottom = oy + HeaderHeightPx };
                    string tabText = c.IsPrivacyMasked ? $"Tab {ti + 1}" : (string.IsNullOrWhiteSpace(tab.Title) ? $"Tab {ti + 1}" : tab.Title);
                    DrawText(dc, tabText, _listRowFormat is not null ? _listRowFormat : _titleFormat, labelRect, tab.IsActive ? textBrush : (subtleBrush is not null ? subtleBrush : textBrush));

                    curX += tabW + TabGapPx;
                }

                var glyphRect = new D2D_RECT_F { left = ox + widthPx - 40f, top = oy, right = ox + widthPx - 8f, bottom = oy + HeaderHeightPx };
                DrawText(dc, glyph, _titleFormat, glyphRect, subtleBrush is not null ? subtleBrush : textBrush);
            }
            else if (_titleFormat is not null && textBrush is not null)
            {
                string headerLabel = !c.IsPrivacyMasked && !string.IsNullOrWhiteSpace(c.ActiveFilterQuery)
                    ? $"{displayTitle}  [🔍 {c.ActiveFilterQuery}]"
                    : displayTitle;

                var titleRect = new D2D_RECT_F { left = titleLeft, top = oy, right = Math.Max(titleLeft + 24f, titleRight), bottom = oy + HeaderHeightPx };
                DrawText(dc, headerLabel, _titleFormat, titleRect, textBrush);

                var glyphRect = new D2D_RECT_F { left = ox + widthPx - 40f, top = oy, right = ox + widthPx - 8f, bottom = oy + HeaderHeightPx };
                DrawText(dc, glyph, _titleFormat, glyphRect, subtleBrush is not null ? subtleBrush : textBrush);
            }

            // Expanded body: Offline Portal banner OR Icon Grid / Compact List / Details view
            if (!c.IsRolledUp && c.IsPortal && c.PortalHealth != Hedges.Core.Domain.PortalHealthState.Online)
            {
                string statusText = c.PortalHealth switch
                {
                    Hedges.Core.Domain.PortalHealthState.Offline => "Folder offline — right-click to Retry or Change Folder",
                    Hedges.Core.Domain.PortalHealthState.AccessDenied => "Access denied — right-click to Change Folder",
                    Hedges.Core.Domain.PortalHealthState.Loading => "Loading folder...",
                    _ => "Folder not found — right-click to Retry or Remove"
                };
                if (_itemLabelFormat is not null && subtleBrush is not null)
                {
                    var msgRect = new D2D_RECT_F { left = ox + 16f, top = oy + HeaderHeightPx + 24f, right = ox + widthPx - 16f, bottom = oy + heightPx - 16f };
                    DrawText(dc, statusText, _itemLabelFormat, msgRect, subtleBrush);
                }
            }
            else if (!c.IsRolledUp && c.Items.Count > 0)
            {
                var clipRect = new D2D_RECT_F { left = ox + 2f, top = oy + HeaderHeightPx + 2f, right = ox + widthPx - 2f, bottom = oy + heightPx - 2f };
                dc->PushAxisAlignedClip(&clipRect, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
                try
                {
                    if (c.IsPortal && c.ViewMode != Hedges.Core.Domain.PortalViewMode.IconGrid)
                    {
                        // Compact List or Details view (FR-122)
                        bool showDetails = c.ViewMode == Hedges.Core.Domain.PortalViewMode.Details;
                        float contentTop = oy + HeaderHeightPx + 6f - c.ScrollOffsetPx;

                        for (int i = 0; i < c.Items.Count; i++)
                        {
                            var item = c.Items[i];
                            float rowY = contentTop + i * ListRowHeightPx;
                            if (rowY + ListRowHeightPx < oy + HeaderHeightPx || rowY > oy + heightPx)
                                continue;

                            if ((item.IsSelected || item.IsHovered) && (selectBrush is not null || hoverBrush is not null))
                            {
                                var pill = new D2D1_ROUNDED_RECT
                                {
                                    rect = new D2D_RECT_F { left = ox + 6f, top = rowY + 1f, right = ox + widthPx - 10f, bottom = rowY + ListRowHeightPx - 1f },
                                    radiusX = 5f,
                                    radiusY = 5f
                                };
                                dc->FillRoundedRectangle(&pill, (ID2D1Brush*)(item.IsSelected ? selectBrush : hoverBrush));
                            }

                            var iconRect = new D2D_RECT_F
                            {
                                left = ox + 10f,
                                top = rowY + (ListRowHeightPx - ListIconSizePx) * 0.5f,
                                right = ox + 10f + ListIconSizePx,
                                bottom = rowY + (ListRowHeightPx + ListIconSizePx) * 0.5f
                            };

                            if (!c.IsPrivacyMasked && item.Icon is { Width: > 0, Height: > 0 } iconData)
                                DrawBgraIcon(dc, iconData, iconRect);
                            else if (subtleBrush is not null)
                                dc->FillRectangle(&iconRect, (ID2D1Brush*)subtleBrush);

                            float nameRight = showDetails ? ox + widthPx - 148f : ox + widthPx - 14f;
                            if (c.IsPrivacyMasked && subtleBrush is not null)
                            {
                                var bar = new D2D1_ROUNDED_RECT
                                {
                                    rect = new D2D_RECT_F { left = ox + 36f, top = rowY + 9f, right = Math.Max(ox + 96f, nameRight - 24f), bottom = rowY + 19f },
                                    radiusX = 4f,
                                    radiusY = 4f
                                };
                                dc->FillRoundedRectangle(&bar, (ID2D1Brush*)subtleBrush);
                            }
                            else if (_listRowFormat is not null && textBrush is not null)
                            {
                                var nameRect = new D2D_RECT_F { left = ox + 36f, top = rowY, right = Math.Max(ox + 80f, nameRight), bottom = rowY + ListRowHeightPx };
                                DrawText(dc, item.Label, _listRowFormat, nameRect, textBrush);

                                if (showDetails && _listMetaFormat is not null && subtleBrush is not null && widthPx >= 260)
                                {
                                    if (!string.IsNullOrEmpty(item.FileSizeText))
                                    {
                                        var szRect = new D2D_RECT_F { left = ox + widthPx - 144f, top = rowY, right = ox + widthPx - 86f, bottom = rowY + ListRowHeightPx };
                                        DrawText(dc, item.FileSizeText, _listMetaFormat, szRect, subtleBrush);
                                    }
                                    if (!string.IsNullOrEmpty(item.ModifiedDateText))
                                    {
                                        var dtRect = new D2D_RECT_F { left = ox + widthPx - 84f, top = rowY, right = ox + widthPx - 12f, bottom = rowY + ListRowHeightPx };
                                        DrawText(dc, item.ModifiedDateText, _listMetaFormat, dtRect, subtleBrush);
                                    }
                                }
                            }
                        }
                    }
                    else
                    {
                        int cols = Math.Max(1, (int)((widthPx - GridPaddingPx * 2) / ItemCellWidthPx));
                        float contentTop = oy + HeaderHeightPx + GridPaddingPx - c.ScrollOffsetPx;

                        for (int i = 0; i < c.Items.Count; i++)
                        {
                            var item = c.Items[i];
                            int col = i % cols;
                            int row = i / cols;
                            float cellX = ox + GridPaddingPx + col * ItemCellWidthPx;
                            float cellY = contentTop + row * ItemCellHeightPx;

                            if (cellY + ItemCellHeightPx < oy + HeaderHeightPx || cellY > oy + heightPx)
                                continue;

                            if ((item.IsSelected || item.IsHovered) && (selectBrush is not null || hoverBrush is not null))
                            {
                                var pill = new D2D1_ROUNDED_RECT
                                {
                                    rect = new D2D_RECT_F { left = cellX + 2f, top = cellY + 2f, right = cellX + ItemCellWidthPx - 2f, bottom = cellY + ItemCellHeightPx - 2f },
                                    radiusX = 8f,
                                    radiusY = 8f
                                };
                                dc->FillRoundedRectangle(&pill, (ID2D1Brush*)(item.IsSelected ? selectBrush : hoverBrush));
                            }

                            float iconX = cellX + (ItemCellWidthPx - IconDrawSizePx) * 0.5f;
                            float iconY = cellY + 8f;
                            var iconRect = new D2D_RECT_F { left = iconX, top = iconY, right = iconX + IconDrawSizePx, bottom = iconY + IconDrawSizePx };

                            if (!c.IsPrivacyMasked && item.Icon is { Width: > 0, Height: > 0 } iconData)
                            {
                                DrawBgraIcon(dc, iconData, iconRect);
                            }
                            else if (subtleBrush is not null)
                            {
                                var ph = new D2D1_ROUNDED_RECT { rect = iconRect, radiusX = 8f, radiusY = 8f };
                                dc->FillRoundedRectangle(&ph, (ID2D1Brush*)subtleBrush);
                            }

                            var labelRect = new D2D_RECT_F
                            {
                                left = cellX + 4f,
                                top = iconY + IconDrawSizePx + 4f,
                                right = cellX + ItemCellWidthPx - 4f,
                                bottom = cellY + ItemCellHeightPx - 2f
                            };

                            if (c.IsPrivacyMasked && subtleBrush is not null)
                            {
                                var bar = new D2D1_ROUNDED_RECT
                                {
                                    rect = new D2D_RECT_F { left = cellX + 12f, top = labelRect.top + 6f, right = cellX + ItemCellWidthPx - 12f, bottom = labelRect.top + 16f },
                                    radiusX = 4f,
                                    radiusY = 4f
                                };
                                dc->FillRoundedRectangle(&bar, (ID2D1Brush*)subtleBrush);
                            }
                            else if (_itemLabelFormat is not null && textBrush is not null)
                            {
                                DrawText(dc, item.Label, _itemLabelFormat, labelRect, textBrush);
                            }
                        }
                    }

                    // Interactive vertical scrollbar track + thumb if content overflows (FR-006)
                    bool isListView = c.IsPortal && c.ViewMode != Hedges.Core.Domain.PortalViewMode.IconGrid;
                    var scrollMetrics = ContainerScrollCalculator.Compute(c.Items.Count, isListView, widthPx, heightPx, c.ScrollOffsetPx);
                    if (scrollMetrics.HasScrollbar && subtleBrush is not null)
                    {
                        if (c.IsScrollbarActive && hoverBrush is not null)
                        {
                            var track = new D2D1_ROUNDED_RECT
                            {
                                rect = new D2D_RECT_F
                                {
                                    left = ox + widthPx - 10f,
                                    top = oy + scrollMetrics.TrackTopPx,
                                    right = ox + widthPx - 2f,
                                    bottom = oy + scrollMetrics.TrackBottomPx
                                },
                                radiusX = 4f,
                                radiusY = 4f
                            };
                            dc->FillRoundedRectangle(&track, (ID2D1Brush*)hoverBrush);
                        }

                        float thumbWidth = c.IsScrollbarActive ? 6f : 4.5f;
                        float thumbRight = ox + widthPx - 3f;
                        float thumbLeft = thumbRight - thumbWidth;
                        var thumb = new D2D1_ROUNDED_RECT
                        {
                            rect = new D2D_RECT_F
                            {
                                left = thumbLeft,
                                top = oy + scrollMetrics.ThumbTopPx,
                                right = thumbRight,
                                bottom = oy + scrollMetrics.ThumbBottomPx
                            },
                            radiusX = thumbWidth * 0.5f,
                            radiusY = thumbWidth * 0.5f
                        };
                        var thumbBrush = c.IsScrollbarActive && textBrush is not null ? textBrush : subtleBrush;
                        dc->FillRoundedRectangle(&thumb, (ID2D1Brush*)thumbBrush);
                    }
                }
                finally
                {
                    dc->PopAxisAlignedClip();
                }
            }

            // Crisp rounded container border
            if (borderBrush is not null)
            {
                float stroke = c.IsDropTarget ? 2.2f : 1.2f;
                var rr = new D2D1_ROUNDED_RECT
                {
                    rect = new D2D_RECT_F { left = ox + 0.75f, top = oy + 0.75f, right = ox + widthPx - 0.75f, bottom = oy + heightPx - 0.75f },
                    radiusX = c.CornerRadius,
                    radiusY = c.CornerRadius
                };
                dc->DrawRoundedRectangle(&rr, (ID2D1Brush*)borderBrush, stroke, null);
            }
        }
        finally
        {
            if (specularBrush is not null) specularBrush->Release();
            if (veilBrush is not null) veilBrush->Release();
            if (selectBrush is not null) selectBrush->Release();
            if (hoverBrush is not null) hoverBrush->Release();
            if (subtleBrush is not null) subtleBrush->Release();
            if (textBrush is not null) textBrush->Release();
            if (borderBrush is not null) borderBrush->Release();
            if (headerBrush is not null) headerBrush->Release();
            dc->Release();
            surface->EndDraw();
        }
    }

    private static void DrawWallpaperSlice(
        ID2D1DeviceContext* dc,
        WallpaperLayerBgra layer,
        float u0,
        float v0,
        float u1,
        float v1,
        D2D_RECT_F destRect,
        float opacity)
    {
        if (layer.Width <= 0 || layer.Height <= 0)
            return;

        u0 = Math.Clamp(u0, 0f, 1f);
        v0 = Math.Clamp(v0, 0f, 1f);
        u1 = Math.Clamp(u1, 0f, 1f);
        v1 = Math.Clamp(v1, 0f, 1f);
        if (u1 <= u0) u1 = Math.Min(1f, u0 + 0.05f);
        if (v1 <= v0) v1 = Math.Min(1f, v0 + 0.05f);

        int srcX = Math.Clamp((int)(u0 * layer.Width), 0, layer.Width - 1);
        int srcY = Math.Clamp((int)(v0 * layer.Height), 0, layer.Height - 1);
        int srcRight = Math.Clamp((int)Math.Ceiling(u1 * layer.Width), srcX + 1, layer.Width);
        int srcBottom = Math.Clamp((int)Math.Ceiling(v1 * layer.Height), srcY + 1, layer.Height);
        int cropW = Math.Max(1, srcRight - srcX);
        int cropH = Math.Max(1, srcBottom - srcY);

        var props = new D2D1_BITMAP_PROPERTIES
        {
            pixelFormat = new D2D1_PIXEL_FORMAT
            {
                format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED
            },
            dpiX = 96f,
            dpiY = 96f
        };

        ID2D1Bitmap* bmp = null;
        int fullStride = layer.Width * 4;
        int startOffset = srcY * fullStride + srcX * 4;
        fixed (byte* pBase = layer.PremultipliedBgra)
        {
            var size = new D2D_SIZE_U { width = (uint)cropW, height = (uint)cropH };
            dc->CreateBitmap(size, pBase + startOffset, (uint)fullStride, &props, &bmp);
        }

        if (bmp is not null)
        {
            try
            {
                dc->DrawBitmap(bmp, &destRect, opacity, D2D1_BITMAP_INTERPOLATION_MODE.D2D1_BITMAP_INTERPOLATION_MODE_LINEAR, null);
            }
            finally
            {
                bmp->Release();
            }
        }
    }

    private void AddRubberBandVisual(RubberBandRect rb)
    {
        uint w = (uint)Math.Max(8, Math.Ceiling(rb.Width));
        uint h = (uint)Math.Max(8, Math.Ceiling(rb.Height));

        IDCompositionVisual2* visual = null;
        IDCompositionSurface* surface = null;
        try
        {
            _dcompDevice->CreateVisual(&visual);
            if (visual is null) return;
            _dcompDevice->CreateSurface(w, h, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_PREMULTIPLIED, &surface);
            if (surface is null) return;

            ID2D1DeviceContext* dc = null;
            Point offset = default;
            Guid iidDc = typeof(ID2D1DeviceContext).GUID;
            surface->BeginDraw((RECT*)null, &iidDc, (void**)&dc, &offset);
            if (dc is not null)
            {
                ID2D1SolidColorBrush* border = null;
                try
                {
                    var fill = new D2D1_COLOR_F { r = 0.08f, g = 0.30f, b = 0.45f, a = 0.35f };
                    dc->Clear(&fill);
                    var strokeColor = new D2D1_COLOR_F { r = 0.22f, g = 0.74f, b = 0.97f, a = 0.95f };
                    dc->CreateSolidColorBrush(&strokeColor, null, &border);
                    if (border is not null)
                    {
                        var rr = new D2D1_ROUNDED_RECT
                        {
                            rect = new D2D_RECT_F { left = offset.X + 1f, top = offset.Y + 1f, right = offset.X + w - 1f, bottom = offset.Y + h - 1f },
                            radiusX = 10f,
                            radiusY = 10f
                        };
                        dc->DrawRoundedRectangle(&rr, (ID2D1Brush*)border, 2f, null);
                    }
                }
                finally
                {
                    if (border is not null) border->Release();
                    dc->Release();
                    surface->EndDraw();
                }
            }

            visual->SetOffsetX(rb.HostX);
            visual->SetOffsetY(rb.HostY);
            visual->SetContent((Windows.Win32.System.Com.IUnknown*)surface);
            _rootVisual->AddVisual((IDCompositionVisual*)visual, false, null);
            _activeChildVisuals.Add((nint)visual);
            visual = null;
        }
        finally
        {
            if (surface is not null) surface->Release();
            if (visual is not null) visual->Release();
        }
    }

    private void AddPageIndicatorVisual(PageIndicatorModel pi, bool lightTheme, bool highContrast)
    {
        float pillWidth = Math.Max(84f, pi.PageCount * PageIndicatorDotSpacingPx + 28f);
        uint w = (uint)Math.Ceiling(pillWidth);
        uint h = (uint)PageIndicatorHeightPx;

        IDCompositionVisual2* visual = null;
        IDCompositionSurface* surface = null;
        IDCompositionRectangleClip* clip = null;
        try
        {
            _dcompDevice->CreateVisual(&visual);
            if (visual is null) return;
            _dcompDevice->CreateSurface(w, h, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_PREMULTIPLIED, &surface);
            if (surface is null) return;

            _dcompDevice->CreateRectangleClip(&clip);
            if (clip is not null)
            {
                clip->SetLeft(0);
                clip->SetTop(0);
                clip->SetRight(w);
                clip->SetBottom(h);
                clip->SetTopLeftRadiusX(14f);
                clip->SetTopLeftRadiusY(14f);
                clip->SetTopRightRadiusX(14f);
                clip->SetTopRightRadiusY(14f);
                clip->SetBottomLeftRadiusX(14f);
                clip->SetBottomLeftRadiusY(14f);
                clip->SetBottomRightRadiusX(14f);
                clip->SetBottomRightRadiusY(14f);
                visual->SetClip((IDCompositionClip*)clip);
            }

            ID2D1DeviceContext* dc = null;
            Point offset = default;
            Guid iidDc = typeof(ID2D1DeviceContext).GUID;
            surface->BeginDraw((RECT*)null, &iidDc, (void**)&dc, &offset);
            if (dc is not null)
            {
                ID2D1SolidColorBrush* activeBrush = null;
                ID2D1SolidColorBrush* dotBrush = null;
                try
                {
                    var bg = highContrast
                        ? new D2D1_COLOR_F { r = 0f, g = 0f, b = 0f, a = 1f }
                        : (lightTheme
                            ? new D2D1_COLOR_F { r = 0.85f, g = 0.87f, b = 0.90f, a = 0.85f }
                            : new D2D1_COLOR_F { r = 0.10f, g = 0.13f, b = 0.18f, a = 0.85f });
                    dc->Clear(&bg);

                    var actCol = new D2D1_COLOR_F { r = 0.22f, g = 0.74f, b = 0.97f, a = 0.98f };
                    var dimCol = lightTheme
                        ? new D2D1_COLOR_F { r = 0.35f, g = 0.40f, b = 0.48f, a = 0.55f }
                        : new D2D1_COLOR_F { r = 0.65f, g = 0.72f, b = 0.82f, a = 0.45f };
                    dc->CreateSolidColorBrush(&actCol, null, &activeBrush);
                    dc->CreateSolidColorBrush(&dimCol, null, &dotBrush);

                    float totalDotsW = (pi.PageCount - 1) * PageIndicatorDotSpacingPx;
                    float startX = offset.X + (w - totalDotsW) * 0.5f;
                    float cy = offset.Y + h * 0.5f;

                    for (int i = 0; i < pi.PageCount; i++)
                    {
                        bool active = i == pi.ActiveIndex;
                        float r = active ? 5f : 3.5f;
                        float cx = startX + i * PageIndicatorDotSpacingPx;
                        var rr = new D2D1_ROUNDED_RECT
                        {
                            rect = new D2D_RECT_F { left = cx - r, top = cy - r, right = cx + r, bottom = cy + r },
                            radiusX = r,
                            radiusY = r
                        };
                        var brush = active ? activeBrush : dotBrush;
                        if (brush is not null)
                            dc->FillRoundedRectangle(&rr, (ID2D1Brush*)brush);
                    }
                }
                finally
                {
                    if (dotBrush is not null) dotBrush->Release();
                    if (activeBrush is not null) activeBrush->Release();
                    dc->Release();
                    surface->EndDraw();
                }
            }

            visual->SetOffsetX(pi.CenterHostX - w * 0.5f);
            visual->SetOffsetY(pi.BottomHostY - h - 14f);
            visual->SetContent((Windows.Win32.System.Com.IUnknown*)surface);
            _rootVisual->AddVisual((IDCompositionVisual*)visual, false, null);
            _activeChildVisuals.Add((nint)visual);
            visual = null;
        }
        finally
        {
            if (clip is not null) clip->Release();
            if (surface is not null) surface->Release();
            if (visual is not null) visual->Release();
        }
    }

    private void AddQuickSearchOverlayVisual(QuickSearchOverlayModel qs, bool lightTheme, bool highContrast)
    {
        const float rowH = 34f;
        const float pad = 10f;
        int visibleRows = Math.Max(1, Math.Min(qs.Hits.Count, 8));
        uint w = (uint)Math.Max(280, Math.Ceiling(qs.WidthPx));
        uint h = (uint)Math.Ceiling(pad * 2 + visibleRows * rowH);

        IDCompositionVisual2* visual = null;
        IDCompositionSurface* surface = null;
        IDCompositionRectangleClip* clip = null;
        try
        {
            _dcompDevice->CreateVisual(&visual);
            if (visual is null) return;
            _dcompDevice->CreateSurface(w, h, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_PREMULTIPLIED, &surface);
            if (surface is null) return;

            _dcompDevice->CreateRectangleClip(&clip);
            if (clip is not null)
            {
                clip->SetLeft(0);
                clip->SetTop(0);
                clip->SetRight(w);
                clip->SetBottom(h);
                clip->SetTopLeftRadiusX(10f);
                clip->SetTopLeftRadiusY(10f);
                clip->SetTopRightRadiusX(10f);
                clip->SetTopRightRadiusY(10f);
                clip->SetBottomLeftRadiusX(10f);
                clip->SetBottomLeftRadiusY(10f);
                clip->SetBottomRightRadiusX(10f);
                clip->SetBottomRightRadiusY(10f);
                visual->SetClip((IDCompositionClip*)clip);
            }

            ID2D1DeviceContext* dc = null;
            Point offset = default;
            Guid iidDc = typeof(ID2D1DeviceContext).GUID;
            surface->BeginDraw((RECT*)null, &iidDc, (void**)&dc, &offset);
            if (dc is not null)
            {
                ID2D1SolidColorBrush* textBrush = null;
                ID2D1SolidColorBrush* subtleBrush = null;
                ID2D1SolidColorBrush* selectBrush = null;
                ID2D1SolidColorBrush* borderBrush = null;
                try
                {
                    float ox = offset.X;
                    float oy = offset.Y;
                    var bg = highContrast
                        ? new D2D1_COLOR_F { r = 0f, g = 0f, b = 0f, a = 1f }
                        : (lightTheme
                            ? new D2D1_COLOR_F { r = 0.92f, g = 0.93f, b = 0.95f, a = 0.96f }
                            : new D2D1_COLOR_F { r = 0.10f, g = 0.13f, b = 0.18f, a = 0.96f });
                    dc->Clear(&bg);

                    var textCol = lightTheme
                        ? new D2D1_COLOR_F { r = 0.08f, g = 0.10f, b = 0.14f, a = 1f }
                        : new D2D1_COLOR_F { r = 0.95f, g = 0.97f, b = 1f, a = 1f };
                    var subCol = lightTheme
                        ? new D2D1_COLOR_F { r = 0.32f, g = 0.36f, b = 0.44f, a = 0.85f }
                        : new D2D1_COLOR_F { r = 0.62f, g = 0.70f, b = 0.82f, a = 0.85f };
                    var selCol = new D2D1_COLOR_F { r = 0.22f, g = 0.62f, b = 0.95f, a = 0.35f };
                    var brdCol = new D2D1_COLOR_F { r = 0.22f, g = 0.74f, b = 0.97f, a = 0.65f };

                    dc->CreateSolidColorBrush(&textCol, null, &textBrush);
                    dc->CreateSolidColorBrush(&subCol, null, &subtleBrush);
                    dc->CreateSolidColorBrush(&selCol, null, &selectBrush);
                    dc->CreateSolidColorBrush(&brdCol, null, &borderBrush);

                    if (qs.Hits.Count == 0 && _listRowFormat is not null && subtleBrush is not null)
                    {
                        string msg = string.IsNullOrWhiteSpace(qs.Query)
                            ? "Type to search across all Hedges & Portals (Esc to close)..."
                            : "No matching items found.";
                        var r = new D2D_RECT_F { left = ox + 14f, top = oy + pad, right = ox + w - 14f, bottom = oy + pad + rowH };
                        DrawText(dc, msg, _listRowFormat, r, subtleBrush);
                    }
                    else
                    {
                        int count = Math.Min(qs.Hits.Count, 8);
                        for (int i = 0; i < count; i++)
                        {
                            var hit = qs.Hits[i];
                            float rowY = oy + pad + i * rowH;

                            if (hit.IsSelected && selectBrush is not null)
                            {
                                var pill = new D2D1_ROUNDED_RECT
                                {
                                    rect = new D2D_RECT_F { left = ox + 8f, top = rowY + 1f, right = ox + w - 8f, bottom = rowY + rowH - 1f },
                                    radiusX = 6f,
                                    radiusY = 6f
                                };
                                dc->FillRoundedRectangle(&pill, (ID2D1Brush*)selectBrush);
                            }

                            var iconRect = new D2D_RECT_F
                            {
                                left = ox + 14f,
                                top = rowY + (rowH - 20f) * 0.5f,
                                right = ox + 34f,
                                bottom = rowY + (rowH + 20f) * 0.5f
                            };
                            if (hit.Icon is { Width: > 0, Height: > 0 } icon)
                                DrawBgraIcon(dc, icon, iconRect);

                            if (_listRowFormat is not null && textBrush is not null)
                            {
                                var nameRect = new D2D_RECT_F { left = ox + 42f, top = rowY, right = ox + w - 150f, bottom = rowY + rowH };
                                DrawText(dc, hit.Label, _listRowFormat, nameRect, textBrush);
                            }

                            if (_listMetaFormat is not null && subtleBrush is not null)
                            {
                                var srcRect = new D2D_RECT_F { left = ox + w - 146f, top = rowY, right = ox + w - 14f, bottom = rowY + rowH };
                                DrawText(dc, hit.ContainerTitle, _listMetaFormat, srcRect, subtleBrush);
                            }
                        }
                    }

                    if (borderBrush is not null)
                    {
                        var rr = new D2D1_ROUNDED_RECT
                        {
                            rect = new D2D_RECT_F { left = ox + 0.75f, top = oy + 0.75f, right = ox + w - 0.75f, bottom = oy + h - 0.75f },
                            radiusX = 10f,
                            radiusY = 10f
                        };
                        dc->DrawRoundedRectangle(&rr, (ID2D1Brush*)borderBrush, 1.5f, null);
                    }
                }
                finally
                {
                    if (borderBrush is not null) borderBrush->Release();
                    if (selectBrush is not null) selectBrush->Release();
                    if (subtleBrush is not null) subtleBrush->Release();
                    if (textBrush is not null) textBrush->Release();
                    dc->Release();
                    surface->EndDraw();
                }
            }

            visual->SetOffsetX(qs.LeftHostX);
            visual->SetOffsetY(qs.TopHostY);
            visual->SetContent((Windows.Win32.System.Com.IUnknown*)surface);
            _rootVisual->AddVisual((IDCompositionVisual*)visual, false, null);
            _activeChildVisuals.Add((nint)visual);
            visual = null;
        }
        finally
        {
            if (clip is not null) clip->Release();
            if (surface is not null) surface->Release();
            if (visual is not null) visual->Release();
        }
    }

    private static void DrawBgraIcon(ID2D1DeviceContext* dc, ExtractedIconBgra icon, D2D_RECT_F destRect)
    {
        var props = new D2D1_BITMAP_PROPERTIES
        {
            pixelFormat = new D2D1_PIXEL_FORMAT
            {
                format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED
            },
            dpiX = 96f,
            dpiY = 96f
        };

        ID2D1Bitmap* bmp = null;
        fixed (byte* pPixels = icon.PremultipliedBgra)
        {
            var size = new D2D_SIZE_U { width = (uint)icon.Width, height = (uint)icon.Height };
            dc->CreateBitmap(size, pPixels, (uint)(icon.Width * 4), &props, &bmp);
        }

        if (bmp is not null)
        {
            try
            {
                dc->DrawBitmap(bmp, &destRect, 1f, D2D1_BITMAP_INTERPOLATION_MODE.D2D1_BITMAP_INTERPOLATION_MODE_LINEAR, null);
            }
            finally
            {
                bmp->Release();
            }
        }
    }

    private static void DrawText(ID2D1DeviceContext* dc, string text, IDWriteTextFormat* format, D2D_RECT_F rect, ID2D1SolidColorBrush* brush)
    {
        fixed (char* pText = text)
        {
            dc->DrawText(pText, (uint)text.Length, format, &rect, (ID2D1Brush*)brush, D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_CLIP, DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL);
        }
    }

    public void ReleaseDeviceResources()
    {
        ClearChildVisuals();
        if (_listMetaFormat is not null) { _listMetaFormat->Release(); _listMetaFormat = null; }
        if (_listRowFormat is not null) { _listRowFormat->Release(); _listRowFormat = null; }
        if (_titleFormat is not null) { _titleFormat->Release(); _titleFormat = null; }
        if (_itemLabelFormat is not null) { _itemLabelFormat->Release(); _itemLabelFormat = null; }
        if (_dwriteFactory is not null) { _dwriteFactory->Release(); _dwriteFactory = null; }
        if (_rootVisual is not null) { _rootVisual->Release(); _rootVisual = null; }
        if (_target is not null) { _target->Release(); _target = null; }
        if (_dcompDevice is not null) { _dcompDevice->Release(); _dcompDevice = null; }
        if (_d2dDevice is not null) { _d2dDevice->Release(); _d2dDevice = null; }
        if (_d2dFactory is not null) { _d2dFactory->Release(); _d2dFactory = null; }
        if (_dxgiDevice is not null) { _dxgiDevice->Release(); _dxgiDevice = null; }
        if (_d3dDevice is not null) { _d3dDevice->Release(); _d3dDevice = null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseDeviceResources();
    }
}
