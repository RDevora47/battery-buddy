namespace BatteryBuddy.Pet.Ui;

/// <summary>Held keys of a hotkey; the values are RegisterHotKey's MOD_ flags.</summary>
[Flags]
public enum HotkeyModifiers { None = 0, Alt = 1, Ctrl = 2, Shift = 4, Win = 8 }

/// <summary>A global shortcut that switches the mouse to <paramref name="Channel"/>. Key is a Windows virtual-key code.</summary>
public sealed record Hotkey(int Channel, HotkeyModifiers Modifiers, int Key)
{
    const HotkeyModifiers Chording = HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win;

    /// <summary>What the user sees, e.g. "Ctrl+Alt+F13".</summary>
    public string Text
    {
        get
        {
            var parts = new List<string>();
            if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
            if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
            parts.Add(KeyName(Key));
            return string.Join("+", parts);
        }
    }

    /// <summary>
    /// Not a bare modifier, and a key that types something (a letter, a digit, a space, punctuation) needs Ctrl, Alt or
    /// Win: alone, or with just Shift, it would swallow that character everywhere.
    /// </summary>
    public bool IsAllowed => !IsModifierKey(Key) && ((Modifiers & Chording) != 0 || !NeedsModifier(Key));

    /// <summary>The same keys, whatever channel each is for.</summary>
    public bool SameKeys(Hotkey other) => Modifiers == other.Modifiers && Key == other.Key;

    /// <summary>Shift, Ctrl, Alt and the Windows keys, either side.</summary>
    public static bool IsModifierKey(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    /// <summary>Keys that type a character.</summary>
    public static bool NeedsModifier(int vk) =>
        vk is 0x20                      // space
            or (>= 0x30 and <= 0x39)    // 0-9
            or (>= 0x41 and <= 0x5A)    // A-Z
            or (>= 0x60 and <= 0x6F)    // numpad digits and operators
            or (>= 0xBA and <= 0xC0)    // ;=,-./`
            or (>= 0xDB and <= 0xDF)    // [\]'
            or 0xE2;                    // the extra \ key on ISO keyboards

    static string KeyName(int vk) => vk switch
    {
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => $"NumPad{vk - 0x60}",
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x13 => "Pause",
        0x14 => "CapsLock",
        0x20 => "Space",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2C => "PrintScreen",
        0x2D => "Insert",
        0x2E => "Delete",
        0x5D => "Menu",
        0x6A => "NumPad*",
        0x6B => "NumPad+",
        0x6D => "NumPad-",
        0x6E => "NumPad.",
        0x6F => "NumPad/",
        0x90 => "NumLock",
        0x91 => "ScrollLock",
        0xBA => ";",
        0xBB => "=",
        0xBC => ",",
        0xBD => "-",
        0xBE => ".",
        0xBF => "/",
        0xC0 => "`",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        _ => $"Key 0x{vk:X2}",
    };
}
