using System.Drawing;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.DirectComposition;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;

namespace Hedges.Rendering.DComp;

/// <summary>
/// Single shared minimum-power D3D11 (DXGI_GPU_PREFERENCE_MINIMUM_POWER) + Direct2D 1.3 + DirectComposition
/// device &amp; per-container surface host (ADR-005, Arch 03 §1-2, NFR-002, NFR-022).
/// Uses CsWin32 allowMarshaling:false raw COM vtables (zero RCW overhead, immune to x64/ARM64 struct-return ABI bugs).
/// </summary>
public sealed unsafe class DirectCompositionHost : IDisposable
{
    private ID3D11Device* _d3dDevice;
    private IDXGIDevice* _dxgiDevice;
    private ID2D1Factory2* _d2dFactory;
    private ID2D1Device1* _d2dDevice;
    private IDCompositionDesktopDevice* _dcompDevice;
    private IDCompositionTarget* _target;
    private IDCompositionVisual2* _rootVisual;
    private bool _disposed;

    public bool IsInitialized => _dcompDevice is not null;

    public bool InitializeForHwnd(nint hwnd)
    {
        ReleaseDeviceResources();

        try
        {
            // 1. Select minimum-power iGPU adapter (NFR-022: never wake discrete GPU on hybrid laptops).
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

            // 2. Create single shared D3D11 device with BGRA support for Direct2D/DirectComposition.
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
                return false;

            // 3. Query IDXGIDevice & create Direct2D 1.3 factory/device.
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

            // 4. Create DirectComposition desktop device & bind target AFTER SetParent (Arch 02 §1.2).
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
            return true;
        }
        catch (COMException)
        {
            ReleaseDeviceResources();
            return false;
        }
    }

    /// <summary>
    /// Spike 2.0 helper: allocates a compact per-container IDCompositionSurface with arbitrary rounded clip (FR-067)
    /// and paints a translucent test card directly via Direct2D without any full-desktop swap chain.
    /// </summary>
    public bool RenderSampleSpikeContainer(float xPx, float yPx, uint widthPx, uint heightPx, float cornerRadiusPx)
    {
        if (_dcompDevice is null || _rootVisual is null) return false;

        IDCompositionVisual2* visual = null;
        IDCompositionSurface* surface = null;
        IDCompositionRectangleClip* clip = null;

        try
        {
            _dcompDevice->CreateVisual(&visual);
            if (visual is null) return false;

            _dcompDevice->CreateSurface(widthPx, heightPx, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_PREMULTIPLIED, &surface);
            if (surface is null) return false;

            _dcompDevice->CreateRectangleClip(&clip);
            if (clip is not null)
            {
                clip->SetLeft(0);
                clip->SetTop(0);
                clip->SetRight(widthPx);
                clip->SetBottom(heightPx);
                clip->SetTopLeftRadiusX(cornerRadiusPx);
                clip->SetTopLeftRadiusY(cornerRadiusPx);
                clip->SetTopRightRadiusX(cornerRadiusPx);
                clip->SetTopRightRadiusY(cornerRadiusPx);
                clip->SetBottomLeftRadiusX(cornerRadiusPx);
                clip->SetBottomLeftRadiusY(cornerRadiusPx);
                clip->SetBottomRightRadiusX(cornerRadiusPx);
                clip->SetBottomRightRadiusY(cornerRadiusPx);
                visual->SetClip((IDCompositionClip*)clip);
            }

            ID2D1DeviceContext* dc = null;
            Point offset = default;
            Guid iidDc = typeof(ID2D1DeviceContext).GUID;
            surface->BeginDraw((RECT*)null, &iidDc, (void**)&dc, &offset);
            if (dc is not null)
            {
                try
                {
                    var clearColor = new D2D1_COLOR_F { r = 0.12f, g = 0.14f, b = 0.18f, a = 0.78f };
                    dc->Clear(&clearColor);
                }
                finally
                {
                    dc->Release();
                    surface->EndDraw();
                }
            }

            visual->SetOffsetX(xPx);
            visual->SetOffsetY(yPx);
            visual->SetContent((Windows.Win32.System.Com.IUnknown*)surface);
            _rootVisual->AddVisual((IDCompositionVisual*)visual, false, null);
            _dcompDevice->Commit();
            return true;
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            if (clip is not null) clip->Release();
            if (surface is not null) surface->Release();
            if (visual is not null) visual->Release();
        }
    }

    public void ReleaseDeviceResources()
    {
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
