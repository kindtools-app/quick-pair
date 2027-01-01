using System.Text;
using DeviceTray.Core.Hotkeys;
using DeviceTray.Core.Models;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

/// <summary>Settings must survive a busy, damaged or newer file.</summary>
public sealed class SettingsSafetyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DeviceTray.Tests", "safety " + Guid.NewGuid().ToString("N"));

    public SettingsSafetyTests() => Directory.CreateDirectory(_dir);

    private string FilePath => Path.Combine(_dir, "settings.json");

    private void Write(string json) => File.WriteAllText(FilePath, json, new UTF8Encoding(false));

    private JsonSettingsStore Store() => new(FilePath) { ReadRetryDelay = TimeSpan.FromMilliseconds(5) };

    [Fact]
    public async Task A_file_busy_for_a_moment_is_read_after_all()
    {
        Write("""{ "Favorites": ["buds"], "Theme": "Dark" }""");
        var busy = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Run(async () =>
        {
            await Task.Delay(100);
            busy.Dispose();
        });

        var loaded = new JsonSettingsStore(FilePath) { ReadRetryDelay = TimeSpan.FromMilliseconds(50) }.Load();

        Assert.Contains("buds", loaded.Favorites);
        Assert.Equal(ThemeMode.Dark, loaded.Theme);
        await release;
    }

    [Fact]
    public void A_file_that_stayed_busy_keeps_the_users_settings_when_saving_later()
    {
        Write("""{ "Favorites": ["buds"], "DisplayNames": { "a": "Kitchen" }, "Theme": "Dark" }""");
        var store = Store();
        AppSettings session;
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            session = store.Load();
            Assert.NotNull(store.LastError);
            Assert.Empty(session.Favorites);
        }

        session.ShowBattery = false;
        store.Save(session);
        session.ShowWifiToggle = false;
        store.Save(session);

        var loaded = Store().Load();
        Assert.Contains("buds", loaded.Favorites);
        Assert.Equal("Kitchen", loaded.DisplayNames["a"]);
        Assert.Equal(ThemeMode.Dark, loaded.Theme);
        Assert.False(loaded.ShowBattery);
        Assert.False(loaded.ShowWifiToggle);
    }

    [Theory]
    [InlineData("\"Theme\": \"Midnight\"")] // a value from a newer version
    [InlineData("\"ShowBattery\": \"yes\"")]
    [InlineData("\"MiniBarPosition\": \"top\"")]
    [InlineData("\"Hidden\": { \"a\": 1 }")]
    [InlineData("\"LastUpdateCheck\": \"yesterday\"")]
    public void One_unreadable_value_does_not_reset_the_others(string bad)
    {
        Write("{ \"Favorites\": [\"buds\"], " + bad + ", \"DisplayNames\": { \"a\": \"Kitchen\" } }");
        var store = Store();

        var loaded = store.Load();

        Assert.Contains("buds", loaded.Favorites);
        Assert.Equal("Kitchen", loaded.DisplayNames["a"]);
        Assert.NotNull(store.LastError);
        Assert.True(File.Exists(FilePath));
        Assert.Single(Directory.GetFiles(_dir, "settings.corrupt-*.json")); // the original is kept
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"Favorites\": [\"bu")]
    [InlineData("\0\0\0\0")] // what a power cut can leave
    public void A_damaged_file_falls_back_to_the_last_good_copy(string damaged)
    {
        var first = new AppSettings().Normalize();
        first.Favorites.Add("buds");
        Store().Save(first);
        Store().Save(first);
        Write(damaged);
        var store = Store();

        var loaded = store.Load();

        Assert.Contains("buds", loaded.Favorites);
        Assert.NotNull(store.LastError);
    }

    [Fact]
    public void A_damaged_file_never_replaces_the_good_copy()
    {
        var first = new AppSettings().Normalize();
        first.Favorites.Add("buds");
        Store().Save(first);
        Store().Save(first);
        Write("{ broken");

        var store = Store();
        store.Save(store.Load());
        Write("{ broken again");

        Assert.Contains("buds", Store().Load().Favorites);
    }

    [Fact]
    public void A_failed_save_is_tried_again_by_itself()
    {
        var store = new MemorySettingsStore { ThrowOnSave = new IOException("busy") };
        var time = new FakeTimeProvider();
        var manager = new SettingsManager(store, time);
        manager.SetFavorite("buds", true);
        time.Advance(TimeSpan.FromSeconds(1));
        store.ThrowOnSave = null;

        time.Advance(TimeSpan.FromSeconds(30));

        Assert.Contains("buds", store.Stored.Favorites);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}

public sealed class HonestStateTests : IDisposable
{
    private readonly FakeBluetoothService _bt = new();
    private readonly FakeAudioService _audio = new();
    private readonly SettingsManager _settings = new(new MemorySettingsStore(), new FakeTimeProvider());
    private readonly QueueDispatcher _dispatcher = new();
    private readonly FakeTimeProvider _time = new();
    private readonly FlyoutViewModel _vm;
    private readonly List<string> _switched = [];

    public HonestStateTests()
    {
        _vm = new FlyoutViewModel(_bt, _audio, _settings, _dispatcher, _time);
        _vm.OutputSwitched += (_, name) => _switched.Add(name);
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
    public void A_microphone_that_could_not_be_muted_is_not_shown_as_muted()
    {
        PublishAudio(Devices.In("mic", "Microphone", isDefault: true));
        _audio.ThrowOnSetMute = new InvalidOperationException("gone");
        var mic = _vm.DefaultInput!;
        var raised = new List<string?>();
        mic.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        mic.ToggleMuteCommand.Execute(null);

        Assert.False(mic.IsMuted);
        Assert.Contains(nameof(mic.IsMuted), raised); // a bound switch goes back
        Assert.NotNull(_vm.Notice);
    }

    [Fact]
    public void A_volume_that_could_not_be_set_goes_back_and_moves_no_linked_slider()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true, volume: 0.5f), Devices.Out("b", "B", volume: 0.3f));
        _vm.ToggleLinkOutputCommand.Execute(null);
        _audio.ThrowOnSetVolume = new InvalidOperationException("gone");

        Output("a").Volume = 70;

        Assert.Equal(50, Output("a").Volume);
        Assert.Equal(30, Output("b").Volume);
    }

    [Fact]
    public void A_failed_hotkey_switch_is_not_announced_as_done()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"));
        _audio.ThrowOnSetDefault = new InvalidOperationException("refused");

        Assert.Null(_vm.CycleOutput());

        Assert.Empty(_switched);
        Assert.Contains("refused", _vm.Notice);

        // and the next press tries the same device again instead of skipping it
        _audio.ThrowOnSetDefault = null;
        Assert.Equal("b", _vm.CycleOutput()!.Id);
    }

    [Fact]
    public void A_failed_automatic_switch_shows_the_error_not_success()
    {
        _settings.SetAutoSwitch("b", true);
        PublishAudio(Devices.Out("a", "A", isDefault: true));
        _audio.ThrowOnSetDefault = new InvalidOperationException("refused");

        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"));

        Assert.Empty(_switched);
        Assert.Contains("refused", _vm.Notice);
    }

    [Fact]
    public void Two_quick_presses_with_two_devices_end_on_the_first_one()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true), Devices.Out("b", "B"));

        _vm.CycleOutput();
        _vm.CycleOutput(); // Windows has not reported B as the default yet

        Assert.Equal(["b", "a"], _audio.DefaultRequests);
        Assert.Equal(["B", "A"], _switched);
    }

    [Fact]
    public void Linked_sliders_keep_their_distance_after_reaching_the_end()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true, volume: 0.8f), Devices.Out("b", "B", volume: 0.4f));
        _vm.ToggleLinkOutputCommand.Execute(null);

        Output("a").Volume = 40;
        Output("a").Volume = 0;
        Assert.Equal(0, Output("b").Volume);
        Output("a").Volume = 30;
        Assert.Equal(0, Output("b").Volume);
        Output("a").Volume = 80;

        Assert.Equal(40, Output("b").Volume); // was 80: a quiet device came back loud
    }

    [Fact]
    public void A_linked_slider_changed_elsewhere_starts_from_its_new_place()
    {
        PublishAudio(Devices.Out("a", "A", isDefault: true, volume: 0.8f), Devices.Out("b", "B", volume: 0.4f));
        _vm.ToggleLinkOutputCommand.Execute(null);
        Output("a").Volume = 0;
        _audio.RaiseVolume("b", 0.2f, false);
        _dispatcher.RunAll();

        Output("a").Volume = 10;

        Assert.Equal(30, Output("b").Volume);
    }

    [Fact]
    public async Task A_device_that_connects_after_the_failure_message_shows_as_connected_at_once()
    {
        _bt.Publish(Devices.Bt("buds"));
        _dispatcher.RunAll();
        var buds = _vm.BluetoothDevices.Single();
        _bt.Handler = (_, _) => Task.FromResult(ConnectResult.Fail("no answer"));
        await buds.ToggleAsync();
        Assert.True(buds.IsFailed);

        _bt.Publish(Devices.Bt("buds", connected: true));
        _dispatcher.RunAll();

        Assert.Equal(ConnectionState.Connected, buds.State);
        Assert.Null(buds.Error);
    }

    [Theory]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+V")]
    [InlineData("Ctrl+Z")]
    [InlineData("Alt+F4")]
    [InlineData("Alt+Tab")]
    public void Hotkeys_every_program_needs_are_refused(string text)
    {
        Assert.False(Hotkey.TryParse(text, out _, out var error));
        Assert.Contains(text, error);
    }

    [Theory]
    [InlineData("Ctrl+Shift+C")]
    [InlineData("Alt+F5")]
    [InlineData("Win+Shift+V")]
    public void Similar_hotkeys_stay_allowed(string text) => Assert.True(Hotkey.TryParse(text, out _, out _));
}
