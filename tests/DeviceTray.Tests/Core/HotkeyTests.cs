using DeviceTray.Core.Hotkeys;

namespace DeviceTray.Tests.Core;

public sealed class HotkeyTests
{
    [Theory]
    [InlineData("Win+Shift+B", HotkeyModifiers.Win | HotkeyModifiers.Shift, 0x42)]
    [InlineData("ctrl + shift + f12", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x7B)]
    [InlineData("Control+Windows+Space", HotkeyModifiers.Control | HotkeyModifiers.Win, 0x20)]
    [InlineData("Alt+Win+1", HotkeyModifiers.Alt | HotkeyModifiers.Win, 0x31)]
    [InlineData("Ctrl+Shift+D5", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x35)]
    [InlineData("Ctrl+Shift+PgDn", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x22)]
    [InlineData("Win+Alt+Num7", HotkeyModifiers.Win | HotkeyModifiers.Alt, 0x67)]
    [InlineData("F13", HotkeyModifiers.None, 0x7C)]
    [InlineData("MediaPlayPause", HotkeyModifiers.None, 0xB3)]
    [InlineData("Ctrl+Shift++", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0xBB)]
    [InlineData("Win+Ctrl+Alt+K", HotkeyModifiers.Win | HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x4B)]
    public void Parses_valid_hotkeys(string text, HotkeyModifiers modifiers, int vk)
    {
        Assert.True(Hotkey.TryParse(text, out var hotkey, out var error), error);
        Assert.Equal(modifiers, hotkey.Modifiers);
        Assert.Equal(vk, hotkey.VirtualKey);
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("   ", "empty")]
    [InlineData("Ctrl+Shift", "Add a key")]
    [InlineData("Ctrl+Shift+", "not a valid")]
    [InlineData("Ctrl+Ctrl+B", "repeated")]
    [InlineData("Ctrl+A+B", "only one")]
    [InlineData("Ctrl+Banana", "Unknown key")]
    [InlineData("B", "at least one modifier")]
    [InlineData("F5", "at least one modifier")]
    [InlineData("Shift+B", "Shift alone")]
    [InlineData("Ctrl+Alt+O", "AltGr")]
    [InlineData("Ctrl+Alt+Shift+L", "AltGr")]
    [InlineData("Ctrl+Alt+Comma", "AltGr")]
    public void Rejects_invalid_or_unsafe_hotkeys(string text, string expectedError)
    {
        Assert.False(Hotkey.TryParse(text, out _, out var error));
        Assert.Contains(expectedError, error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Ctrl+Alt+F9")] // AltGr rule only applies to character keys
    [InlineData("Win+Ctrl+Alt+O")] // with Win it is not AltGr
    [InlineData("Shift+F3")] // Shift+function key does not block typing
    public void Allows_edge_cases(string text) => Assert.True(Hotkey.TryParse(text, out _, out var error), error);

    [Theory]
    [InlineData("shift+win+b", "Shift+Win+B")]
    [InlineData("WIN+ALT+CTRL+SPACE", "Ctrl+Alt+Win+Space")]
    [InlineData("Ctrl+Shift+Return", "Ctrl+Shift+Enter")]
    [InlineData("Ctrl+Shift++", "Ctrl+Shift+Plus")]
    [InlineData("Win+Shift+Del", "Shift+Win+Delete")]
    public void Formats_in_canonical_order(string input, string expected)
    {
        Assert.Equal(expected, Hotkey.Parse(input).ToString());
    }

    [Fact]
    public void Every_known_key_round_trips()
    {
        for (int vk = 1; vk < 256; vk++)
        {
            if (!Hotkey.IsKnownKey(vk) || Hotkey.IsModifierKey(vk))
            {
                continue;
            }

            var hotkey = new Hotkey(HotkeyModifiers.Control | HotkeyModifiers.Win, vk);
            Assert.True(Hotkey.TryParse(hotkey.ToString(), out var parsed, out var error), $"{hotkey}: {error}");
            Assert.Equal(hotkey, parsed);
        }
    }

    [Fact]
    public void Unknown_virtual_key_formats_as_hex()
    {
        Assert.Equal("Ctrl+Win+0xE8", new Hotkey(HotkeyModifiers.Control | HotkeyModifiers.Win, 0xE8).ToString());
    }

    [Fact]
    public void Parse_throws_FormatException_for_bad_input()
    {
        Assert.Throws<FormatException>(() => Hotkey.Parse("Ctrl+"));
    }

    [Fact]
    public void Default_hotkeys_are_valid()
    {
        Assert.True(Hotkey.TryParse(DeviceTray.Core.Settings.AppSettings.DefaultOpenFlyoutHotkey, out _, out _));
        Assert.True(Hotkey.TryParse(DeviceTray.Core.Settings.AppSettings.DefaultCycleOutputHotkey, out _, out _));
    }
}

public sealed class HotkeyBinderTests
{
    private readonly FakeHotkeyRegistrar _registrar = new();

    [Fact]
    public void Registers_all_valid_hotkeys()
    {
        var errors = new HotkeyBinder(_registrar).Apply(Map("Win+Shift+B", "Win+Shift+O"));

        Assert.Empty(errors);
        Assert.Equal(Hotkey.Parse("Win+Shift+B"), _registrar.Registered[HotkeyAction.OpenFlyout]);
        Assert.Equal(Hotkey.Parse("Win+Shift+O"), _registrar.Registered[HotkeyAction.CycleOutput]);
    }

    [Fact]
    public void Empty_hotkey_means_disabled_and_unregisters_previous()
    {
        var binder = new HotkeyBinder(_registrar);
        binder.Apply(Map("Win+Shift+B", "Win+Shift+O"));

        var errors = binder.Apply(Map("Win+Shift+B", null));

        Assert.Empty(errors);
        Assert.False(_registrar.Registered.ContainsKey(HotkeyAction.CycleOutput));
    }

    [Fact]
    public void Same_combination_twice_is_an_internal_conflict()
    {
        var errors = new HotkeyBinder(_registrar).Apply(Map("Win+Shift+B", "shift+win+b"));

        Assert.True(_registrar.Registered.ContainsKey(HotkeyAction.OpenFlyout));
        Assert.False(_registrar.Registered.ContainsKey(HotkeyAction.CycleOutput));
        Assert.Contains("Open flyout", errors[HotkeyAction.CycleOutput], StringComparison.Ordinal);
    }

    [Fact]
    public void Combination_owned_by_another_app_is_reported()
    {
        _registrar.TakenBySystem.Add(Hotkey.Parse("Win+Shift+B"));

        var errors = new HotkeyBinder(_registrar).Apply(Map("Win+Shift+B", "Win+Shift+O"));

        Assert.Contains("already used by Windows or another app", errors[HotkeyAction.OpenFlyout], StringComparison.Ordinal);
        Assert.True(_registrar.Registered.ContainsKey(HotkeyAction.CycleOutput));
    }

    [Fact]
    public void Unparseable_hotkey_is_reported_not_registered()
    {
        var errors = new HotkeyBinder(_registrar).Apply(Map("Ctrl+Nope", null));

        Assert.Contains("Unknown key", errors[HotkeyAction.OpenFlyout], StringComparison.Ordinal);
        Assert.Empty(_registrar.Registered);
    }

    private static Dictionary<HotkeyAction, string?> Map(string? open, string? cycle) => new()
    {
        [HotkeyAction.OpenFlyout] = open,
        [HotkeyAction.CycleOutput] = cycle,
    };
}
