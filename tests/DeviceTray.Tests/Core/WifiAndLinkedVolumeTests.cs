using DeviceTray.Core.Models;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

public sealed class WifiAndLinkedVolumeTests : IDisposable
{
    private readonly FakeBluetoothService _bt = new();
    private readonly FakeAudioService _audio = new();
    private readonly FakeWifiService _wifi = new();
    private readonly SettingsManager _settings = new(new MemorySettingsStore(), new FakeTimeProvider());
    private readonly QueueDispatcher _dispatcher = new();
    private readonly FlyoutViewModel _vm;

    public WifiAndLinkedVolumeTests()
    {
        _vm = new FlyoutViewModel(_bt, _audio, _settings, _dispatcher, new FakeTimeProvider(), wifi: _wifi);
        _vm.Start();
    }

    public void Dispose() => _vm.Dispose();

    private void PublishAudio(params AudioEndpointInfo[] endpoints)
    {
        _audio.Publish(endpoints);
        _dispatcher.RunAll();
    }

    private AudioDeviceViewModel Output(string id) => _vm.OutputDevices.Single(d => d.Id == id);

    [Fact]
    public void Wifi_row_follows_the_radio_and_the_setting()
    {
        Assert.True(_wifi.Started);
        Assert.True(_vm.ShowWifi);
        Assert.True(_vm.IsWifiOn);

        _wifi.Raise(RadioState.NotPresent);
        _dispatcher.RunAll();
        Assert.False(_vm.ShowWifi);

        _wifi.Raise(RadioState.Off);
        _dispatcher.RunAll();
        Assert.True(_vm.ShowWifi);
        Assert.False(_vm.IsWifiOn);

        _settings.Update(s => s.ShowWifiToggle = false);
        Assert.False(_vm.ShowWifi);
    }

    [Fact]
    public void Wifi_switch_flips_the_radio_and_reports_failure()
    {
        _vm.ToggleWifiCommand.Execute(null);
        Assert.Equal([false], _wifi.Requests);
        Assert.False(_vm.IsWifiOn);
        Assert.Null(_vm.Notice);

        _wifi.Succeed = false;
        _vm.ToggleWifiCommand.Execute(null);
        Assert.False(_vm.IsWifiOn);
        Assert.NotNull(_vm.Notice);
    }

    [Fact]
    public void No_wifi_service_means_no_row()
    {
        using var vm = new FlyoutViewModel(_bt, _audio, _settings, _dispatcher);
        vm.Start();
        Assert.False(vm.ShowWifi);
    }

    [Fact]
    public void Unlinked_sliders_move_alone()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true, volume: 0.5f), Devices.Out("b", "B", volume: 0.3f));

        Output("a").Volume = 60;

        Assert.Equal(30, Output("b").Volume);
        Assert.DoesNotContain(_audio.VolumeRequests, r => r.Id == "b");
    }

    [Fact]
    public void Linked_sliders_move_together_by_the_same_amount_and_clamp()
    {
        PublishAudio(
            Devices.Out("a", "A", isDefault: true, volume: 0.5f),
            Devices.Out("b", "B", volume: 0.3f),
            Devices.Out("c", "C", volume: 0.95f),
            Devices.In("m", "Mic", isDefault: true));
        _vm.ToggleLinkOutputCommand.Execute(null);
        Assert.True(_vm.IsOutputLinked);
        Assert.False(_vm.IsInputLinked);

        Output("a").Volume = 60;

        Assert.Equal(40, Output("b").Volume);
        Assert.Equal(100, Output("c").Volume);
        Assert.Equal(80, _vm.InputDevices.Single().Volume);
        Assert.Contains(_audio.VolumeRequests, r => r.Id == "b" && Math.Abs(r.Volume - 0.4f) < 0.001f);

        Output("b").Volume = 20;

        Assert.Equal(40, Output("a").Volume);
        Assert.Equal(85, Output("c").Volume); // 95 + 10 - 20: the part beyond 100 is not lost
    }

    [Fact]
    public void Outside_volume_changes_are_not_linked()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true, volume: 0.5f), Devices.Out("b", "B", volume: 0.3f));
        _vm.ToggleLinkOutputCommand.Execute(null);

        _audio.RaiseVolume("a", 0.9f, false);
        _dispatcher.RunAll();

        Assert.Equal(90, Output("a").Volume);
        Assert.Equal(30, Output("b").Volume);
    }

    [Fact]
    public void Link_button_shows_only_with_sliders_and_two_devices()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true));
        Assert.False(_vm.ShowOutputLink);

        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"));
        Assert.True(_vm.ShowOutputLink);

        _settings.Update(s => s.ShowVolumeSliders = false);
        Assert.False(_vm.ShowOutputLink);
    }
}
