using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Hedges.Platform.Win32.Input;

/// <summary>
/// On-demand native Win32 EDIT overlay (Arch 03 §5.2, FR-007, FR-031, FR-037, NFR-029):
/// Provides full CJK IME, RTL/Bidi, clipboard, and native UIA ITextProvider support while active,
/// and destroys its HWND/GDI resources immediately on dismiss so idle RAM stays 0 bytes.
/// </summary>
public sealed unsafe class NativeTextInputOverlay : IDisposable
{
    private const string HostClassName = "HedgesNativeTextInputHostClass";
    private const uint VkReturn = 0x0D;
    private const uint VkEscape = 0x1B;
    private const uint VkUp = 0x26;
    private const uint VkDown = 0x28;
    private const uint EditControlId = 4001;

    private static bool s_classRegistered;
    private static NativeTextInputOverlay? s_active;
    private static nint s_origEditWndProc;

    private HWND _hostHwnd;
    private HWND _editHwnd;
    private HFONT _font;
    private HBRUSH _bgBrush;
    private bool _lightTheme;
    private bool _closing;

    private Action<string>? _onTextChanged;
    private Action<string>? _onSubmitted;
    private Action<string>? _onFocusLost;
    private Action? _onCancelled;
    private Action<int>? _onNavigateDelta;

    public bool IsOpen => _hostHwnd != HWND.Null;

    public void Show(
        nint ownerHwnd,
        int screenX,
        int screenY,
        int widthPx,
        int heightPx,
        string initialText,
        bool lightTheme,
        Action<string>? onTextChanged,
        Action<string>? onSubmitted,
        Action? onCancelled,
        Action<string>? onFocusLost = null,
        Action<int>? onNavigateDelta = null)
    {
        Close();
        RegisterHostClassOnce();

        _lightTheme = lightTheme;
        _onTextChanged = onTextChanged;
        _onSubmitted = onSubmitted;
        _onCancelled = onCancelled;
        _onFocusLost = onFocusLost;
        _onNavigateDelta = onNavigateDelta;
        _closing = false;

        HMODULE hInstance = PInvoke.GetModuleHandle((PCWSTR)null);
        s_active = this;

        int bgColorRef = lightTheme ? 0x00F6F3F0 : 0x002A2018; // BGR
        _bgBrush = PInvoke.CreateSolidBrush(new COLORREF((uint)bgColorRef));

        fixed (char* fontFace = "Segoe UI")
        {
            _font = PInvoke.CreateFont(
                -Math.Max(14, (int)(heightPx * 0.48)),
                0, 0, 0,
                400, // FW_NORMAL
                0, 0, 0,
                1,   // DEFAULT_CHARSET
                0,   // OUT_DEFAULT_PRECIS
                0,   // CLIP_DEFAULT_PRECIS
                5,   // CLEARTYPE_QUALITY
                0,
                fontFace);
        }

        fixed (char* cls = HostClassName)
        fixed (char* title = "Hedges Input")
        {
            _hostHwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW,
                cls,
                title,
                WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_BORDER | WINDOW_STYLE.WS_VISIBLE,
                screenX,
                screenY,
                Math.Max(140, widthPx),
                Math.Max(28, heightPx),
                new HWND((void*)ownerHwnd),
                HMENU.Null,
                hInstance,
                null);
        }

        if (_hostHwnd == HWND.Null)
        {
            Close();
            return;
        }

        int padX = 10;
        int padY = Math.Max(4, (heightPx - 22) / 2);
        fixed (char* editCls = "EDIT")
        fixed (char* init = initialText ?? string.Empty)
        {
            _editHwnd = PInvoke.CreateWindowEx(
                0,
                editCls,
                init,
                WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE | (WINDOW_STYLE)PInvoke.ES_AUTOHSCROLL,
                padX,
                padY,
                Math.Max(80, widthPx - padX * 2),
                Math.Max(20, heightPx - padY * 2),
                _hostHwnd,
                new HMENU((void*)EditControlId),
                hInstance,
                null);
        }

        if (_editHwnd == HWND.Null)
        {
            Close();
            return;
        }

        if (_font != HFONT.Null)
            PInvoke.SendMessage(_editHwnd, PInvoke.WM_SETFONT, new WPARAM((nuint)(nint)_font.Value), new LPARAM(1));

        s_origEditWndProc = PInvoke.SetWindowLongPtr(
            _editHwnd,
            WINDOW_LONG_PTR_INDEX.GWL_WNDPROC,
            (nint)(delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)&EditSubclassProc);

        PInvoke.SetForegroundWindow(_hostHwnd);
        PInvoke.SetFocus(_editHwnd);
        PInvoke.SendMessage(_editHwnd, PInvoke.EM_SETSEL, new WPARAM(0), new LPARAM(-1));
    }

    public string GetCurrentText()
    {
        if (_editHwnd == HWND.Null) return string.Empty;
        int len = PInvoke.GetWindowTextLength(_editHwnd);
        if (len <= 0) return string.Empty;

        var buf = new char[len + 1];
        fixed (char* pBuf = buf)
        {
            int copied = PInvoke.GetWindowText(_editHwnd, pBuf, buf.Length);
            return new string(buf, 0, Math.Max(0, copied));
        }
    }

    public void Close()
    {
        if (_closing) return;
        _closing = true;

        if (_editHwnd != HWND.Null && s_origEditWndProc != nint.Zero)
        {
            PInvoke.SetWindowLongPtr(_editHwnd, WINDOW_LONG_PTR_INDEX.GWL_WNDPROC, s_origEditWndProc);
            s_origEditWndProc = nint.Zero;
        }

        if (_hostHwnd != HWND.Null)
        {
            if (PInvoke.IsWindow(_hostHwnd))
                PInvoke.DestroyWindow(_hostHwnd);
            _hostHwnd = HWND.Null;
            _editHwnd = HWND.Null;
        }

        if (_font != HFONT.Null)
        {
            PInvoke.DeleteObject(new HGDIOBJ(_font.Value));
            _font = HFONT.Null;
        }

        if (_bgBrush != HBRUSH.Null)
        {
            PInvoke.DeleteObject(new HGDIOBJ(_bgBrush.Value));
            _bgBrush = HBRUSH.Null;
        }

        if (ReferenceEquals(s_active, this))
            s_active = null;

        _onTextChanged = null;
        _onSubmitted = null;
        _onFocusLost = null;
        _onCancelled = null;
        _onNavigateDelta = null;
        _closing = false;
    }

    private static void RegisterHostClassOnce()
    {
        if (s_classRegistered) return;

        HMODULE hInstance = PInvoke.GetModuleHandle((PCWSTR)null);
        fixed (char* cls = HostClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &HostWndProc,
                hInstance = new HINSTANCE(hInstance.Value),
                hCursor = PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_ARROW),
                lpszClassName = cls
            };
            PInvoke.RegisterClassEx(wc);
        }
        s_classRegistered = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT HostWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        var inst = s_active;
        if (inst is not null)
        {
            if (msg == PInvoke.WM_CTLCOLOREDIT)
            {
                var hdc = new HDC((void*)(nint)wParam.Value);
                uint textRef = inst._lightTheme ? 0x001E1814u : 0x00F8F4F0u;
                uint bgRef = inst._lightTheme ? 0x00F6F3F0u : 0x002A2018u;
                PInvoke.SetTextColor(hdc, new COLORREF(textRef));
                PInvoke.SetBkColor(hdc, new COLORREF(bgRef));
                return new LRESULT((nint)inst._bgBrush.Value);
            }

            if (msg == PInvoke.WM_COMMAND)
            {
                uint notifyCode = (unchecked((uint)(nuint)wParam.Value) >> 16) & 0xFFFF;
                if (notifyCode == PInvoke.EN_CHANGE && !inst._closing)
                {
                    inst._onTextChanged?.Invoke(inst.GetCurrentText());
                    return new LRESULT(0);
                }
            }
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT EditSubclassProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        var inst = s_active;
        if (inst is not null && !inst._closing)
        {
            if (msg == PInvoke.WM_KEYDOWN)
            {
                uint vk = unchecked((uint)(nuint)wParam.Value);
                if (vk == VkReturn)
                {
                    var text = inst.GetCurrentText();
                    var cb = inst._onSubmitted;
                    inst.Close();
                    cb?.Invoke(text);
                    return new LRESULT(0);
                }
                if (vk == VkEscape)
                {
                    var cb = inst._onCancelled;
                    inst.Close();
                    cb?.Invoke();
                    return new LRESULT(0);
                }
                if (vk == VkUp)
                {
                    inst._onNavigateDelta?.Invoke(-1);
                    return new LRESULT(0);
                }
                if (vk == VkDown)
                {
                    inst._onNavigateDelta?.Invoke(1);
                    return new LRESULT(0);
                }
            }
            else if (msg == PInvoke.WM_KILLFOCUS)
            {
                var text = inst.GetCurrentText();
                var onLost = inst._onFocusLost;
                var onCancel = inst._onCancelled;
                inst.Close();
                if (onLost is not null) onLost(text);
                else onCancel?.Invoke();
                return new LRESULT(0);
            }
        }

        if (s_origEditWndProc != nint.Zero)
        {
            var prevProc = (delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)s_origEditWndProc;
            return PInvoke.CallWindowProc(prevProc, hwnd, msg, wParam, lParam);
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose() => Close();
}
