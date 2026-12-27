using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Hedges.Ipc.Contracts;
using Hedges.Settings.Host.Ipc;
using Hedges.Settings.Host.NativeWebView2;
using Microsoft.Win32;

namespace Hedges.Settings.Host;

/// <summary>
/// Isolated, on-demand Control Center &amp; Onboarding window (ADR-002, ADR-003):
/// - Hosted inside hedges-host.exe --settings, exits completely when closed (0 MB idle RAM).
/// - Uses native WebView2Loader.dll + verified [GeneratedComInterface] bindings (zero managed WebView2 SDK).
/// - Explicitly pins userDataFolder to %LOCALAPPDATA%\Hedges\WebView2\ (or .\data\WebView2\ in Portable Mode).
/// - Routes all UI actions through a single duplex Named Pipe session for crash-safe auto-revert live preview.
/// </summary>
public static partial class SettingsWindow
{
    private const string WindowClassName = "HedgesControlCenterWindowClass";
    private const uint WmPostBridgeJson = 0x0400 + 201; // WM_USER + 201
    private const uint WmSize = 0x0005;
    private const uint WmMove = 0x0003;
    private const uint WmDestroy = 0x0002;
    private const uint WsOverlappedWindow = 0x00CF0000;
    private const uint WsVisible = 0x10000000;
    private const int SwRestore = 9;
    private const int SwShow = 5;
    private const int DwmwaUseImmersiveDarkMode = 20;

    private static SettingsWindowState? s_state;

    public static void FocusExistingWindowIfOpen()
    {
        nint existing = FindWindowW(WindowClassName, null);
        if (existing != nint.Zero)
        {
            _ = ShowWindow(existing, SwRestore);
            _ = SetForegroundWindow(existing);
        }
    }

    public static int Run(bool startInOnboarding, Action<string>? log = null)
    {
        _ = WebView2Native.OleInitialize(nint.Zero);
        try
        {
            var userDataFolder = ResolveWebView2UserDataFolder();
            Directory.CreateDirectory(userDataFolder);

            using var state = new SettingsWindowState(startInOnboarding, userDataFolder, log);
            s_state = state;

            if (!state.CreateWindow())
            {
                log?.Invoke("SettingsWindow: CreateWindowExW failed.");
                return CliExitCodes.RuntimeError;
            }

            state.InitializeWebView2();

            RunMessageLoop();
            return CliExitCodes.Success;
        }
        finally
        {
            s_state = null;
            WebView2Native.OleUninitialize();
        }
    }

    private static unsafe void RunMessageLoop()
    {
        MSG msg;
        while (GetMessageW(&msg, nint.Zero, 0, 0) > 0)
        {
            _ = TranslateMessage(&msg);
            _ = DispatchMessageW(&msg);
        }
    }

    private static string ResolveWebView2UserDataFolder()
    {
        var portableMarker = Path.Combine(AppContext.BaseDirectory, ".portable");
        if (File.Exists(portableMarker))
            return Path.Combine(AppContext.BaseDirectory, "data", "WebView2");

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Hedges",
            "WebView2");
    }

    private static bool IsSystemLightTheme()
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

    private sealed class SettingsWindowState : IDisposable
    {
        private readonly bool _startInOnboarding;
        private readonly string _userDataFolder;
        private readonly Action<string>? _log;
        private readonly SettingsIpcClient _ipc = new();
        private readonly ConcurrentQueue<string> _outboundJsonQueue = new();

        private nint _hwnd;
        private nint _envPtr;
        private nint _controllerPtr;
        private nint _webViewPtr;

        // Keep CCW handler instances rooted while WebView2 is alive.
        private EnvironmentCompletedHandler? _envHandler;
        private ControllerCompletedHandler? _ctrlHandler;
        private WebMessageReceivedHandler? _msgHandler;
        private NavigationStartingHandler? _navHandler;
        private nint _envHandlerPtr;
        private nint _ctrlHandlerPtr;
        private nint _msgHandlerPtr;
        private nint _navHandlerPtr;

        public SettingsWindowState(bool startInOnboarding, string userDataFolder, Action<string>? log)
        {
            _startInOnboarding = startInOnboarding;
            _userDataFolder = userDataFolder;
            _log = log;
        }

        public unsafe bool CreateWindow()
        {
            nint hInstance = GetModuleHandleW(null);
            nint hBigIcon = LoadImageW(hInstance, (nint)32512, 1, GetSystemMetrics(11), GetSystemMetrics(12), 0);
            nint hSmallIcon = LoadImageW(hInstance, (nint)32512, 1, GetSystemMetrics(49), GetSystemMetrics(50), 0);
            fixed (char* cls = WindowClassName)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = &StaticWndProc,
                    hInstance = hInstance,
                    hIcon = hBigIcon,
                    hIconSm = hSmallIcon,
                    hCursor = LoadCursorW(nint.Zero, (nint)32512), // IDC_ARROW
                    hbrBackground = (nint)6, // COLOR_WINDOW + 1
                    lpszClassName = cls
                };
                _ = RegisterClassExW(&wc);
            }

            int width = 1020;
            int height = 700;
            int screenW = GetSystemMetrics(0); // SM_CXSCREEN
            int screenH = GetSystemMetrics(1); // SM_CYSCREEN
            int x = Math.Max(40, (screenW - width) / 2);
            int y = Math.Max(40, (screenH - height) / 2);

            string title = _startInOnboarding ? "Welcome to Hedges" : "Hedges Control Center";
            _hwnd = CreateWindowExW(
                0,
                WindowClassName,
                title,
                WsOverlappedWindow | WsVisible,
                x, y, width, height,
                nint.Zero, nint.Zero, hInstance, nint.Zero);

            if (_hwnd == nint.Zero)
                return false;

            int darkMode = IsSystemLightTheme() ? 0 : 1;
            _ = DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkMode, &darkMode, sizeof(int));
            _ = ShowWindow(_hwnd, SwShow);
            return true;
        }

        public void InitializeWebView2()
        {
            _log?.Invoke($"InitializeWebView2: userDataFolder={_userDataFolder}");
            _envHandler = new EnvironmentCompletedHandler(OnEnvironmentCreated);
            _envHandlerPtr = WebView2Native.CreateComInterfacePointer(_envHandler, WebView2Native.IidEnvironmentCompletedHandler);

            try
            {
                int hr = WebView2Native.CreateCoreWebView2EnvironmentWithOptions(
                    browserExecutableFolder: null,
                    userDataFolder: _userDataFolder,
                    environmentOptions: nint.Zero,
                    environmentCreatedHandler: _envHandlerPtr);

                _log?.Invoke($"CreateCoreWebView2EnvironmentWithOptions returned HRESULT=0x{hr:X8}");
                if (hr < 0)
                {
                    ShowFallbackError($"WebView2 Runtime could not initialize (0x{hr:X8}). Ensure Microsoft Edge WebView2 Runtime is installed.");
                }
            }
            catch (DllNotFoundException)
            {
                _log?.Invoke("WebView2Loader.dll not found next to hedges-host.exe.");
                ShowFallbackError("WebView2Loader.dll was not found beside hedges-host.exe. Ensure all files from the Hedges package are extracted together.");
            }
            catch (Exception ex)
            {
                _log?.Invoke($"WebView2 init exception: {ex}");
                ShowFallbackError($"Failed to initialize Hedges Control Center: {ex.Message}");
            }
        }

        private unsafe void OnEnvironmentCreated(int hr, nint createdEnv)
        {
            _log?.Invoke($"OnEnvironmentCreated: hr=0x{hr:X8}, env=0x{createdEnv:X}");
            if (hr < 0 || createdEnv == nint.Zero)
            {
                ShowFallbackError($"WebView2 Environment creation failed (0x{hr:X8}).");
                return;
            }

            // AddRef environment because COM callback parameter is borrowed.
            var vtbl = *(nint**)createdEnv;
            ((delegate* unmanaged[Stdcall]<nint, uint>)vtbl[1])(createdEnv);
            _envPtr = createdEnv;

            _ctrlHandler = new ControllerCompletedHandler(OnControllerCreated);
            _ctrlHandlerPtr = WebView2Native.CreateComInterfacePointer(_ctrlHandler, WebView2Native.IidControllerCompletedHandler);
            int ctrlHr = WebView2Native.Environment_CreateController(_envPtr, _hwnd, _ctrlHandlerPtr);
            _log?.Invoke($"Environment_CreateController returned hr=0x{ctrlHr:X8}");
        }

        private unsafe void OnControllerCreated(int hr, nint createdController)
        {
            _log?.Invoke($"OnControllerCreated: hr=0x{hr:X8}, controller=0x{createdController:X}");
            if (hr < 0 || createdController == nint.Zero)
            {
                ShowFallbackError($"WebView2 Controller creation failed (0x{hr:X8}).");
                return;
            }

            var vtbl = *(nint**)createdController;
            ((delegate* unmanaged[Stdcall]<nint, uint>)vtbl[1])(createdController);
            _controllerPtr = createdController;

            int getWvHr = WebView2Native.Controller_GetCoreWebView2(_controllerPtr, out _webViewPtr);
            _log?.Invoke($"Controller_GetCoreWebView2: hr=0x{getWvHr:X8}, wv=0x{_webViewPtr:X}");
            if (getWvHr < 0 || _webViewPtr == nint.Zero)
                return;

            if (WebView2Native.WebView_GetSettings(_webViewPtr, out nint settingsPtr) >= 0 && settingsPtr != nint.Zero)
            {
                bool allowDevTools =
#if DEBUG
                    true;
#else
                    false;
#endif
                WebView2Native.Settings_ConfigureHardened(settingsPtr, allowDevTools);
                WebView2Native.ReleaseCom(ref settingsPtr);
            }

            _navHandler = new NavigationStartingHandler();
            _navHandlerPtr = WebView2Native.CreateComInterfacePointer(_navHandler, WebView2Native.IidNavigationStartingHandler);
            _ = WebView2Native.WebView_AddNavigationStarting(_webViewPtr, _navHandlerPtr, out _);

            _msgHandler = new WebMessageReceivedHandler(OnWebMessageReceived);
            _msgHandlerPtr = WebView2Native.CreateComInterfacePointer(_msgHandler, WebView2Native.IidWebMessageReceivedHandler);
            _ = WebView2Native.WebView_AddWebMessageReceived(_webViewPtr, _msgHandlerPtr, out _);

            UpdateWebViewBounds();
            _ = WebView2Native.Controller_PutIsVisible(_controllerPtr, true);

            string html = LoadEmbeddedControlCenterHtml();
            var v = typeof(SettingsWindow).Assembly.GetName().Version;
            string appVersion = v is not null ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";
            html = html.Replace("__HEDGES_VERSION__", appVersion, StringComparison.Ordinal);
            if (_startInOnboarding)
                html = html.Replace("window.__HEDGES_INITIAL_TAB__ = 'overview';", "window.__HEDGES_INITIAL_TAB__ = 'onboarding';", StringComparison.Ordinal);

            int navHr = WebView2Native.WebView_NavigateToString(_webViewPtr, html);
            _log?.Invoke($"WebView_NavigateToString: hr=0x{navHr:X8}, htmlLen={html.Length}");
        }

        private void OnWebMessageReceived(string requestJson)
        {
            _ = Task.Run(async () =>
            {
                var resp = await _ipc.SendRawJsonRequestAsync(requestJson).ConfigureAwait(false);
                var respJson = JsonSerializer.Serialize(resp, IpcJsonContext.Default.JsonRpcResponse);
                _outboundJsonQueue.Enqueue(respJson);
                if (_hwnd != nint.Zero)
                    _ = PostMessageW(_hwnd, WmPostBridgeJson, nint.Zero, nint.Zero);
            });
        }

        public void DrainOutboundMessages()
        {
            if (_webViewPtr == nint.Zero) return;
            while (_outboundJsonQueue.TryDequeue(out var json))
            {
                WebView2Native.WebView_PostWebMessageAsJson(_webViewPtr, json);
            }
        }

        public void UpdateWebViewBounds()
        {
            if (_controllerPtr == nint.Zero || _hwnd == nint.Zero) return;
            if (GetClientRect(_hwnd, out NativeRect rect) != 0)
            {
                WebView2Native.Controller_PutBounds(_controllerPtr, rect);
            }
        }

        public void NotifyParentMoved()
        {
            if (_controllerPtr != nint.Zero)
                WebView2Native.Controller_NotifyParentWindowPositionChanged(_controllerPtr);
        }

        private void ShowFallbackError(string message)
        {
            _ = MessageBoxW(_hwnd, message, "Hedges Control Center", 0x00000030); // MB_ICONWARNING
            PostQuitMessage(0);
        }

        private static string LoadEmbeddedControlCenterHtml()
        {
            var asm = typeof(SettingsWindow).Assembly;
            using var stream = asm.GetManifestResourceStream("Hedges.Settings.Host.webui.index.html");
            if (stream is null)
                return "<html><body><h2>Hedges Control Center resource missing.</h2></body></html>";
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        public void Dispose()
        {
            if (_controllerPtr != nint.Zero)
            {
                WebView2Native.Controller_Close(_controllerPtr);
                WebView2Native.ReleaseCom(ref _controllerPtr);
            }
            WebView2Native.ReleaseCom(ref _webViewPtr);
            WebView2Native.ReleaseCom(ref _envPtr);
            WebView2Native.ReleaseCom(ref _envHandlerPtr);
            WebView2Native.ReleaseCom(ref _ctrlHandlerPtr);
            WebView2Native.ReleaseCom(ref _msgHandlerPtr);
            WebView2Native.ReleaseCom(ref _navHandlerPtr);
            _ipc.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint StaticWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        var st = s_state;
        if (st is not null)
        {
            switch (msg)
            {
                case WmSize:
                    st.UpdateWebViewBounds();
                    return nint.Zero;
                case WmMove:
                    st.NotifyParentMoved();
                    return nint.Zero;
                case WmPostBridgeJson:
                    st.DrainOutboundMessages();
                    return nint.Zero;
                case WmDestroy:
                    PostQuitMessage(0);
                    return nint.Zero;
            }
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? moduleName);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowW(string? className, string? windowName);

    [LibraryImport("user32.dll")]
    private static unsafe partial ushort RegisterClassExW(WNDCLASSEXW* wc);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    private static partial int ShowWindow(nint hwnd, int cmdShow);

    [LibraryImport("user32.dll")]
    private static partial int SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetClientRect(nint hwnd, out NativeRect rect);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    private static partial nint LoadCursorW(nint hInstance, nint cursorName);

    [LibraryImport("user32.dll")]
    private static partial nint LoadImageW(nint hInstance, nint name, uint type, int cx, int cy, uint fuLoad);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetMessageW(MSG* msg, nint hwnd, uint min, uint max);

    [LibraryImport("user32.dll")]
    private static unsafe partial int TranslateMessage(MSG* msg);

    [LibraryImport("user32.dll")]
    private static unsafe partial nint DispatchMessageW(MSG* msg);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial int PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int exitCode);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint hwnd, string text, string caption, uint type);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmSetWindowAttribute(nint hwnd, int attr, int* attrValue, int attrSize);
}
