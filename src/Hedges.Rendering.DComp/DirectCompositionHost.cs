using System.Drawing;
using System.Runtime.InteropServices;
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
    public const float IconDrawSizePx = 44f;
    public const float GridPaddingPx = 10f;

    private readonly Action<string>? _log;
    private readonly List<nint> _activeChildVisuals = [];

    private ID3D11Device* _d3dDevice;
    private IDXGIDevice* _dxgiDevice;
    private ID2D1Factory2* _d2dFactory;
    private ID2D1Device1* _d2dDevice;
    private IDWriteFactory* _dwriteFactory;
    private IDWriteTextFormat* _titleFormat;
    private IDWriteTextFormat* _itemLabelFormat;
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
                AddContainerVisual(container, scene.IsLightTheme, scene.IsHighContrast);
            }

            if (scene.RightDragRubberBand is { Width: >= 8, Height: >= 8 } rb)
            {
                AddRubberBandVisual(rb);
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

    private void AddContainerVisual(RenderedContainerModel c, bool lightTheme, bool highContrast)
    {
        uint widthPx = (uint)Math.Max(64, Math.Ceiling(c.Width));
        uint heightPx = (uint)Math.Max(32, Math.Ceiling(c.Height));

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

            PaintContainerSurface(surface, c, widthPx, heightPx, lightTheme, highContrast);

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
        bool highContrast)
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

        try
        {
            float ox = offset.X;
            float oy = offset.Y;

            // Theme-aware premultiplied colors (FR-066, NFR-026 High Contrast).
            D2D1_COLOR_F bodyColor = highContrast
                ? new D2D1_COLOR_F { r = 0f, g = 0f, b = 0f, a = 1f }
                : (lightTheme
                    ? new D2D1_COLOR_F { r = 0.80f, g = 0.82f, b = 0.85f, a = 0.84f }
                    : new D2D1_COLOR_F { r = 0.08f, g = 0.10f, b = 0.14f, a = 0.82f });

            D2D1_COLOR_F headerColor = highContrast
                ? new D2D1_COLOR_F { r = 0.05f, g = 0.05f, b = 0.05f, a = 1f }
                : (lightTheme
                    ? new D2D1_COLOR_F { r = 0.74f, g = 0.77f, b = 0.82f, a = 0.90f }
                    : new D2D1_COLOR_F { r = 0.13f, g = 0.17f, b = 0.24f, a = 0.90f });

            D2D1_COLOR_F borderColor = c.IsDropTarget
                ? new D2D1_COLOR_F { r = 0.22f, g = 0.74f, b = 0.97f, a = 0.98f }
                : (highContrast
                    ? new D2D1_COLOR_F { r = 1f, g = 1f, b = 0f, a = 1f }
                    : (lightTheme
                        ? new D2D1_COLOR_F { r = 0.30f, g = 0.33f, b = 0.38f, a = 0.45f }
                        : new D2D1_COLOR_F { r = 0.60f, g = 0.70f, b = 0.85f, a = 0.35f }));

            D2D1_COLOR_F textColor = highContrast
                ? new D2D1_COLOR_F { r = 1f, g = 1f, b = 1f, a = 1f }
                : (lightTheme
                    ? new D2D1_COLOR_F { r = 0.08f, g = 0.10f, b = 0.14f, a = 0.98f }
                    : new D2D1_COLOR_F { r = 0.94f, g = 0.96f, b = 0.99f, a = 0.98f });

            D2D1_COLOR_F subtleColor = lightTheme
                ? new D2D1_COLOR_F { r = 0.25f, g = 0.28f, b = 0.34f, a = 0.65f }
                : new D2D1_COLOR_F { r = 0.65f, g = 0.72f, b = 0.82f, a = 0.65f };

            D2D1_COLOR_F hoverColor = lightTheme
                ? new D2D1_COLOR_F { r = 0.18f, g = 0.48f, b = 0.85f, a = 0.18f }
                : new D2D1_COLOR_F { r = 0.35f, g = 0.68f, b = 0.98f, a = 0.22f };

            D2D1_COLOR_F selectColor = new D2D1_COLOR_F { r = 0.22f, g = 0.62f, b = 0.95f, a = 0.38f };

            dc->Clear(&bodyColor);
            dc->CreateSolidColorBrush(&headerColor, null, &headerBrush);
            dc->CreateSolidColorBrush(&borderColor, null, &borderBrush);
            dc->CreateSolidColorBrush(&textColor, null, &textBrush);
            dc->CreateSolidColorBrush(&subtleColor, null, &subtleBrush);
            dc->CreateSolidColorBrush(&hoverColor, null, &hoverBrush);
            dc->CreateSolidColorBrush(&selectColor, null, &selectBrush);

            // Header bar
            var headerRect = new D2D_RECT_F { left = ox, top = oy, right = ox + widthPx, bottom = oy + HeaderHeightPx };
            if (headerBrush is not null)
                dc->FillRectangle(&headerRect, (ID2D1Brush*)headerBrush);

            // Header title + status chevron
            string displayTitle = c.IsPrivacyMasked ? "Protected Hedge" : (string.IsNullOrWhiteSpace(c.Title) ? "Untitled" : c.Title);
            string glyph = (c.IsLocked ? "🔒 " : string.Empty) + (c.IsRolledUp ? "▸" : "▾");
            if (_titleFormat is not null && textBrush is not null)
            {
                var titleRect = new D2D_RECT_F { left = ox + 12f, top = oy, right = ox + widthPx - 44f, bottom = oy + HeaderHeightPx };
                DrawText(dc, displayTitle, _titleFormat, titleRect, textBrush);

                var glyphRect = new D2D_RECT_F { left = ox + widthPx - 36f, top = oy, right = ox + widthPx - 8f, bottom = oy + HeaderHeightPx };
                DrawText(dc, glyph, _titleFormat, glyphRect, subtleBrush is not null ? subtleBrush : textBrush);
            }

            // Expanded icon grid
            if (!c.IsRolledUp && c.Items.Count > 0)
            {
                var clipRect = new D2D_RECT_F { left = ox + 2f, top = oy + HeaderHeightPx + 2f, right = ox + widthPx - 2f, bottom = oy + heightPx - 2f };
                dc->PushAxisAlignedClip(&clipRect, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
                try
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

                        // Hover / Selection highlight pill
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

                        // Icon bitmap or placeholder silhouette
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

                        // Label text (2 lines centered) or redacted bar in Privacy Mode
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

                    // Subtle vertical scrollbar thumb if content overflows (FR-006)
                    int totalRows = (c.Items.Count + cols - 1) / cols;
                    float totalHeight = totalRows * ItemCellHeightPx + GridPaddingPx * 2;
                    float viewportHeight = heightPx - HeaderHeightPx;
                    if (totalHeight > viewportHeight && subtleBrush is not null)
                    {
                        float thumbRatio = Math.Clamp(viewportHeight / totalHeight, 0.12f, 1f);
                        float thumbHeight = viewportHeight * thumbRatio;
                        float maxScroll = Math.Max(1f, totalHeight - viewportHeight);
                        float scrollRatio = Math.Clamp(c.ScrollOffsetPx / maxScroll, 0f, 1f);
                        float thumbY = oy + HeaderHeightPx + scrollRatio * (viewportHeight - thumbHeight);
                        var thumb = new D2D1_ROUNDED_RECT
                        {
                            rect = new D2D_RECT_F { left = ox + widthPx - 7f, top = thumbY + 2f, right = ox + widthPx - 3f, bottom = thumbY + thumbHeight - 2f },
                            radiusX = 2f,
                            radiusY = 2f
                        };
                        dc->FillRoundedRectangle(&thumb, (ID2D1Brush*)subtleBrush);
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
