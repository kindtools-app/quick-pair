using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using DeviceTray.Core.Localization;

namespace DeviceTray.Core.Hotkeys;

/// <summary>Modifier flags. Values match the Win32 MOD_* constants used by RegisterHotKey.</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

/// <summary>A global hotkey: modifiers plus a Win32 virtual-key code.</summary>
public readonly record struct Hotkey(HotkeyModifiers Modifiers, int VirtualKey)
{
    private static readonly Dictionary<string, int> NameToKey = BuildNameTable(out ReverseTable);
    private static readonly Dictionary<int, string> ReverseTable;

    /// <summary>Formats as "Ctrl+Alt+Shift+Win+Key".</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        if (Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            sb.Append("Ctrl+");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            sb.Append("Alt+");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            sb.Append("Shift+");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Win))
        {
            sb.Append("Win+");
        }

        sb.Append(KeyName(VirtualKey));
        return sb.ToString();
    }

    public static string KeyName(int virtualKey) =>
        ReverseTable.TryGetValue(virtualKey, out var name)
            ? name
            : "0x" + virtualKey.ToString("X2", CultureInfo.InvariantCulture);

    public static bool IsKnownKey(int virtualKey) => ReverseTable.ContainsKey(virtualKey);

    public static bool IsModifierKey(int virtualKey) =>
        virtualKey is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    public static Hotkey Parse(string text) =>
        TryParse(text, out var hotkey, out var error) ? hotkey : throw new FormatException(error);

    /// <summary>
    /// Parses "Ctrl+Shift+B", "win + alt + f12", "Ctrl+Plus" etc. Validates that the result is usable as a
    /// global hotkey (has a non-modifier key and does not steal ordinary typing).
    /// </summary>
    public static bool TryParse(string? text, out Hotkey hotkey, [NotNullWhen(false)] out string? error)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = Strings.Get("Hotkey_Empty");
            return false;
        }

        // "Ctrl++" means Ctrl + Plus: protect a trailing '+' key.
        string normalized = text.Trim();
        var parts = new List<string>();
        if (normalized.EndsWith("++", StringComparison.Ordinal))
        {
            parts.AddRange(normalized[..^2].Split('+', StringSplitOptions.TrimEntries));
            parts.Add("Plus");
        }
        else if (normalized == "+")
        {
            parts.Add("Plus");
        }
        else
        {
            parts.AddRange(normalized.Split('+', StringSplitOptions.TrimEntries));
        }

        var modifiers = HotkeyModifiers.None;
        int? key = null;
        foreach (var raw in parts)
        {
            if (raw.Length == 0)
            {
                error = Strings.Format("Hotkey_Invalid", text);
                return false;
            }

            var mod = ParseModifier(raw);
            if (mod != HotkeyModifiers.None)
            {
                if (modifiers.HasFlag(mod))
                {
                    error = Strings.Format("Hotkey_RepeatedModifier", raw);
                    return false;
                }

                modifiers |= mod;
                continue;
            }

            if (key is not null)
            {
                error = Strings.Get("Hotkey_OneKey");
                return false;
            }

            if (!NameToKey.TryGetValue(raw, out var vk))
            {
                error = Strings.Format("Hotkey_UnknownKey", raw);
                return false;
            }

            key = vk;
        }

        if (key is null)
        {
            error = Strings.Get("Hotkey_NeedKey");
            return false;
        }

        hotkey = new Hotkey(modifiers, key.Value);
        return hotkey.Validate(out error);
    }

    /// <summary>Checks the hotkey is safe to register globally.</summary>
    public bool Validate([NotNullWhen(false)] out string? error)
    {
        if (VirtualKey <= 0 || IsModifierKey(VirtualKey))
        {
            error = Strings.Get("Hotkey_NeedKey");
            return false;
        }

        bool isF13To24 = VirtualKey is >= 0x7C and <= 0x87;
        bool isMediaOrBrowser = VirtualKey is >= 0xA6 and <= 0xB7;
        if (Modifiers == HotkeyModifiers.None && !isF13To24 && !isMediaOrBrowser)
        {
            error = Strings.Get("Hotkey_NeedModifier");
            return false;
        }

        if (Modifiers == HotkeyModifiers.Shift && !isF13To24 && !(VirtualKey is >= 0x70 and <= 0x7B))
        {
            error = Strings.Get("Hotkey_ShiftAlone");
            return false;
        }

        // Ctrl+Alt is AltGr on many keyboard layouts (Polish, German, ...): Ctrl+Alt+letter would break typing ą, ó, ł, @ ...
        bool ctrlAltOnly = (Modifiers & (HotkeyModifiers.Control | HotkeyModifiers.Alt)) == (HotkeyModifiers.Control | HotkeyModifiers.Alt)
            && !Modifiers.HasFlag(HotkeyModifiers.Win);
        bool isCharacterKey = VirtualKey is (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0xBA and <= 0xC0) or (>= 0xDB and <= 0xDF) or 0xE2;
        if (ctrlAltOnly && isCharacterKey)
        {
            error = Strings.Get("Hotkey_CtrlAlt");
            return false;
        }

        if (IsNeededEverywhere)
        {
            error = Strings.Format("Hotkey_InUse", ToString());
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>Windows would let us take these, and copying or closing windows would stop working in every program.</summary>
    private bool IsNeededEverywhere => Modifiers switch
    {
        HotkeyModifiers.Control => VirtualKey is 'A' or 'C' or 'F' or 'N' or 'O' or 'P' or 'S' or 'T' or 'V' or 'W' or 'X' or 'Y' or 'Z'
            or 0x09 or 0x1B, // Tab, Esc
        HotkeyModifiers.Alt => VirtualKey is 0x73 or 0x09 or 0x1B or 0x20, // F4, Tab, Esc, Space
        _ => false,
    };

    private static HotkeyModifiers ParseModifier(string token) => token.ToUpperInvariant() switch
    {
        "CTRL" or "CONTROL" or "CTL" => HotkeyModifiers.Control,
        "ALT" => HotkeyModifiers.Alt,
        "SHIFT" => HotkeyModifiers.Shift,
        "WIN" or "WINDOWS" or "META" or "SUPER" => HotkeyModifiers.Win,
        _ => HotkeyModifiers.None,
    };

    private static Dictionary<string, int> BuildNameTable(out Dictionary<int, string> reverse)
    {
        var table = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rev = new Dictionary<int, string>();

        void Add(int vk, string canonical, params string[] aliases)
        {
            table[canonical] = vk;
            rev[vk] = canonical;
            foreach (var alias in aliases)
            {
                table[alias] = vk;
            }
        }

        for (char c = 'A'; c <= 'Z'; c++)
        {
            Add(c, c.ToString());
        }

        for (int d = 0; d <= 9; d++)
        {
            Add(0x30 + d, d.ToString(CultureInfo.InvariantCulture), "D" + d.ToString(CultureInfo.InvariantCulture));
            Add(0x60 + d, "Num" + d.ToString(CultureInfo.InvariantCulture), "NumPad" + d.ToString(CultureInfo.InvariantCulture));
        }

        for (int f = 1; f <= 24; f++)
        {
            Add(0x70 + f - 1, "F" + f.ToString(CultureInfo.InvariantCulture));
        }

        Add(0x08, "Backspace", "Back");
        Add(0x09, "Tab");
        Add(0x0D, "Enter", "Return");
        Add(0x13, "Pause");
        Add(0x1B, "Esc", "Escape");
        Add(0x20, "Space", "Spacebar");
        Add(0x21, "PageUp", "PgUp", "Prior");
        Add(0x22, "PageDown", "PgDn", "Next");
        Add(0x23, "End");
        Add(0x24, "Home");
        Add(0x25, "Left");
        Add(0x26, "Up");
        Add(0x27, "Right");
        Add(0x28, "Down");
        Add(0x2C, "PrintScreen", "PrtSc", "Snapshot");
        Add(0x2D, "Insert", "Ins");
        Add(0x2E, "Delete", "Del");
        Add(0x6A, "NumMultiply", "Multiply");
        Add(0x6B, "NumPlus", "Add");
        Add(0x6D, "NumMinus", "Subtract");
        Add(0x6E, "NumDecimal", "Decimal");
        Add(0x6F, "NumDivide", "Divide");
        Add(0x91, "ScrollLock", "Scroll");
        Add(0xA6, "BrowserBack");
        Add(0xA7, "BrowserForward");
        Add(0xAD, "VolumeMute");
        Add(0xAE, "VolumeDown");
        Add(0xAF, "VolumeUp");
        Add(0xB0, "MediaNext");
        Add(0xB1, "MediaPrevious", "MediaPrev");
        Add(0xB2, "MediaStop");
        Add(0xB3, "MediaPlayPause", "PlayPause");
        Add(0xBA, "Semicolon", "OemSemicolon");
        Add(0xBB, "Plus", "OemPlus", "Equals");
        Add(0xBC, "Comma", "OemComma");
        Add(0xBD, "Minus", "OemMinus");
        Add(0xBE, "Period", "OemPeriod");
        Add(0xBF, "Slash", "OemQuestion");
        Add(0xC0, "Backtick", "Tilde", "OemTilde", "Grave");
        Add(0xDB, "OpenBracket", "OemOpenBrackets");
        Add(0xDC, "Backslash", "OemPipe");
        Add(0xDD, "CloseBracket", "OemCloseBrackets");
        Add(0xDE, "Quote", "OemQuotes");
        reverse = rev;
        return table;
    }
}
