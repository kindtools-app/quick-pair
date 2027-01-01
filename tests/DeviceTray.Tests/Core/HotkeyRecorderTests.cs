using DeviceTray.Core.Hotkeys;

namespace DeviceTray.Tests.Core;

public sealed class HotkeyRecorderTests
{
    private const HotkeyModifiers WinAlt = HotkeyModifiers.Win | HotkeyModifiers.Alt;
    private const int WinKey = 0x5B;
    private const int AltKey = 0x12;

    private readonly HotkeyRecorder _recorder = new();

    /// <summary>Win+Alt+M belongs to Windows: only the key coming up arrives, and the box looked dead (1.7.0 test).</summary>
    [Fact]
    public void A_combination_another_program_owns_is_noticed_when_the_key_comes_up()
    {
        PressWinAlt();

        Assert.Equal(new Hotkey(WinAlt, 'M'), _recorder.KeyUp('M', WinAlt));
    }

    [Fact]
    public void Also_when_the_modifiers_are_let_go_first()
    {
        PressWinAlt();
        Assert.Null(_recorder.KeyUp(WinKey, HotkeyModifiers.Alt));
        Assert.Null(_recorder.KeyUp(AltKey, HotkeyModifiers.None));

        Assert.Equal(new Hotkey(WinAlt, 'M'), _recorder.KeyUp('M', HotkeyModifiers.None));
    }

    [Fact]
    public void A_normal_press_is_not_reported_twice()
    {
        PressWinAlt();
        _recorder.KeyDown('P', WinAlt);

        Assert.Null(_recorder.KeyUp('P', WinAlt));
    }

    [Fact]
    public void Keys_held_before_recording_started_are_ignored()
    {
        PressWinAlt();
        _recorder.Reset();

        Assert.Null(_recorder.KeyUp('M', HotkeyModifiers.None));
        Assert.Null(_recorder.KeyUp(0x09, HotkeyModifiers.Shift)); // Shift+Tab into the box
    }

    private void PressWinAlt()
    {
        _recorder.KeyDown(WinKey, HotkeyModifiers.Win);
        _recorder.KeyDown(AltKey, WinAlt);
    }
}
