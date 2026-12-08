using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Settings;
using DeviceTray.Core.Updates;
using DeviceTray.Core.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

/// <summary>Temp folders next to the test binaries (on the project drive, not on C:).</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "test-tmp", "Zażółć ąę " + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public sealed class DataLocationTests : IDisposable
{
    private readonly TempDir _tmp = new();

    private string Exe => Path.Combine(_tmp.Path, "app");

    private string Legacy => Path.Combine(_tmp.Path, "roaming", "DeviceTray");

    private string LegacyLog => Path.Combine(_tmp.Path, "local", "DeviceTray");

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Writable_exe_folder_is_portable_with_Data_next_to_the_exe()
    {
        Directory.CreateDirectory(Exe);

        var location = DataLocation.Resolve(null, Exe, isPackaged: false, Legacy, LegacyLog, DataLocation.CanWrite);

        Assert.True(location.IsPortable);
        Assert.Equal(Path.Combine(Exe, "Data"), location.SettingsDirectory);
        Assert.Equal(location.SettingsDirectory, location.LogDirectory);
        Assert.Equal(Path.Combine(Exe, "Data", "settings.json"), location.SettingsFile);
    }

    [Fact]
    public void Read_only_exe_folder_falls_back_to_the_profile()
    {
        var location = DataLocation.Resolve(null, Exe, isPackaged: false, Legacy, LegacyLog, _ => false);

        Assert.False(location.IsPortable);
        Assert.Equal(Legacy, location.SettingsDirectory);
        Assert.Equal(LegacyLog, location.LogDirectory);
    }

    [Fact]
    public void Existing_Data_folder_decides_by_its_own_writability()
    {
        var data = Path.Combine(Exe, "Data");
        Directory.CreateDirectory(data);

        var location = DataLocation.Resolve(null, Exe, isPackaged: false, Legacy, LegacyLog, dir => dir == data);

        Assert.True(location.IsPortable);
    }

    [Fact]
    public void Store_build_never_uses_the_install_folder()
    {
        Directory.CreateDirectory(Exe);

        var location = DataLocation.Resolve(null, Exe, isPackaged: true, Legacy, LegacyLog, _ => true);

        Assert.False(location.IsPortable);
        Assert.Equal(Legacy, location.SettingsDirectory);
    }

    [Fact]
    public void Override_variable_wins()
    {
        var custom = Path.Combine(_tmp.Path, "profile");

        var location = DataLocation.Resolve(custom, Exe, isPackaged: false, Legacy, LegacyLog, _ => true);

        Assert.Equal(custom, location.SettingsDirectory);
        Assert.Equal(custom, location.LogDirectory);
    }

    [Fact]
    public void First_portable_start_copies_old_settings_and_never_overwrites()
    {
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "{\"Theme\":\"Dark\"}");
        Directory.CreateDirectory(Exe);
        var location = DataLocation.Resolve(null, Exe, isPackaged: false, Legacy, LegacyLog, DataLocation.CanWrite);

        Assert.True(location.MigrateFrom(Legacy));
        Assert.Equal(Dark(), new JsonSettingsStore(location.SettingsFile).Load().Theme);
        Assert.True(File.Exists(Path.Combine(Legacy, "settings.json"))); // old file left alone

        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "{\"Theme\":\"Light\"}");
        Assert.False(location.MigrateFrom(Legacy));
        Assert.Equal(Dark(), new JsonSettingsStore(location.SettingsFile).Load().Theme);

        static ThemeMode Dark() => ThemeMode.Dark;
    }

    [Fact]
    public void Non_portable_location_does_not_migrate()
    {
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "{}");
        var location = DataLocation.Resolve(null, Exe, isPackaged: false, Legacy, LegacyLog, _ => false);

        Assert.False(location.MigrateFrom(Legacy));
    }
}

public sealed class LocalizationTests
{
    private static readonly ResourceManager Resources = new("DeviceTray.Core.Localization.Strings", typeof(Strings).Assembly);

    [Theory]
    [InlineData("", "pl-PL", "pl")]
    [InlineData("", "de-AT", "de")]
    [InlineData("", "pt-BR", "en")]
    [InlineData("", "en-GB", "en")]
    [InlineData("fr", "pl-PL", "fr")]
    [InlineData("IT", "en-US", "it")]
    [InlineData("xx", "es-MX", "es")]
    public void Resolve_picks_setting_then_windows_language_then_english(string setting, string system, string expected)
    {
        Assert.Equal(expected, Strings.Resolve(setting, CultureInfo.GetCultureInfo(system)).TwoLetterISOLanguageName);
    }

    [Fact]
    public void Every_language_has_every_key_with_the_same_placeholders()
    {
        var neutral = Entries(CultureInfo.InvariantCulture);
        Assert.True(neutral.Count > 100);
        var placeholder = new Regex(@"\{\d+\}");
        foreach (var language in Strings.SupportedLanguages.Where(l => l != "en"))
        {
            var translated = Resources.GetResourceSet(CultureInfo.GetCultureInfo(language), createIfNotExists: true, tryParents: false);
            Assert.NotNull(translated);
            foreach (var (key, english) in neutral)
            {
                var text = translated!.GetString(key);
                Assert.False(string.IsNullOrWhiteSpace(text), $"{language}: missing {key}");
                Assert.Equal(
                    placeholder.Matches(english).Select(m => m.Value).Order(),
                    placeholder.Matches(text!).Select(m => m.Value).Order());
            }
        }
    }

    [Fact]
    public void Every_key_used_in_code_and_xaml_exists()
    {
        var neutral = Entries(CultureInfo.InvariantCulture);
        var src = FindSourceRoot();
        var used = new Regex(@"Strings\.(?:Get|Format)\(""(\w+)""|svc:Tr (\w+)|""(Audio_Error\w+)""|""(About_(?:License|Privacy))""");
        var missing = Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => used.Matches(File.ReadAllText(f)))
            .Select(m => m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value)
            .Distinct()
            .Where(key => !neutral.ContainsKey(key))
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Translations_are_found_for_each_language()
    {
        // Strings.Culture is global; tests run in parallel, so read the resources directly instead of switching it.
        Assert.Equal("Połączono", Resources.GetString("Bt_Connected", CultureInfo.GetCultureInfo("pl")));
        Assert.Equal("Verbunden", Resources.GetString("Bt_Connected", CultureInfo.GetCultureInfo("de")));
        Assert.Equal("Connected", Resources.GetString("Bt_Connected", CultureInfo.GetCultureInfo("en")));
    }

    private static Dictionary<string, string> Entries(CultureInfo culture)
    {
        var set = Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!;
        return set.Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    private static string FindSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "DeviceTray.Core")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("src"), "src");
    }
}

public sealed class UpdateCheckerTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
    private readonly SettingsManager _settings;
    private string? _json;
    private Exception? _throw;
    private int _requests;

    public UpdateCheckerTests()
    {
        _settings = new SettingsManager(new MemorySettingsStore(), _time);
    }

    private UpdateChecker Checker(string version = "1.1.0") => new(
        _ =>
        {
            _requests++;
            return _throw is { } ex ? Task.FromException<string?>(ex) : Task.FromResult(_json);
        },
        _settings,
        Version.Parse(version),
        _time);

    private static string Release(string tag, bool prerelease = false, string url = "https://github.com/kindtools-app/device-tray/releases/tag/v1.2.0") =>
        $$"""{"tag_name":"{{tag}}","prerelease":{{(prerelease ? "true" : "false")}},"draft":false,"html_url":"{{url}}"}""";

    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("V2", "2.0.0")]
    [InlineData("1.2.3.4", "1.2.3")]
    public void Parses_version_tags(string tag, string expected)
    {
        Assert.True(UpdateChecker.TryParseVersion(tag, out var version));
        Assert.Equal(expected, UpdateChecker.Format(version));
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData(null)]
    public void Rejects_odd_tags(string? tag) => Assert.False(UpdateChecker.TryParseVersion(tag, out _));

    [Fact]
    public async Task Newer_release_is_reported_with_its_page()
    {
        _json = Release("v1.2.0");

        var result = await Checker().CheckAsync();

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(new Version(1, 2, 0), result.Update!.Version);
        Assert.Equal("https://github.com/kindtools-app/device-tray/releases/tag/v1.2.0", result.Update.PageUrl);
    }

    [Theory]
    [InlineData("v1.1.0")]
    [InlineData("v1.0.9")]
    public async Task Same_or_older_release_is_up_to_date(string tag)
    {
        _json = Release(tag);

        var result = await Checker().CheckAsync();

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
    }

    [Fact]
    public async Task Prerelease_no_release_and_foreign_links_are_handled()
    {
        _json = Release("v9.0.0", prerelease: true);
        Assert.Equal(UpdateCheckStatus.UpToDate, (await Checker().CheckAsync()).Status);

        _json = null; // 404: nothing published yet
        Assert.Equal(UpdateCheckStatus.UpToDate, (await Checker().CheckAsync()).Status);

        _json = Release("v1.5.0", url: "https://evil.example/download.exe");
        Assert.Equal(UpdateChecker.ReleasesPage, (await Checker().CheckAsync()).Update!.PageUrl);
    }

    [Fact]
    public async Task Network_failure_is_reported_and_still_counts_as_a_check()
    {
        _throw = new HttpRequestException("offline");
        var checker = Checker();

        var result = await checker.CheckAsync();

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Equal(_time.GetUtcNow(), _settings.Current.LastUpdateCheck);
        Assert.False(checker.IsDue());
    }

    [Fact]
    public async Task Checks_at_most_once_a_day_and_not_when_disabled()
    {
        _json = Release("v1.1.0");
        var checker = Checker();
        Assert.True(checker.IsDue());

        await checker.CheckAsync();
        Assert.False(checker.IsDue());

        _time.Advance(TimeSpan.FromHours(23));
        Assert.False(checker.IsDue());
        _time.Advance(TimeSpan.FromHours(1));
        Assert.True(checker.IsDue());

        _settings.Update(s => s.CheckForUpdates = false);
        Assert.False(checker.IsDue());
    }

    [Fact]
    public async Task Skipped_version_is_quiet_until_a_newer_one_or_a_manual_check()
    {
        _json = Release("v1.2.0");
        var checker = Checker();
        var first = await checker.CheckAsync();
        checker.Skip(first.Update!);

        Assert.Equal(UpdateCheckStatus.UpToDate, (await checker.CheckAsync()).Status);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, (await checker.CheckAsync(includeSkipped: true)).Status);

        _json = Release("v1.3.0");
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, (await checker.CheckAsync()).Status);
    }

    [Fact]
    public async Task About_window_checks_on_demand_and_skips()
    {
        _json = Release("v1.2.0");
        var about = new AboutViewModel(new Version(1, 1, 0), AppEdition.Portable, Checker());
        Assert.True(about.CanCheckForUpdates);

        await about.CheckCommand.ExecuteAsync();

        Assert.True(about.HasUpdate);
        Assert.Contains("1.2.0", about.UpdateStatus, StringComparison.Ordinal);
        about.SkipCommand.Execute(null);
        Assert.False(about.HasUpdate);
        Assert.Equal("1.2.0", _settings.Current.SkippedVersion);
        Assert.Equal(1, _requests);
    }

    [Fact]
    public void Store_about_window_has_no_update_check()
    {
        var about = new AboutViewModel(new Version(1, 1, 0), AppEdition.Store, updates: null);

        Assert.False(about.CanCheckForUpdates);
        Assert.False(about.CheckCommand.CanExecute(null));
    }
}

public sealed class SettingsLanguageTests
{
    [Fact]
    public void Unknown_language_is_reset_to_windows_language()
    {
        var settings = new AppSettings { Language = " DE " }.Normalize();
        Assert.Equal("de", settings.Language);

        settings.Language = "klingon";
        Assert.Equal(string.Empty, settings.Normalize().Language);
    }

    [Fact]
    public void Language_and_update_settings_survive_a_save()
    {
        using var tmp = new TempDir();
        var store = new JsonSettingsStore(Path.Combine(tmp.Path, "settings.json"));
        var when = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        store.Save(new AppSettings { Language = "pl", CheckForUpdates = false, LastUpdateCheck = when, SkippedVersion = "1.2.0" });

        var loaded = store.Load();

        Assert.Equal("pl", loaded.Language);
        Assert.False(loaded.CheckForUpdates);
        Assert.Equal(when, loaded.LastUpdateCheck);
        Assert.Equal("1.2.0", loaded.SkippedVersion);
    }

    [Fact]
    public void Picking_a_language_saves_it_and_raises_the_event()
    {
        var settings = new SettingsManager(new MemorySettingsStore(), new FakeTimeProvider());
        var vm = new SettingsViewModel(settings, new FakeStartup(), _ => new Dictionary<DeviceTray.Core.Hotkeys.HotkeyAction, string>());
        int raised = 0;
        vm.LanguageChanged += (_, _) => raised++;

        vm.Language = "it";
        vm.Language = "it";

        Assert.Equal("it", settings.Current.Language);
        Assert.Equal(1, raised);
        Assert.Equal(7, vm.LanguageOptions.Count);
        Assert.Equal("Italiano", vm.LanguageOptions.Single(o => o.Value == "it").Label);
    }
}
