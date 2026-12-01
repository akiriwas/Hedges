namespace Hedges.Core.Input;

[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
    NoRepeat = 0x4000
}

public readonly record struct HotkeyChord(HotkeyModifiers Modifiers, uint VirtualKey)
{
    /// <summary>
    /// Parses human-readable chord strings such as "Ctrl+Alt+H", "Ctrl+Alt+Space", "Ctrl+Alt+Left", "Ctrl+Shift+F2".
    /// </summary>
    public static bool TryParse(string? text, out HotkeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return false;

        var mods = HotkeyModifiers.None;
        uint vk = 0;

        foreach (var raw in parts)
        {
            var token = raw.ToUpperInvariant();
            switch (token)
            {
                case "CTRL" or "CONTROL":
                    mods |= HotkeyModifiers.Control;
                    break;
                case "ALT" or "MENU":
                    mods |= HotkeyModifiers.Alt;
                    break;
                case "SHIFT":
                    mods |= HotkeyModifiers.Shift;
                    break;
                case "WIN" or "WINDOWS" or "SUPER":
                    mods |= HotkeyModifiers.Win;
                    break;
                default:
                    if (vk != 0 || !TryParseVirtualKey(token, out vk))
                        return false;
                    break;
            }
        }

        if (vk == 0)
            return false;

        chord = new HotkeyChord(mods, vk);
        return true;
    }

    private static bool TryParseVirtualKey(string token, out uint vk)
    {
        vk = 0;
        if (token.Length == 1)
        {
            char c = token[0];
            if (c is >= 'A' and <= 'Z' || c is >= '0' and <= '9')
            {
                vk = c;
                return true;
            }
        }

        if (token.StartsWith('F') && token.Length is 2 or 3 &&
            int.TryParse(token.AsSpan(1), out int fNum) && fNum is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + (fNum - 1)); // VK_F1..VK_F24
            return true;
        }

        vk = token switch
        {
            "SPACE" => 0x20,
            "ESC" or "ESCAPE" => 0x1B,
            "ENTER" or "RETURN" => 0x0D,
            "TAB" => 0x09,
            "BACKSPACE" or "BACK" => 0x08,
            "DELETE" or "DEL" => 0x2E,
            "INSERT" or "INS" => 0x2D,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PGUP" => 0x21,
            "PAGEDOWN" or "PGDN" => 0x22,
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            "OEM_3" or "TILDE" or "`" => 0xC0,
            _ => 0
        };

        return vk != 0;
    }
}
