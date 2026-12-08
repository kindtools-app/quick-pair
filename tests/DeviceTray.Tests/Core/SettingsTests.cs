using System.Text;
using DeviceTray.Core.Settings;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

public sealed class JsonSettingsStoreTests : IDisposable
{
    // Unicode on purpose: Windows user profile folders often contain non-ASCII letters.
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DeviceTray.Tests", "Zażółć ąęść 测试 " + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_dir, "DeviceTray", "settings.json");

    [Fact]
    public void Missing_file_returns_defaults_marked_first_run()
    {
        var store = new JsonSettingsStore(FilePath);

        var settings = store.Load();

        Assert.True(settings.IsFirstRun);
        Assert.Equal(AppSettings.DefaultOpenFlyoutHotkey, settings.OpenFlyoutHotkey);
        Assert.Null(store.LastError);
    }

    [Fact]
    public void Round_trips_all_settings_through_a_unicode_path()
    {
        var store = new JsonSettingsStore(FilePath);
        var settings = new AppSettings
        {
            OpenFlyoutHotkey = "Ctrl+Win+F1",
            CycleOutputHotkey = string.Empty,
            Theme = ThemeMode.Light,
            ShowBattery = false,
            ShowVolumeSliders = false,
            ShowCycleNotification = false,
        }.Normalize();
        settings.Favorites.Add("Bluetooth#Bluetooth00:11-AA:BB");
        settings.Hidden.Add("{0.0.0.00000000}.{guid}");
        settings.AutoSwitchOutputs.Add("{0.0.0.00000000}.{headset}");
        settings.DisplayNames["dev"] = "Słuchawki Zosi 🎧";

        store.Save(settings);
        var loaded = store.Load();

        Assert.False(loaded.IsFirstRun);
        Assert.Equal("Ctrl+Win+F1", loaded.OpenFlyoutHotkey);
        Assert.Equal(string.Empty, loaded.CycleOutputHotkey);
        Assert.Equal(ThemeMode.Light, loaded.Theme);
        Assert.False(loaded.ShowBattery);
        Assert.False(loaded.ShowVolumeSliders);
        Assert.False(loaded.ShowCycleNotification);
        Assert.Contains("Bluetooth#Bluetooth00:11-AA:BB", loaded.Favorites);
        Assert.Contains("{0.0.0.00000000}.{guid}", loaded.Hidden);
        Assert.Contains("{0.0.0.00000000}.{headset}", loaded.AutoSwitchOutputs);
        Assert.Equal("Słuchawki Zosi 🎧", loaded.DisplayNames["dev"]);
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void Writes_utf8_without_bom()
    {
        var store = new JsonSettingsStore(FilePath);
        store.Save(new AppSettings().Normalize());

        var bytes = File.ReadAllBytes(FilePath);

        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }

    [Fact]
    public void Loaded_collections_are_case_insensitive()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, """{ "Favorites": ["ABC"], "DisplayNames": { "Key": "Name" } }""", Encoding.UTF8);

        var loaded = new JsonSettingsStore(FilePath).Load();

        Assert.Contains("abc", loaded.Favorites);
        Assert.Equal("Name", loaded.DisplayNames["KEY"]);
    }

    [Fact]
    public void Nulls_and_blank_entries_are_cleaned()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, """{ "Favorites": null, "Hidden": ["", " ", "x"], "DisplayNames": { "a": " ", "b": " trimmed " }, "Theme": 42 }""");

        var loaded = new JsonSettingsStore(FilePath).Load();

        Assert.Empty(loaded.Favorites);
        Assert.Equal(["x"], loaded.Hidden);
        Assert.False(loaded.DisplayNames.ContainsKey("a"));
        Assert.Equal("trimmed", loaded.DisplayNames["b"]);
        Assert.Equal(ThemeMode.System, loaded.Theme);
    }

    [Fact]
    public void Corrupt_file_is_quarantined_and_defaults_are_used()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{ this is not json");
        var store = new JsonSettingsStore(FilePath);

        var loaded = store.Load();

        Assert.NotNull(store.LastError);
        Assert.False(loaded.IsFirstRun);
        Assert.Equal(AppSettings.DefaultOpenFlyoutHotkey, loaded.OpenFlyoutHotkey);
        Assert.False(File.Exists(FilePath));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(FilePath)!, "settings.corrupt-*.json"));
    }

    [Fact]
    public void Accepts_comments_trailing_commas_and_enum_names()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{ // edited by hand\n \"theme\": \"Dark\", \"showBattery\": false, }");

        var loaded = new JsonSettingsStore(FilePath).Load();

        Assert.Equal(ThemeMode.Dark, loaded.Theme);
        Assert.False(loaded.ShowBattery);
    }

    [Fact]
    public void Default_path_is_under_roaming_appdata()
    {
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), JsonSettingsStore.DefaultPath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine("DeviceTray", "settings.json"), JsonSettingsStore.DefaultPath, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}

public sealed class SettingsManagerTests
{
    private readonly MemorySettingsStore _store = new();
    private readonly FakeTimeProvider _time = new();

    [Fact]
    public void Saves_once_after_the_debounce_delay()
    {
        var manager = new SettingsManager(_store, _time, TimeSpan.FromMilliseconds(500));

        manager.SetFavorite("a", true);
        manager.SetHidden("b", true);
        _time.Advance(TimeSpan.FromMilliseconds(499));
        Assert.Equal(0, _store.SaveCount);

        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(1, _store.SaveCount);
        Assert.Contains("a", _store.Stored.Favorites);
        Assert.Contains("b", _store.Stored.Hidden);
    }

    [Fact]
    public void Each_change_restarts_the_debounce()
    {
        var manager = new SettingsManager(_store, _time, TimeSpan.FromMilliseconds(500));
        manager.SetFavorite("a", true);
        _time.Advance(TimeSpan.FromMilliseconds(400));
        manager.SetFavorite("b", true);
        _time.Advance(TimeSpan.FromMilliseconds(400));

        Assert.Equal(0, _store.SaveCount);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, _store.SaveCount);
    }

    [Fact]
    public void Flush_writes_pending_changes_immediately_and_only_once()
    {
        var manager = new SettingsManager(_store, _time);
        manager.SetAutoSwitch("out", true);

        manager.Flush();
        manager.Flush();
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(1, _store.SaveCount);
        Assert.Contains("out", _store.Stored.AutoSwitchOutputs);
    }

    [Fact]
    public void Flush_without_changes_does_not_write()
    {
        new SettingsManager(_store, _time).Flush();

        Assert.Equal(0, _store.SaveCount);
    }

    [Fact]
    public void Failed_save_is_reported_and_retried_on_flush()
    {
        var manager = new SettingsManager(_store, _time);
        string? failure = null;
        manager.SaveFailed += (_, message) => failure = message;
        _store.ThrowOnSave = new IOException("disk full");

        manager.SetFavorite("a", true);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("disk full", failure);

        _store.ThrowOnSave = null;
        manager.Flush();
        Assert.Contains("a", _store.Stored.Favorites);
    }

    [Theory]
    [InlineData("  My buds  ", "My buds")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    [InlineData("Original", null)] // same as Windows name: no override stored
    public void Rename_trims_and_removes_overrides(string? input, string? expected)
    {
        var manager = new SettingsManager(_store, _time);
        manager.Rename("id", "Something else", "Original");

        manager.Rename("id", input, "Original");

        Assert.Equal(expected, manager.DisplayNameFor("id"));
    }

    [Fact]
    public void Rename_caps_length()
    {
        var manager = new SettingsManager(_store, _time);

        manager.Rename("id", new string('x', 200), "Original");

        Assert.Equal(64, manager.DisplayNameFor("id")!.Length);
    }

    [Fact]
    public void Changed_is_raised_for_every_update()
    {
        var manager = new SettingsManager(_store, _time);
        int changes = 0;
        manager.Changed += (_, _) => changes++;

        manager.SetFavorite("a", true);
        manager.SetFavorite("a", false);
        manager.Update(s => s.ShowBattery = false);

        Assert.Equal(3, changes);
        Assert.False(manager.IsFavorite("a"));
    }

    [Fact]
    public void Saved_snapshot_is_isolated_from_later_changes()
    {
        var manager = new SettingsManager(_store, _time, TimeSpan.Zero);
        manager.SetFavorite("a", true);
        _time.Advance(TimeSpan.FromMilliseconds(1));

        manager.Current.Favorites.Add("mutated-without-update");

        Assert.DoesNotContain("mutated-without-update", _store.Stored.Favorites);
    }
}
