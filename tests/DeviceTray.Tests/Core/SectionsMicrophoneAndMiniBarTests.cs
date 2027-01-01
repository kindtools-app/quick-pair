using DeviceTray.Core.Hotkeys;
using DeviceTray.Core.Layout;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Models;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

/// <summary>New in 1.7: foldable sections, the microphone hotkey, the mini bar's edge and monitor.</summary>
public sealed class SectionsMicrophoneAndMiniBarTests : IDisposable
{
    private readonly FakeAudioService _audio = new();
    private readonly FakeBluetoothService _bluetooth = new();
    private readonly SettingsManager _settings = new(new MemorySettingsStore(), new FakeTimeProvider());
    private readonly FakeTimeProvider _time = new();
    private readonly QueueDispatcher _dispatcher = new();
    private readonly FlyoutViewModel _vm;

    public SectionsMicrophoneAndMiniBarTests() =>
        _vm = new FlyoutViewModel(_bluetooth, _audio, _settings, _dispatcher, _time);

    public void Dispose() => _vm.Dispose();

    // ---- Sections

    [Fact]
    public void Sections_start_expanded_and_a_folded_one_is_remembered()
    {
        Assert.True(_vm.RecordingSection.IsExpanded);

        _vm.RecordingSection.IsExpanded = false;

        Assert.Contains("recording", _settings.Current.CollapsedSections);
        Assert.False(new FlyoutViewModel(_bluetooth, _audio, _settings, _dispatcher, _time).RecordingSection.IsExpanded);
        Assert.True(_vm.PlaybackSection.IsExpanded);
        _vm.RecordingSection.IsExpanded = true;
        Assert.Empty(_settings.Current.CollapsedSections);
    }

    [Fact]
    public void Folded_playback_section_shows_the_default_device_and_its_volume()
    {
        Start(Devices.Out("a", "Speakers", isDefault: true, volume: 0.4f));
        Assert.Null(_vm.PlaybackSection.Summary);
        _vm.PlaybackSection.IsExpanded = false;
        Assert.Equal("Speakers · 40%", _vm.PlaybackSection.Summary);

        bool raised = false;
        _vm.PlaybackSection.PropertyChanged += (_, _) => raised = true;
        _vm.OutputDevices[0].IsMuted = true;

        Assert.True(raised);
        Assert.Equal("Speakers · " + Strings.Get("Flyout_MutedShort"), _vm.PlaybackSection.Summary);
    }

    // ---- Microphone

    [Fact]
    public void Hotkey_mutes_the_microphone_and_the_second_press_turns_it_back_on()
    {
        Start(Mic("m", isDefault: true), Mic("other"));

        Assert.Equal("m", _vm.ToggleMicrophoneMute());
        Assert.True(_vm.IsMicrophoneMuted);
        Assert.False(Input("other").IsMuted);
        Assert.Contains(Strings.Get("MiniBar_MicMuted"), _vm.BuildTooltip(), StringComparison.Ordinal);

        _vm.ToggleMicrophoneMute();
        Assert.False(_vm.IsMicrophoneMuted);
    }

    [Fact]
    public void Microphone_for_calls_is_muted_too()
    {
        Start(Mic("m", isDefault: true), Mic("headset", communications: true));
        Input("m").IsMuted = true;
        Assert.False(_vm.IsMicrophoneMuted);

        _vm.ToggleMicrophoneMute();

        Assert.True(Input("headset").IsMuted);
        Assert.True(Input("m").IsMuted);
        Assert.True(_vm.IsMicrophoneMuted);
    }

    [Fact]
    public void Refused_mute_is_reported_not_announced()
    {
        Start(Mic("m", isDefault: true));
        _audio.ThrowOnSetMute = new UnauthorizedAccessException("no");

        Assert.Null(_vm.ToggleMicrophoneMute());
        Assert.False(_vm.IsMicrophoneMuted);
        Assert.NotNull(_vm.Notice);
    }

    [Fact]
    public void Without_a_microphone_the_hotkey_says_so()
    {
        Start(Devices.Out("a", "Speakers", isDefault: true));
        Assert.Null(_vm.ToggleMicrophoneMute());
        Assert.Equal(Strings.Get("MiniBar_NoMic"), _vm.Notice);
        Assert.False(_vm.IsMicrophoneMuted);
    }

    [Fact]
    public void Microphone_hotkey_is_off_at_first_and_does_not_touch_the_others()
    {
        IReadOnlyDictionary<HotkeyAction, string?> applied = new Dictionary<HotkeyAction, string?>();
        var settings = new SettingsViewModel(_settings, new FakeStartup(), map =>
        {
            applied = map;
            return new Dictionary<HotkeyAction, string>();
        });
        settings.ApplyStoredHotkeys();
        Assert.True(string.IsNullOrEmpty(applied[HotkeyAction.MuteMicrophone]));

        Assert.True(settings.SetHotkey(HotkeyAction.MuteMicrophone, "Win+Alt+M"));

        Assert.Equal("Alt+Win+M", Hotkey.TryParse(_settings.Current.MuteMicrophoneHotkey!, out var h, out _) ? h.ToString() : null);
        Assert.Equal(AppSettings.DefaultCycleOutputHotkey, _settings.Current.CycleOutputHotkey);
        Assert.Equal(AppSettings.DefaultOpenFlyoutHotkey, _settings.Current.OpenFlyoutHotkey);
    }

    // ---- Moving the slider of a muted device

    [Fact]
    public void Moving_the_slider_of_a_muted_output_turns_the_sound_on_but_never_a_microphone()
    {
        Start(Devices.Out("a", "Speakers", isDefault: true, volume: 0.4f), Mic("m", isDefault: true));
        var output = _vm.OutputDevices[0];
        output.IsMuted = true;
        Input("m").IsMuted = true;

        output.Volume = 50;
        Input("m").Volume = 90;

        Assert.False(output.IsMuted);
        Assert.True(Input("m").IsMuted);
    }

    [Fact]
    public void Volume_changed_outside_or_by_a_linked_slider_leaves_a_muted_device_muted()
    {
        Start(Devices.Out("a", "A", isDefault: true, volume: 0.4f), Devices.Out("b", "B", volume: 0.4f));
        _settings.Update(s => s.LinkOutputVolumes = true);
        var (a, b) = (_vm.OutputDevices[0], _vm.OutputDevices[1]);
        b.IsMuted = true;

        a.Volume = 60;
        Assert.Equal(60, b.Volume);
        Assert.True(b.IsMuted);
        b.ApplyVolume(0.2f, muted: true);
        Assert.True(b.IsMuted);
    }

    // ---- Wheel

    [Fact]
    public void Scrolling_goes_on_over_a_slider_until_a_pause()
    {
        var wheel = new WheelGesture();
        Assert.False(wheel.ScrollsOverSlider(1000, overSlider: false));
        Assert.True(wheel.ScrollsOverSlider(1200, overSlider: true));
        Assert.True(wheel.ScrollsOverSlider(1600, overSlider: true));
        Assert.False(wheel.ScrollsOverSlider(2200, overSlider: true)); // a new movement, started on the slider
        Assert.False(wheel.ScrollsOverSlider(2300, overSlider: true));
    }

    // ---- Mini bar

    [Fact]
    public void Bar_at_the_left_edge_of_another_monitor()
    {
        var area = new PixelRect(-1920, 0, 0, 1040);
        Assert.Equal(new PixelPoint(-1920, 306), MiniBarPlacement.Compute(area, 75, 428, 0.5, leftEdge: true));
        Assert.False(MiniBarPlacement.IsMisplaced(new PixelRect(-1920, 306, -1845, 734), area, 0.5, leftEdge: true));
        Assert.True(MiniBarPlacement.IsMisplaced(new PixelRect(-1920, 306, -1845, 734), area, 0.5));
    }

    [Fact]
    public void Disconnected_monitor_falls_back_to_the_main_one_but_stays_chosen()
    {
        List<DisplayInfo> displays = [new("ID-1", 1, new PixelRect(0, 0, 1920, 1080), true), new("ID-2", 2, new PixelRect(1920, 0, 4480, 1440), false)];
        var settings = new SettingsViewModel(_settings, new FakeStartup(), _ => new Dictionary<HotkeyAction, string>()) { Displays = () => displays };
        Assert.Equal(3, settings.MonitorOptions.Count);
        settings.MiniBarMonitor = "ID-2";
        Assert.Equal(2, DisplayPicker.Find(displays, "id-2")?.Number);

        displays.RemoveAt(1);

        Assert.Null(DisplayPicker.Find(displays, _settings.Current.MiniBarMonitor));
        Assert.Equal("ID-2", settings.MiniBarMonitor);
        Assert.Contains(settings.MonitorOptions, o => o.Value == "ID-2" && o.Label == Strings.Get("Monitor_Disconnected"));
        settings.MiniBarMonitor = null; // what a combo box sends while its list is replaced
        Assert.Equal("ID-2", _settings.Current.MiniBarMonitor);
    }

    [Fact]
    public void New_settings_survive_a_round_trip()
    {
        string path = Path.Combine(Path.GetTempPath(), "qp-" + Guid.NewGuid().ToString("N"), "settings.json");
        var settings = new AppSettings { MiniBarEdge = ScreenEdge.Left, MiniBarMonitor = "ID-2", MuteMicrophoneHotkey = "Win+Alt+M" };
        settings.CollapsedSections.Add("apps");
        new JsonSettingsStore(path).Save(settings.Clone());
        var loaded = new JsonSettingsStore(path).Load();
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);

        Assert.Equal((ScreenEdge.Left, "ID-2", "Win+Alt+M"), (loaded.MiniBarEdge, loaded.MiniBarMonitor, loaded.MuteMicrophoneHotkey));
        Assert.Equal(["apps"], loaded.CollapsedSections);
    }

    private AudioDeviceViewModel Input(string id) => _vm.InputDevices.Single(d => d.Id == id);

    private void Start(params AudioEndpointInfo[] endpoints)
    {
        _audio.Endpoints = endpoints;
        _vm.Start();
        _dispatcher.RunAll();
    }

    private static AudioEndpointInfo Mic(string id, bool isDefault = false, bool communications = false) =>
        Devices.Out(id, id, isDefault: isDefault) with { Flow = AudioFlow.Capture, IsDefaultCommunications = communications };
}
