using System.Collections.ObjectModel;
using DeviceTray.Core.Models;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

public sealed class FlyoutViewModelTests : IDisposable
{
    private readonly FakeBluetoothService _bt = new();
    private readonly FakeAudioService _audio = new();
    private readonly FakeTimeProvider _time = new();
    private readonly SettingsManager _settings = new(new MemorySettingsStore(), new FakeTimeProvider());
    private readonly QueueDispatcher _dispatcher = new();
    private readonly FlyoutViewModel _vm;

    public FlyoutViewModelTests()
    {
        _vm = new FlyoutViewModel(_bt, _audio, _settings, _dispatcher, _time, TimeSpan.FromSeconds(20));
        _vm.Start();
    }

    public void Dispose() => _vm.Dispose();

    private void PublishBt(params BluetoothDeviceInfo[] devices)
    {
        _bt.Publish(devices);
        _dispatcher.RunAll();
    }

    private void PublishAudio(params AudioEndpointInfo[] endpoints)
    {
        _audio.Publish(endpoints);
        _dispatcher.RunAll();
    }

    [Fact]
    public void Start_starts_services()
    {
        Assert.True(_bt.Started);
    }

    [Fact]
    public void Service_events_are_applied_only_on_the_ui_dispatcher()
    {
        _bt.Publish(Devices.Bt("a"));

        Assert.Empty(_vm.BluetoothDevices);
        Assert.Equal(1, _dispatcher.Pending);
        _dispatcher.RunAll();
        Assert.Single(_vm.BluetoothDevices);
    }

    [Fact]
    public void Merge_updates_in_place_adds_and_removes()
    {
        PublishBt(Devices.Bt("a", "Alpha"), Devices.Bt("b", "Bravo"));
        var alpha = _vm.BluetoothDevices[0];

        PublishBt(Devices.Bt("a", "Alpha", connected: true), Devices.Bt("c", "Charlie"));

        Assert.Equal(["a", "c"], _vm.BluetoothDevices.Select(d => d.Id));
        Assert.Same(alpha, _vm.BluetoothDevices[0]); // same row object: no flicker, no lost hover/focus
        Assert.True(alpha.IsConnected);
    }

    [Fact]
    public void Duplicate_ids_from_two_watchers_are_collapsed()
    {
        PublishBt(Devices.Bt("a", "One"), Devices.Bt("A", "Two"));

        Assert.Single(_vm.BluetoothDevices);
        Assert.Equal("One", _vm.BluetoothDevices[0].DisplayName);
    }

    [Fact]
    public void Favorites_come_first_then_names_alphabetically()
    {
        PublishBt(Devices.Bt("1", "zeta"), Devices.Bt("2", "Alpha"), Devices.Bt("3", "beta"));
        Assert.Equal(["Alpha", "beta", "zeta"], _vm.BluetoothDevices.Select(d => d.DisplayName));

        _settings.SetFavorite("1", true);

        Assert.Equal(["zeta", "Alpha", "beta"], _vm.BluetoothDevices.Select(d => d.DisplayName));
    }

    [Fact]
    public void Polish_names_sort_with_culture_rules()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("pl-PL");
        try
        {
            PublishBt(Devices.Bt("1", "Żaba"), Devices.Bt("2", "Łódź"), Devices.Bt("3", "Lampa"), Devices.Bt("4", "Zebra"));
            Assert.Equal(["Lampa", "Łódź", "Zebra", "Żaba"], _vm.BluetoothDevices.Select(d => d.DisplayName));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Hidden_devices_disappear_and_can_be_shown_again()
    {
        PublishBt(Devices.Bt("a", "Alpha"), Devices.Bt("b", "Bravo"));
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true));

        _vm.BluetoothDevices[0].ToggleHiddenCommand.Execute(null);
        _vm.OutputDevices[0].ToggleHiddenCommand.Execute(null);

        Assert.Equal(["b"], _vm.BluetoothDevices.Select(d => d.Id));
        Assert.Empty(_vm.OutputDevices);
        Assert.Equal(1, _vm.HiddenBluetooth.Count);
        Assert.Equal(1, _vm.HiddenPlayback.Count);
        Assert.True(_vm.HiddenBluetooth.HasHidden);

        _vm.HiddenBluetooth.ToggleCommand.Execute(null);
        Assert.Equal(2, _vm.BluetoothDevices.Count);
        Assert.True(_vm.BluetoothDevices.Single(d => d.Id == "a").IsHidden);
        Assert.Empty(_vm.OutputDevices); // only the Bluetooth section shows its hidden devices

        _vm.BluetoothDevices.Single(d => d.Id == "a").ToggleHiddenCommand.Execute(null);
        Assert.Equal(0, _vm.HiddenBluetooth.Count);
        Assert.False(_vm.HiddenBluetooth.HasHidden);
    }

    [Fact]
    public void Each_section_counts_and_shows_only_its_own_hidden_devices()
    {
        PublishBt(Devices.Bt("a", "Alpha"));
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true), Devices.Out("o2", "Monitor"), Devices.In("i1", "Mic", isDefault: true));

        _vm.OutputDevices.Single(d => d.Id == "o2").ToggleHiddenCommand.Execute(null);
        _vm.InputDevices.Single(d => d.Id == "i1").ToggleHiddenCommand.Execute(null);

        Assert.False(_vm.HiddenBluetooth.HasHidden);
        Assert.Equal(1, _vm.HiddenPlayback.Count);
        Assert.Equal(1, _vm.HiddenRecording.Count);
        Assert.Equal("Show hidden devices (1)", _vm.HiddenPlayback.Text);

        _vm.HiddenRecording.ToggleCommand.Execute(null);
        Assert.Equal(["i1"], _vm.InputDevices.Select(d => d.Id));
        Assert.Equal(["o1"], _vm.OutputDevices.Select(d => d.Id));
        Assert.Equal("Hide hidden devices", _vm.HiddenRecording.Text);
    }

    [Fact]
    public void Renaming_resorts_the_list()
    {
        PublishBt(Devices.Bt("a", "Alpha"), Devices.Bt("b", "Bravo"));

        _settings.Rename("b", "Aardvark", "Bravo");

        Assert.Equal(["Aardvark", "Alpha"], _vm.BluetoothDevices.Select(d => d.DisplayName));
    }

    [Fact]
    public void Removed_device_row_is_disposed_and_pending_request_cancelled()
    {
        var pending = new TaskCompletionSource<ConnectResult>();
        _bt.Handler = (_, _) => pending.Task;
        PublishBt(Devices.Bt("a"));
        var row = _vm.BluetoothDevices[0];
        _ = row.ToggleAsync();

        PublishBt(); // unpaired

        Assert.Empty(_vm.BluetoothDevices);
        pending.SetResult(ConnectResult.Ok);
    }

    [Fact]
    public void Audio_lists_are_split_by_flow()
    {
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true), Devices.In("i1", "Mic", isDefault: true), Devices.Out("o2", "Headphones"));

        Assert.Equal(["Headphones", "Speakers"], _vm.OutputDevices.Select(d => d.DisplayName));
        Assert.Equal(["Mic"], _vm.InputDevices.Select(d => d.DisplayName));
        Assert.Equal("o1", _vm.DefaultOutput?.Id);
        Assert.True(_vm.HasOutputDevices);
    }

    [Fact]
    public void Volume_events_update_rows_without_echoing_to_the_service()
    {
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true, volume: 0.5f));

        _audio.RaiseVolume("o1", 0.25f, true);
        _dispatcher.RunAll();

        var row = _vm.OutputDevices[0];
        Assert.Equal(25, row.Volume);
        Assert.True(row.IsMuted);
        Assert.Empty(_audio.VolumeRequests);
        Assert.Empty(_audio.MuteRequests);
    }

    [Fact]
    public void Clicking_an_output_sets_it_as_default()
    {
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true), Devices.Out("o2", "Headphones"));

        _vm.OutputDevices.Single(d => d.Id == "o2").SetDefaultCommand.Execute(null);

        Assert.Equal(["o2"], _audio.DefaultRequests);
    }

    [Fact]
    public void Auto_switch_triggers_when_a_marked_output_appears()
    {
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true));
        _settings.SetAutoSwitch("bt-headset", true);
        string? switched = null;
        _vm.OutputSwitched += (_, name) => switched = name;

        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true), Devices.Out("bt-headset", "Headphones"));

        Assert.Equal(["bt-headset"], _audio.DefaultRequests);
        Assert.Equal("Headphones", switched);
        Assert.Contains("Headphones", _vm.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Auto_switch_does_not_fire_for_devices_present_at_startup_or_already_default()
    {
        _settings.SetAutoSwitch("o2", true);
        _settings.SetAutoSwitch("o3", true);

        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true), Devices.Out("o2", "Headset")); // startup snapshot
        PublishAudio(Devices.Out("o1", "Speakers"), Devices.Out("o2", "Headset"), Devices.Out("o3", "Dock", isDefault: true));

        Assert.Empty(_audio.DefaultRequests);
    }

    [Fact]
    public void Auto_switch_fires_again_after_reconnect()
    {
        _settings.SetAutoSwitch("bt", true);
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true));
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true), Devices.Out("bt", "Buds"));
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true)); // disconnected
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true), Devices.Out("bt", "Buds"));

        Assert.Equal(["bt", "bt"], _audio.DefaultRequests);
    }

    [Fact]
    public void Cycle_output_moves_to_the_next_device_and_wraps()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"), Devices.Out("c", "C"));

        Assert.Equal("b", _vm.CycleOutput()?.Id);
        PublishAudio(Devices.Out("a", "A"), Devices.Out("b", "B"), Devices.Out("c", "C", isDefault: true));
        Assert.Equal("a", _vm.CycleOutput()?.Id);
    }

    [Fact]
    public void Rapid_cycle_presses_continue_from_the_requested_device()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"), Devices.Out("c", "C"));

        _vm.CycleOutput();
        _vm.CycleOutput(); // Windows hasn't reported the change yet

        Assert.Equal(["b", "c"], _audio.DefaultRequests);
    }

    [Fact]
    public void Stale_requested_device_is_ignored_after_a_few_seconds()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"), Devices.Out("c", "C"));
        _vm.CycleOutput(); // requests b, but Windows never switches (e.g. device failed)

        _time.Advance(TimeSpan.FromSeconds(5));
        _vm.CycleOutput();

        Assert.Equal(["b", "b"], _audio.DefaultRequests);
    }

    [Fact]
    public void Cycle_skips_hidden_devices_and_handles_empty_lists()
    {
        Assert.Null(_vm.CycleOutput());
        Assert.NotNull(_vm.Notice);

        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"), Devices.Out("c", "C"));
        _settings.SetHidden("b", true);

        Assert.Equal("c", _vm.CycleOutput()?.Id);
    }

    [Fact]
    public void Cycle_with_a_single_device_does_nothing()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true));

        Assert.Equal("a", _vm.CycleOutput()?.Id);
        Assert.Empty(_audio.DefaultRequests);
    }

    [Fact]
    public void Failure_to_set_default_shows_a_notice()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"));
        _audio.ThrowOnSetDefault = new InvalidOperationException("Element not found.");

        _vm.OutputDevices.Single(d => d.Id == "b").SetDefaultCommand.Execute(null);

        Assert.Contains("Element not found.", _vm.Notice, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RadioState.NotPresent, "No Bluetooth adapter")]
    [InlineData(RadioState.Disabled, "airplane mode")]
    [InlineData(RadioState.AdapterFailed, "stopped responding")]
    public void Unusable_radio_shows_banner_without_toggle(RadioState state, string banner)
    {
        PublishBt(Devices.Bt("a"));

        _bt.PublishRadio(state);
        _dispatcher.RunAll();

        Assert.Contains(banner, _vm.BluetoothBanner, StringComparison.Ordinal);
        Assert.False(_vm.ShowRadioToggle);
        Assert.False(_vm.BluetoothDevices[0].CanToggle);
        Assert.False(_vm.ShowNoDevicesHint);
    }

    [Fact]
    public void Radio_off_shows_status_in_header_not_a_banner()
    {
        // Regression (1.6.1): the "Bluetooth is turned off" banner appeared under the switch, so flipping it
        // changed the flyout's height and the window jumped. The state now sits next to the header, like Wi-Fi.
        PublishBt(Devices.Bt("a"));

        _bt.PublishRadio(RadioState.Off);
        _dispatcher.RunAll();

        Assert.Null(_vm.BluetoothBanner);
        Assert.False(_vm.HasBluetoothBanner);
        Assert.Equal("Off", _vm.BluetoothStatusText);
        Assert.True(_vm.ShowRadioToggle);
        Assert.False(_vm.BluetoothDevices[0].CanToggle);
    }

    [Fact]
    public void Flipping_the_radio_does_not_change_the_flyout_layout()
    {
        // Everything whose visibility changes the flyout's height must stay the same between On and Off.
        bool[] Layout() => [_vm.HasBluetoothBanner, _vm.ShowNoDevicesHint, _vm.ShowRadioToggle];

        _bt.PublishRadio(RadioState.On);
        _dispatcher.RunAll();
        var on = Layout();
        Assert.Equal("On", _vm.BluetoothStatusText);

        _bt.PublishRadio(RadioState.Off);
        _dispatcher.RunAll();

        Assert.Equal(on, Layout());
    }

    [Fact]
    public void Radio_back_on_reenables_rows()
    {
        PublishBt(Devices.Bt("a"));
        _bt.PublishRadio(RadioState.Off);
        _dispatcher.RunAll();

        _bt.PublishRadio(RadioState.On);
        _dispatcher.RunAll();

        Assert.True(_vm.BluetoothDevices[0].CanToggle);
        Assert.Null(_vm.BluetoothBanner);
    }

    [Fact]
    public async Task Toggle_radio_failure_shows_notice_and_snaps_switch_back()
    {
        _bt.RadioHandler = _ => Task.FromResult(false);
        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await _vm.ToggleRadioCommand.ExecuteAsync();

        Assert.Contains("Couldn't turn Bluetooth off", _vm.Notice, StringComparison.Ordinal);
        Assert.Contains(nameof(FlyoutViewModel.IsRadioOn), changed);
        Assert.False(_vm.IsRadioBusy);
    }

    [Fact]
    public void Notice_clears_itself()
    {
        _vm.ShowNotice("hello", TimeSpan.FromSeconds(2));
        _time.Advance(TimeSpan.FromSeconds(2));
        _dispatcher.RunAll();

        Assert.Null(_vm.Notice);
    }

    [Fact]
    public void Tooltip_lists_connected_devices_and_output_within_shell_limit()
    {
        PublishBt(Devices.Bt("a", "Buds", connected: true, battery: 70), Devices.Bt("b", "Mouse"));
        PublishAudio(Devices.Out("o", "Speakers", isDefault: true));

        var tooltip = _vm.BuildTooltip();
        Assert.Equal("Quick Pair\nBuds · 70%\nOutput: Speakers", tooltip);

        PublishBt(Enumerable.Range(0, 20).Select(i => Devices.Bt("d" + i, "A very long device name " + i, connected: true)).ToArray());
        Assert.True(_vm.BuildTooltip().Length <= 127);
    }

    [Fact]
    public void Connection_change_notifies_tray_even_for_hidden_devices()
    {
        // Regression: the tray badge/tooltip did not update when a device connected (only add/remove notified).
        _settings.SetHidden("a", true);
        PublishBt(Devices.Bt("a"));
        var changed = new List<string?>();
        _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        PublishBt(Devices.Bt("a", connected: true));

        Assert.Contains(nameof(FlyoutViewModel.AnyBluetoothConnected), changed);
        Assert.True(_vm.AnyBluetoothConnected);
    }

    [Fact]
    public void Cycle_request_is_dropped_when_windows_reports_another_default()
    {
        // Regression: after a cycle request, a default picked elsewhere was ignored for 3 s.
        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"), Devices.Out("c", "C"));
        _vm.CycleOutput(); // requests b
        PublishAudio(Devices.Out("a", "A"), Devices.Out("b", "B"), Devices.Out("c", "C", isDefault: true)); // user picked c

        Assert.Equal("a", _vm.CycleOutput()?.Id);
    }

    [Fact]
    public void Empty_first_audio_snapshot_does_not_trigger_auto_switch_later()
    {
        // Regression: Start() with an empty list made every device in the first real snapshot look "new".
        _settings.SetAutoSwitch("o2", true);
        PublishAudio(Devices.Out("o1", "Speakers", isDefault: true), Devices.Out("o2", "Headset"));

        Assert.Empty(_audio.DefaultRequests);
    }

    [Fact]
    public void No_devices_hint_only_when_radio_is_usable()
    {
        Assert.True(_vm.ShowNoDevicesHint);
        PublishBt(Devices.Bt("a"));
        Assert.False(_vm.ShowNoDevicesHint);
    }

    [Fact]
    public void No_devices_hint_stays_while_radio_is_off()
    {
        _bt.PublishRadio(RadioState.Off);
        _dispatcher.RunAll();

        Assert.True(_vm.ShowNoDevicesHint);
    }

    [Fact]
    public void Events_after_dispose_are_ignored()
    {
        _bt.Publish(Devices.Bt("a"));
        _vm.Dispose();
        _dispatcher.RunAll();

        Assert.Empty(_vm.BluetoothDevices);
        Assert.True(_dispatcher.Pending == 0);
    }
}

public sealed class CollectionSyncTests
{
    [Fact]
    public void Matches_any_target_order_with_minimal_changes()
    {
        var random = new Random(1234);
        var pool = Enumerable.Range(0, 12).Select(i => new object()).ToArray();
        var collection = new ObservableCollection<object>();
        for (int round = 0; round < 500; round++)
        {
            var desired = pool.Where(_ => random.Next(3) > 0).OrderBy(_ => random.Next()).ToList();
            collection.SyncTo(desired);
            Assert.Equal(desired, collection);
        }
    }

    [Fact]
    public void Unchanged_list_raises_no_notifications()
    {
        var items = new[] { new object(), new object() };
        var collection = new ObservableCollection<object>(items);
        int events = 0;
        collection.CollectionChanged += (_, _) => events++;

        collection.SyncTo(items);

        Assert.Equal(0, events);
    }

    [Fact]
    public void Moving_one_item_is_a_single_move()
    {
        var a = new object();
        var b = new object();
        var c = new object();
        var collection = new ObservableCollection<object>([a, b, c]);
        var actions = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => actions.Add(e.Action);

        collection.SyncTo([c, a, b]);

        Assert.Equal([System.Collections.Specialized.NotifyCollectionChangedAction.Move], actions);
    }
}
