namespace VisorTray.Core.Input;

[Flags]
public enum HotkeyModifiers : uint
{
    None = 0x0000,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
    NoRepeat = 0x4000
}

public readonly record struct HotkeyChord(HotkeyModifiers Modifiers, uint VirtualKeyCode, string CanonicalText);

public static class HotkeyParser
{
    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20,
        ["Spacebar"] = 0x20,
        ["Tab"] = 0x09,
        ["Enter"] = 0x0D,
        ["Return"] = 0x0D,
        ["Esc"] = 0x1B,
        ["Escape"] = 0x1B,
        ["Back"] = 0x08,
        ["Backspace"] = 0x08,
        ["Delete"] = 0x2E,
        ["Del"] = 0x2E,
        ["Insert"] = 0x2D,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["OemTilde"] = 0xC0,
        ["`"] = 0xC0
    };

    public static bool TryParse(string? shortcut, out HotkeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(shortcut))
        {
            return false;
        }

        string[] parts = shortcut.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        HotkeyModifiers modifiers = HotkeyModifiers.None;
        uint? vk = null;
        string? keyDisplay = null;

        foreach (string token in parts)
        {
            if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Control", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Control;
                continue;
            }

            if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Alt;
                continue;
            }

            if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Shift;
                continue;
            }

            if (token.Equals("Win", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Windows", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Win;
                continue;
            }

            if (vk.HasValue)
            {
                // More than one non-modifier key
                return false;
            }

            if (TryParseKeyToken(token, out uint parsedVk, out string normalizedKey))
            {
                vk = parsedVk;
                keyDisplay = normalizedKey;
            }
            else
            {
                return false;
            }
        }

        if (!vk.HasValue || modifiers == HotkeyModifiers.None || string.IsNullOrEmpty(keyDisplay))
        {
            return false;
        }

        var canonicalParts = new List<string>(5);
        if (modifiers.HasFlag(HotkeyModifiers.Control)) canonicalParts.Add("Ctrl");
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) canonicalParts.Add("Alt");
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) canonicalParts.Add("Shift");
        if (modifiers.HasFlag(HotkeyModifiers.Win)) canonicalParts.Add("Win");
        canonicalParts.Add(keyDisplay);

        chord = new HotkeyChord(modifiers | HotkeyModifiers.NoRepeat, vk.Value, string.Join("+", canonicalParts));
        return true;
    }

    private static bool TryParseKeyToken(string token, out uint vk, out string display)
    {
        if (NamedKeys.TryGetValue(token, out vk))
        {
            display = token.Equals("Spacebar", StringComparison.OrdinalIgnoreCase) ? "Space" :
                      token.Equals("Return", StringComparison.OrdinalIgnoreCase) ? "Enter" :
                      token.Equals("Escape", StringComparison.OrdinalIgnoreCase) ? "Esc" :
                      char.ToUpperInvariant(token[0]) + token[1..];
            return true;
        }

        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = c;
                display = c.ToString();
                return true;
            }
        }

        if (token.Length is >= 2 and <= 3 &&
            (token[0] == 'F' || token[0] == 'f') &&
            int.TryParse(token[1..], out int fn) &&
            fn is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + fn - 1);
            display = $"F{fn}";
            return true;
        }

        vk = 0;
        display = string.Empty;
        return false;
    }
}
