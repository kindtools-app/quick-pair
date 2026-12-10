using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using Kindtools.Common.Interop;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

public sealed class AppsSectionTests : IDisposable
{
    private readonly SettingsManager _settings = new(new MemorySettingsStore(), new FakeTimeProvider());
    private readonly FakeLevelerActions _actions = new();
    private readonly AppsSectionViewModel _vm;

    public AppsSectionTests() => _vm = new AppsSectionViewModel(_settings, _actions);

    public void Dispose()
    {
        _vm.Dispose();
        _settings.Dispose();
    }

    private static LevelerApp App(string key, bool active = true, bool leveling = true, int gain = 0, bool muted = false, double volume = 0.5) =>
        new(key, Path.GetFileNameWithoutExtension(key), active, leveling, false, muted, volume, gain);

    [Fact]
    public void Shows_the_hint_until_the_leveler_connects()
    {
        Assert.True(_vm.IsVisible);
        Assert.True(_vm.ShowNotRunning);
        Assert.Empty(_vm.Apps);

        _vm.ApplyStatus(new LevelerStatus(true, "Speakers", [App("spotify.exe", gain: -4)]));
        Assert.False(_vm.ShowNotRunning);
        Assert.True(_vm.IsLevelingOn);
        var row = Assert.Single(_vm.Apps);
        Assert.Equal("−4 dB", row.StateText);
        Assert.True(row.IsAccent);
        Assert.Equal(50, row.Volume);

        _vm.ApplyStatus(null);
        Assert.True(_vm.ShowNotRunning);
        Assert.Empty(_vm.Apps);
    }

    [Fact]
    public void Rows_keep_the_leveler_order_when_apps_start_and_stop_playing()
    {
        // The reported bug: System sounds jumped to the top while a sound played, then dropped back to the bottom.
        _vm.ApplyStatus(new LevelerStatus(true, null, [App("game.exe"), App("quiet.exe", active: false), App("System sounds", active: false)]));
        Assert.Equal(["game.exe", "quiet.exe", "System sounds"], _vm.Apps.Select(a => a.Key));
        var rows = _vm.Apps.ToList();

        _vm.ApplyStatus(new LevelerStatus(true, null, [App("game.exe", gain: 3), App("quiet.exe", active: false), App("System sounds")]));
        Assert.Equal(rows, _vm.Apps);
        Assert.Equal("+3 dB", rows[0].StateText);
        Assert.True(rows[2].IsActive);
    }

    [Fact]
    public void Quick_pairs_own_row_is_hidden()
    {
        using var vm = new AppsSectionViewModel(_settings, _actions, @"C:\Program Files\WindowsApps\Kindtools.KindtoolsQuickPair_1.6.2.0_x64__abc\QuickPair.exe");
        vm.ApplyStatus(new LevelerStatus(true, null, [App(@"D:\Apps\QuickPair.exe"), App("spotify.exe")]));
        Assert.Equal(["spotify.exe"], vm.Apps.Select(a => a.Key));
    }

    [Fact]
    public void Playing_apps_win_the_places_when_there_are_too_many_but_keep_their_order()
    {
        var many = Enumerable.Range(0, 20).Select(i => App($"app{i:00}.exe", active: i is 3 or 18)).ToList();
        _vm.ApplyStatus(new LevelerStatus(true, null, many));
        var keys = _vm.Apps.Select(a => a.Key).ToList();
        Assert.Equal(AppsSectionViewModel.MaxRows, keys.Count);
        Assert.Contains("app18.exe", keys);
        Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
    }

    [Fact]
    public void State_texts_follow_mute_silence_and_the_master_switch()
    {
        _vm.ApplyStatus(new LevelerStatus(false, null, [App("a.exe", gain: -4), App("b.exe", muted: true), App("c.exe", active: false)]));
        Assert.False(_vm.IsLevelingOn);
        var byKey = _vm.Apps.ToDictionary(a => a.Key);
        Assert.False(byKey["a.exe"].IsLeveling);
        Assert.False(byKey["a.exe"].IsAccent);
        Assert.NotEqual("−4 dB", byKey["a.exe"].StateText);
        Assert.NotEqual(byKey["b.exe"].StateText, byKey["c.exe"].StateText);
    }

    [Fact]
    public void At_most_max_rows()
    {
        var many = Enumerable.Range(0, 30).Select(i => App($"app{i}.exe")).ToList();
        _vm.ApplyStatus(new LevelerStatus(true, null, many));
        Assert.Equal(AppsSectionViewModel.MaxRows, _vm.Apps.Count);
    }

    [Fact]
    public void Hide_turns_the_section_off_in_settings()
    {
        _vm.HideSectionCommand.Execute(null);
        Assert.False(_settings.Current.ShowAppsSection);
        Assert.False(_vm.IsVisible);
    }

    [Fact]
    public async Task Open_and_start_report_failures()
    {
        _actions.Works = false;
        await _vm.OpenLevelerCommand.ExecuteAsync();
        Assert.NotNull(_vm.Notice);
        Assert.Equal(1, _actions.ShowCalls);

        _actions.Works = true;
        _vm.StartLevelerCommand.Execute(null);
        Assert.Null(_vm.Notice);
        Assert.Equal(1, _actions.StartCalls);

        _actions.CanStart = false;
        Assert.False(_vm.StartLevelerCommand.CanExecute(null));
    }

    private sealed class FakeLevelerActions : ILevelerActions
    {
        public bool Works { get; set; } = true;

        public bool CanStart { get; set; } = true;

        public int StartCalls { get; private set; }

        public int ShowCalls { get; private set; }

        public bool Start()
        {
            StartCalls++;
            return Works;
        }

        public Task<bool> ShowAsync()
        {
            ShowCalls++;
            return Task.FromResult(Works);
        }

        public void OpenDownloadPage()
        {
        }
    }
}

public class LevelerLaunchTests
{
    [Theory]
    [InlineData(@"C:\Users\me\AppData\Local\Programs\VolumeLeveler\VolumeLeveler.exe", @"C:\Users\me\AppData\Local\Programs\VolumeLeveler\VolumeLeveler.exe")]
    [InlineData(@"C:\Program Files\WindowsApps\Kindtools.VolumeLeveler_1.0.1.0_x64__8wekyb3d8bbwe\VolumeLeveler.exe", @"shell:AppsFolder\Kindtools.VolumeLeveler_8wekyb3d8bbwe!VolumeLeveler")]
    [InlineData(@"C:\Tools\Other.exe", null)]
    [InlineData(@"\\server\share\VolumeLeveler.exe", null)]
    [InlineData(@"C:\x\..\VolumeLeveler.exe", null)]
    [InlineData(@"C:\Program Files\WindowsApps\Broken\VolumeLeveler.exe", null)]
    [InlineData(null, null)]
    public void Targets_from_the_verified_server_path(string? path, string? expected) =>
        Assert.Equal(expected, LevelerLaunch.FromServerPath(path));

    [Theory]
    [InlineData("\"D:\\Apps\\VolumeLeveler.exe\" --minimized", @"D:\Apps\VolumeLeveler.exe")]
    [InlineData(@"D:\Apps\VolumeLeveler.exe --minimized", @"D:\Apps\VolumeLeveler.exe")]
    [InlineData("\"D:\\Apps\\evil.exe\" --minimized", null)]
    [InlineData("", null)]
    public void Targets_from_the_run_value(string value, string? expected) =>
        Assert.Equal(expected, LevelerLaunch.FromRunValue(value));

    [Theory]
    [InlineData(@"shell:AppsFolder\Kindtools.VolumeLeveler_8wekyb3d8bbwe!VolumeLeveler", true)]
    [InlineData(@"shell:AppsFolder\Kindtools.VolumeLeveler_8wekyb3d8bbwe!Other", false)]
    [InlineData(@"https://example.com/VolumeLeveler.exe", false)]
    [InlineData(@"cmd.exe /c calc", false)]
    public void Only_leveler_targets_are_valid(string target, bool valid) =>
        Assert.Equal(valid, LevelerLaunch.IsValid(target));
}
