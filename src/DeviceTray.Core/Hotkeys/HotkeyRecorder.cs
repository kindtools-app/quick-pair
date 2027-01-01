namespace DeviceTray.Core.Hotkeys;

/// <summary>
/// Notices combinations another program (or Windows) already owns while the user records a hotkey. Windows hands such a
/// key press to its owner, so the box never gets the key going down, only the key coming up again.
/// </summary>
public sealed class HotkeyRecorder
{
    private readonly HashSet<int> _down = [];
    private HotkeyModifiers _held;

    /// <summary>Call when recording starts: keys already held then are not meant for the box.</summary>
    public void Reset()
    {
        _down.Clear();
        _held = HotkeyModifiers.None;
    }

    /// <summary>A key went down; <paramref name="modifiers"/> are the ones held right now.</summary>
    public void KeyDown(int virtualKey, HotkeyModifiers modifiers)
    {
        _held = modifiers;
        if (!Hotkey.IsModifierKey(virtualKey))
        {
            _down.Add(virtualKey);
        }
    }

    /// <summary>A key came up. Returns the combination when its press went to another program, otherwise null.</summary>
    public Hotkey? KeyUp(int virtualKey, HotkeyModifiers modifiers)
    {
        if (virtualKey == 0 || Hotkey.IsModifierKey(virtualKey) || _down.Remove(virtualKey))
        {
            return null;
        }

        // The modifiers may have been let go a moment before the key.
        var held = modifiers | _held;
        _held = modifiers;
        bool leavesTheBox = virtualKey is 0x09 or 0x1B; // Tab, Esc
        return held == HotkeyModifiers.None || leavesTheBox ? null : new Hotkey(held, virtualKey);
    }
}
