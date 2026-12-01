using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Hedges.Settings.Host.NativeWebView2;

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

internal static unsafe partial class WebView2Native
{
    private static readonly StrategyBasedComWrappers ComWrappers = new();

    [LibraryImport("WebView2Loader.dll", EntryPoint = "CreateCoreWebView2EnvironmentWithOptions", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int CreateCoreWebView2EnvironmentWithOptions(
        string? browserExecutableFolder,
        string? userDataFolder,
        nint environmentOptions,
        nint environmentCreatedHandler);

    [LibraryImport("ole32.dll")]
    internal static partial int OleInitialize(nint reserved);

    [LibraryImport("ole32.dll")]
    internal static partial void OleUninitialize();

    [LibraryImport("ole32.dll")]
    internal static partial void CoTaskMemFree(nint ptr);

    internal static readonly Guid IidEnvironmentCompletedHandler = new("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d");
    internal static readonly Guid IidControllerCompletedHandler = new("6c4819f3-c9b7-4260-8127-c9f5bde7f68c");
    internal static readonly Guid IidWebMessageReceivedHandler = new("57213f19-00e6-49fa-8e07-898ea01ecbd2");
    internal static readonly Guid IidNavigationStartingHandler = new("9adbe429-f36d-432b-9ddc-f8881fbd76e3");

    /// <summary>
    /// Creates a CCW for <paramref name="comClass"/> and QueryInterfaces for <paramref name="iid"/> so the
    /// returned pointer points directly to the target interface vtable (not raw IUnknown*).
    /// </summary>
    internal static nint CreateComInterfacePointer(object comClass, Guid iid)
    {
        nint unk = ComWrappers.GetOrCreateComInterfaceForObject(comClass, CreateComInterfaceFlags.None);
        try
        {
            int hr = Marshal.QueryInterface(unk, in iid, out nint ifacePtr);
            if (hr < 0 || ifacePtr == nint.Zero)
                Marshal.ThrowExceptionForHR(hr);
            return ifacePtr;
        }
        finally
        {
            _ = Marshal.Release(unk);
        }
    }

    internal static void ReleaseCom(ref nint ptr)
    {
        if (ptr != nint.Zero)
        {
            var p = ptr;
            ptr = nint.Zero;
            var vtbl = *(nint**)p;
            ((delegate* unmanaged[Stdcall]<nint, uint>)vtbl[2])(p);
        }
    }

    internal static string? ReadAndFreeCoTaskMemString(nint ptr)
    {
        if (ptr == nint.Zero) return null;
        try
        {
            return Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            CoTaskMemFree(ptr);
        }
    }

    // --- ICoreWebView2Environment (IID: b96d755e-0319-4e92-a296-23436f46a1fc) ---
    internal static int Environment_CreateController(nint env, nint parentHwnd, nint handler)
    {
        var vtbl = *(nint**)env;
        return ((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)vtbl[3])(env, parentHwnd, handler);
    }

    // --- ICoreWebView2Controller (IID: 4d00c0d1-9434-4eb6-8078-8697a560334f) ---
    internal static int Controller_PutIsVisible(nint controller, bool visible)
    {
        var vtbl = *(nint**)controller;
        return ((delegate* unmanaged[Stdcall]<nint, int, int>)vtbl[4])(controller, visible ? 1 : 0);
    }

    internal static int Controller_PutBounds(nint controller, NativeRect bounds)
    {
        var vtbl = *(nint**)controller;
        return ((delegate* unmanaged[Stdcall]<nint, NativeRect, int>)vtbl[6])(controller, bounds);
    }

    internal static int Controller_NotifyParentWindowPositionChanged(nint controller)
    {
        var vtbl = *(nint**)controller;
        return ((delegate* unmanaged[Stdcall]<nint, int>)vtbl[23])(controller);
    }

    internal static int Controller_Close(nint controller)
    {
        var vtbl = *(nint**)controller;
        return ((delegate* unmanaged[Stdcall]<nint, int>)vtbl[24])(controller);
    }

    internal static int Controller_GetCoreWebView2(nint controller, out nint webView)
    {
        nint wv = nint.Zero;
        var vtbl = *(nint**)controller;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[25])(controller, &wv);
        webView = wv;
        return hr;
    }

    // --- ICoreWebView2 (IID: 76eceacb-0462-4d94-ac83-423a6793775e) ---
    internal static int WebView_GetSettings(nint webView, out nint settings)
    {
        nint s = nint.Zero;
        var vtbl = *(nint**)webView;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[3])(webView, &s);
        settings = s;
        return hr;
    }

    internal static int WebView_NavigateToString(nint webView, string html)
    {
        var vtbl = *(nint**)webView;
        fixed (char* pHtml = html)
        {
            return ((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[6])(webView, pHtml);
        }
    }

    internal static int WebView_AddNavigationStarting(nint webView, nint handler, out long token)
    {
        long t = 0;
        var vtbl = *(nint**)webView;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint, long*, int>)vtbl[7])(webView, handler, &t);
        token = t;
        return hr;
    }

    internal static int WebView_PostWebMessageAsJson(nint webView, string json)
    {
        var vtbl = *(nint**)webView;
        fixed (char* pJson = json)
        {
            return ((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[32])(webView, pJson);
        }
    }

    internal static int WebView_AddWebMessageReceived(nint webView, nint handler, out long token)
    {
        long t = 0;
        var vtbl = *(nint**)webView;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint, long*, int>)vtbl[34])(webView, handler, &t);
        token = t;
        return hr;
    }

    // --- ICoreWebView2Settings (IID: e562e4f0-d7fa-43ac-8d71-c05150499f00) ---
    internal static void Settings_ConfigureHardened(nint settings, bool allowDevTools)
    {
        var vtbl = *(nint**)settings;
        ((delegate* unmanaged[Stdcall]<nint, int, int>)vtbl[4])(settings, 1);  // IsScriptEnabled = true
        ((delegate* unmanaged[Stdcall]<nint, int, int>)vtbl[6])(settings, 1);  // IsWebMessageEnabled = true
        ((delegate* unmanaged[Stdcall]<nint, int, int>)vtbl[8])(settings, 0);  // AreDefaultScriptDialogsEnabled = false
        ((delegate* unmanaged[Stdcall]<nint, int, int>)vtbl[10])(settings, 0); // IsStatusBarEnabled = false
        ((delegate* unmanaged[Stdcall]<nint, int, int>)vtbl[12])(settings, allowDevTools ? 1 : 0); // AreDevToolsEnabled
        ((delegate* unmanaged[Stdcall]<nint, int, int>)vtbl[14])(settings, 0); // AreDefaultContextMenusEnabled = false
        ((delegate* unmanaged[Stdcall]<nint, int, int>)vtbl[18])(settings, 0); // IsZoomControlEnabled = false
    }

    // --- ICoreWebView2WebMessageReceivedEventArgs (IID: 0f99a40c-e962-4207-9e92-e3d542eff849) ---
    internal static string? WebMessageArgs_GetJson(nint args)
    {
        nint pJson = nint.Zero;
        var vtbl = *(nint**)args;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[4])(args, &pJson);
        return hr >= 0 ? ReadAndFreeCoTaskMemString(pJson) : null;
    }

    // --- ICoreWebView2NavigationStartingEventArgs (IID: 5b495469-e119-438a-9b18-7604f25f2e49) ---
    internal static string? NavigationArgs_GetUri(nint args)
    {
        nint pUri = nint.Zero;
        var vtbl = *(nint**)args;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)vtbl[3])(args, &pUri);
        return hr >= 0 ? ReadAndFreeCoTaskMemString(pUri) : null;
    }

    internal static void NavigationArgs_Cancel(nint args)
    {
        var vtbl = *(nint**)args;
        ((delegate* unmanaged[Stdcall]<nint, int, int>)vtbl[8])(args, 1);
    }
}

[GeneratedComInterface]
[Guid("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d")]
internal partial interface ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler
{
    [PreserveSig]
    int Invoke(int errorCode, nint createdEnvironment);
}

[GeneratedComInterface]
[Guid("6c4819f3-c9b7-4260-8127-c9f5bde7f68c")]
internal partial interface ICoreWebView2CreateCoreWebView2ControllerCompletedHandler
{
    [PreserveSig]
    int Invoke(int errorCode, nint createdController);
}

[GeneratedComInterface]
[Guid("57213f19-00e6-49fa-8e07-898ea01ecbd2")]
internal partial interface ICoreWebView2WebMessageReceivedEventHandler
{
    [PreserveSig]
    int Invoke(nint sender, nint args);
}

[GeneratedComInterface]
[Guid("9adbe429-f36d-432b-9ddc-f8881fbd76e3")]
internal partial interface ICoreWebView2NavigationStartingEventHandler
{
    [PreserveSig]
    int Invoke(nint sender, nint args);
}

[GeneratedComClass]
internal sealed partial class EnvironmentCompletedHandler(Action<int, nint> callback)
    : ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler
{
    public int Invoke(int errorCode, nint createdEnvironment)
    {
        callback(errorCode, createdEnvironment);
        return 0;
    }
}

[GeneratedComClass]
internal sealed partial class ControllerCompletedHandler(Action<int, nint> callback)
    : ICoreWebView2CreateCoreWebView2ControllerCompletedHandler
{
    public int Invoke(int errorCode, nint createdController)
    {
        callback(errorCode, createdController);
        return 0;
    }
}

[GeneratedComClass]
internal sealed partial class WebMessageReceivedHandler(Action<string> callback)
    : ICoreWebView2WebMessageReceivedEventHandler
{
    public int Invoke(nint sender, nint args)
    {
        var json = WebView2Native.WebMessageArgs_GetJson(args);
        if (!string.IsNullOrEmpty(json))
            callback(json);
        return 0;
    }
}

[GeneratedComClass]
internal sealed partial class NavigationStartingHandler : ICoreWebView2NavigationStartingEventHandler
{
    public int Invoke(nint sender, nint args)
    {
        // ADR-003 Security Hardening: allow only about:blank / embedded NavigateToString data URIs; block all external URLs.
        var uri = WebView2Native.NavigationArgs_GetUri(args);
        if (!string.IsNullOrEmpty(uri) &&
            !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
            !uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            WebView2Native.NavigationArgs_Cancel(args);
        }
        return 0;
    }
}
