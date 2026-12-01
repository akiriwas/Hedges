using Hedges.Core.Domain;
using Hedges.Core.Input;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Hedges.Platform.Win32.Input;

public enum GlobalHotkeyAction
{
    QuickHide = 1,
    Peek = 2,
    PrivacyToggle = 3,
    GlobalQuickSearch = 4,
    PagePrevious = 5,
    PageNext = 6
}

/// <summary>
/// Manages Win32 RegisterHotKey / UnregisterHotKey bindings for FR-044 (Peek), FR-047 (Privacy),
/// Quick-Hide, and FR-085 (Desktop Page switching).
/// </summary>
public sealed unsafe class GlobalHotkeyService : IDisposable
{
    private readonly List<int> _registeredIds = [];
    private readonly Action<string>? _log;
    private nint _hwnd;
    private bool _disposed;

    public GlobalHotkeyService(Action<string>? log = null)
    {
        _log = log;
    }

    public void RegisterAll(nint hwnd, HotkeyBindings bindings)
    {
        UnregisterAll();
        _hwnd = hwnd;
        if (hwnd == nint.Zero) return;

        TryRegister(GlobalHotkeyAction.QuickHide, bindings.QuickHide);
        TryRegister(GlobalHotkeyAction.Peek, bindings.Peek);
        TryRegister(GlobalHotkeyAction.PrivacyToggle, bindings.PrivacyToggle);
        TryRegister(GlobalHotkeyAction.GlobalQuickSearch, bindings.GlobalQuickSearch);
        TryRegister(GlobalHotkeyAction.PagePrevious, bindings.GlobalPagePrevious);
        TryRegister(GlobalHotkeyAction.PageNext, bindings.GlobalPageNext);
    }

    private void TryRegister(GlobalHotkeyAction action, string? chordText)
    {
        if (!HotkeyChord.TryParse(chordText, out var chord))
            return;

        int id = (int)action;
        var mods = (HOT_KEY_MODIFIERS)((uint)chord.Modifiers | (uint)HotkeyModifiers.NoRepeat);
        if (PInvoke.RegisterHotKey(new HWND((void*)_hwnd), id, mods, chord.VirtualKey))
        {
            _registeredIds.Add(id);
            _log?.Invoke($"Registered hotkey {action} = {chordText}");
        }
        else
        {
            _log?.Invoke($"Hotkey registration skipped/conflicted for {action} ({chordText}).");
        }
    }

    public void UnregisterAll()
    {
        if (_hwnd == nint.Zero || _registeredIds.Count == 0) return;
        var win = new HWND((void*)_hwnd);
        foreach (var id in _registeredIds)
        {
            PInvoke.UnregisterHotKey(win, id);
        }
        _registeredIds.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
    }
}
