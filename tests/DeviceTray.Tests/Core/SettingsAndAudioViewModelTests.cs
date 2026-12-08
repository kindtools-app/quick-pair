using DeviceTray.Core.Hotkeys;
using DeviceTray.Core.Models;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

public sealed class SettingsViewModelTests
{
    private readonly SettingsManager _settings = new(new MemorySettingsStore(), new FakeTimeProvider());
    private readonly FakeHotkeyRegistrar _registrar = new();
    private readonly FakeStartup _startup = new();
    private readonly SettingsViewModel _vm;

    public SettingsViewModelTests()
    {
        _vm = new SettingsViewModel(_settings, _startup, new HotkeyBinder(_registrar).Apply);
        _vm.ApplyStoredHotkeys();
    }

    [Fact]
    public void Stored_hotkeys_are_registered_at_start()
    {
        Assert.Equal(Hotkey.Parse(AppSettings.DefaultOpenFlyoutHotkey), _registrar.Registered[HotkeyAction.OpenFlyout]);
        Assert.Null(_vm.OpenFlyoutHotkeyError);
    }

    [Fact]
    public void Valid_new_hotkey_is_registered_and_saved_normalized()
    {
        Assert.True(_vm.SetHotkey(HotkeyAction.OpenFlyout, "shift+ctrl+f9"));

        Assert.Equal("Ctrl+Shift+F9", _settings.Current.OpenFlyoutHotkey);
        Assert.Equal("Ctrl+Shift+F9", _vm.OpenFlyoutHotkey);
        Assert.Equal(Hotkey.Parse("Ctrl+Shift+F9"), _registrar.Registered[HotkeyAction.OpenFlyout]);
    }

    [Fact]
    public void Invalid_hotkey_shows_error_and_keeps_the_old_one()
    {
        Assert.False(_vm.SetHotkey(HotkeyAction.OpenFlyout, "Shift+A"));

        Assert.NotNull(_vm.OpenFlyoutHotkeyError);
        Assert.Equal(AppSettings.DefaultOpenFlyoutHotkey, _settings.Current.OpenFlyoutHotkey);
        Assert.Equal(Hotkey.Parse(AppSettings.DefaultOpenFlyoutHotkey), _registrar.Registered[HotkeyAction.OpenFlyout]);
    }

    [Fact]
    public void Hotkey_taken_by_another_app_is_rejected_and_old_one_restored()
    {
        _registrar.TakenBySystem.Add(Hotkey.Parse("Ctrl+Win+F1"));

        Assert.False(_vm.SetHotkey(HotkeyAction.CycleOutput, "Ctrl+Win+F1"));

        Assert.Contains("already used", _vm.CycleOutputHotkeyError, StringComparison.Ordinal);
        Assert.Equal(AppSettings.DefaultCycleOutputHotkey, _settings.Current.CycleOutputHotkey);
        Assert.Equal(Hotkey.Parse(AppSettings.DefaultCycleOutputHotkey), _registrar.Registered[HotkeyAction.CycleOutput]);
    }

    [Fact]
    public void Same_hotkey_for_both_actions_is_a_conflict()
    {
        Assert.False(_vm.SetHotkey(HotkeyAction.CycleOutput, AppSettings.DefaultOpenFlyoutHotkey));

        Assert.Contains("Open flyout", _vm.CycleOutputHotkeyError, StringComparison.Ordinal);
        Assert.Equal(AppSettings.DefaultCycleOutputHotkey, _settings.Current.CycleOutputHotkey);
    }

    [Fact]
    public void Clearing_disables_the_hotkey()
    {
        _vm.ClearCycleOutputHotkeyCommand.Execute(null);

        Assert.Equal(string.Empty, _settings.Current.CycleOutputHotkey);
        Assert.Equal("None", _vm.CycleOutputHotkey);
        Assert.False(_registrar.Registered.ContainsKey(HotkeyAction.CycleOutput));
    }

    [Fact]
    public void Reset_restores_default_hotkeys()
    {
        _vm.SetHotkey(HotkeyAction.OpenFlyout, "Ctrl+Win+F2");
        _vm.ResetHotkeysCommand.Execute(null);

        Assert.Equal(AppSettings.DefaultOpenFlyoutHotkey, _settings.Current.OpenFlyoutHotkey);
        Assert.Equal(Hotkey.Parse(AppSettings.DefaultOpenFlyoutHotkey), _registrar.Registered[HotkeyAction.OpenFlyout]);
    }

    [Fact]
    public void Startup_toggle_writes_registration_and_reports_errors()
    {
        _vm.StartWithWindows = true;
        Assert.True(_startup.IsEnabled);

        _startup.ThrowOnSet = new UnauthorizedAccessException("policy");
        _vm.StartWithWindows = false;
        Assert.True(_startup.IsEnabled);
        Assert.Contains("policy", _vm.StartupError, StringComparison.Ordinal);
    }

    [Fact]
    public void Toggles_and_counters_reflect_settings()
    {
        _vm.ShowBattery = false;
        _vm.Theme = ThemeMode.Dark;
        _settings.SetHidden("x", true);
        _settings.Rename("y", "Name", "Other");

        Assert.False(_settings.Current.ShowBattery);
        Assert.Equal(ThemeMode.Dark, _settings.Current.Theme);
        Assert.Equal(1, _vm.HiddenCount);
        Assert.Equal(1, _vm.RenamedCount);

        _vm.ResetHiddenCommand.Execute(null);
        _vm.ResetNamesCommand.Execute(null);
        Assert.Equal(0, _vm.HiddenCount);
        Assert.Equal(0, _vm.RenamedCount);
        Assert.False(_vm.ResetHiddenCommand.CanExecute(null));
    }
}

public sealed class AudioDeviceViewModelTests
{
    private readonly FakeAudioService _service = new();
    private readonly SettingsManager _settings = new(new MemorySettingsStore(), new FakeTimeProvider());

    [Theory]
    [InlineData(55.4, 55, 0.55f)]
    [InlineData(-10, 0, 0f)]
    [InlineData(250, 100, 1f)]
    public void Slider_volume_is_clamped_rounded_and_sent(double input, double expected, float sent)
    {
        var vm = new AudioDeviceViewModel(Devices.Out("o", "Speakers"), _service, _settings);

        vm.Volume = input;

        Assert.Equal(expected, vm.Volume);
        Assert.Equal(sent, _service.VolumeRequests.Last().Volume, 3);
    }

    [Fact]
    public void Mute_toggle_is_sent_and_changes_glyph()
    {
        var vm = new AudioDeviceViewModel(Devices.Out("o", "Speakers"), _service, _settings);
        var before = vm.VolumeGlyph;

        vm.ToggleMuteCommand.Execute(null);

        Assert.True(vm.IsMuted);
        Assert.Equal([("o", true)], _service.MuteRequests);
        Assert.NotEqual(before, vm.VolumeGlyph);
    }

    [Fact]
    public void Default_device_cannot_be_set_again()
    {
        var vm = new AudioDeviceViewModel(Devices.Out("o", "Speakers", isDefault: true), _service, _settings);

        Assert.False(vm.SetDefaultCommand.CanExecute(null));
        vm.SetAsDefault();
        Assert.Empty(_service.DefaultRequests);
    }

    [Fact]
    public void Update_refreshes_default_state()
    {
        var vm = new AudioDeviceViewModel(Devices.Out("o", "Speakers"), _service, _settings);

        vm.Update(Devices.Out("o", "Speakers", isDefault: true));

        Assert.True(vm.IsDefault);
        Assert.False(vm.SetDefaultCommand.CanExecute(null));
    }

    [Fact]
    public void Communications_only_default_is_called_out()
    {
        var info = new AudioEndpointInfo("o", "Headset", "Buds", AudioFlow.Render, DeviceKind.Headset, false, true, 1, false);
        var vm = new AudioDeviceViewModel(info, _service, _settings);

        Assert.True(vm.IsCommunicationsOnly);
        Assert.Equal("Buds · default for calls", vm.Subtitle);
    }

    [Fact]
    public void Auto_switch_is_only_offered_for_outputs()
    {
        var output = new AudioDeviceViewModel(Devices.Out("o", "Speakers"), _service, _settings);
        var input = new AudioDeviceViewModel(Devices.In("i", "Mic"), _service, _settings);

        Assert.True(output.ToggleAutoSwitchCommand.CanExecute(null));
        Assert.False(input.ToggleAutoSwitchCommand.CanExecute(null));

        output.ToggleAutoSwitchCommand.Execute(null);
        output.RefreshSettings();
        Assert.True(output.IsAutoSwitch);
        Assert.Contains("Don't switch", output.AutoSwitchMenuText, StringComparison.Ordinal);
    }

    [Fact]
    public void Full_name_matches_windows_format()
    {
        Assert.Equal("Speakers (Realtek(R) Audio)", new AudioEndpointInfo("x", "Speakers", "Realtek(R) Audio", AudioFlow.Render, DeviceKind.Speaker, false, false, 1, false).FullName);
        Assert.Equal("Speakers", new AudioEndpointInfo("x", "Speakers", "", AudioFlow.Render, DeviceKind.Speaker, false, false, 1, false).FullName);
    }
}
