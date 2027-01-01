using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using DeviceTray.Core;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Settings;
using Kindtools.Common;
using Kindtools.Common.Updates;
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

    /// <summary>The resx files are generated from tools/strings: a text missing there would vanish with the next run.</summary>
    [Fact]
    public void The_translation_table_has_every_text()
    {
        string table = File.ReadAllText(Path.Combine(FindSourceRoot(), "..", "tools", "strings", "strings_table.py"));
        var keys = System.Text.RegularExpressions.Regex.Matches(table, "^\"(\\w+)\": \\(", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).ToHashSet();

        Assert.Empty(Entries(CultureInfo.InvariantCulture).Keys.Except(keys));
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
        AppLinks.RepositoryName,
        _ =>
        {
            _requests++;
            return _throw is { } ex ? Task.FromException<string?>(ex) : Task.FromResult(_json);
        },
        new SettingsUpdateState(_settings),
        Version.Parse(version),
        _time);

    private static string Release(string tag, bool prerelease = false, string url = "https://github.com/kindtools-app/quick-pair/releases/tag/v1.2.0") =>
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
        Assert.Equal("https://github.com/kindtools-app/quick-pair/releases/tag/v1.2.0", result.Update.PageUrl);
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
        Assert.Equal(AppLinks.Releases, (await Checker().CheckAsync()).Update!.PageUrl);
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

    private const string WithAssets = """
        {"tag_name":"v1.2.0","html_url":"https://github.com/kindtools-app/quick-pair/releases/tag/v1.2.0","assets":[
         {"name":"QuickPair.exe","browser_download_url":"https://github.com/kindtools-app/quick-pair/releases/download/v1.2.0/QuickPair.exe","size":100},
         {"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/kindtools-app/quick-pair/releases/download/v1.2.0/SHA256SUMS.txt","size":90}]}
        """;

    private UpdateChecker InstallableChecker() => new(
        AppLinks.RepositoryName, _ => Task.FromResult<string?>(WithAssets), new SettingsUpdateState(_settings), new Version(1, 1, 0), _time, "QuickPair.exe");

    [Fact]
    public async Task Install_and_restart_downloads_with_progress()
    {
        UpdateInfo? installed = null;
        var about = new AboutViewModel(new Version(1, 1, 0), AppEdition.Portable, InstallableChecker(), install: (update, progress, _) =>
        {
            installed = update;
            progress.Report(0.5);
            return Task.FromResult(UpdateInstallResult.Ok);
        });
        Assert.False(about.CanInstall);

        await about.CheckCommand.ExecuteAsync();
        Assert.True(about.CanInstall);
        Assert.True(about.InstallCommand.CanExecute(null));

        await about.InstallCommand.ExecuteAsync();
        Assert.Equal(new Version(1, 2, 0), installed!.Version);
        Assert.True(about.IsInstalling); // the app restarts; the window stays at "Downloading…/Installing…"
        Assert.False(about.CanInstall);
        Assert.False(about.InstallFailed);
    }

    [Theory]
    [InlineData(UpdateInstallError.FolderNotWritable, "About_InstallErrorFolder")]
    [InlineData(UpdateInstallError.Verification, "About_InstallErrorVerify")]
    [InlineData(UpdateInstallError.Download, "About_InstallErrorDownload")]
    [InlineData(UpdateInstallError.Apply, "About_InstallErrorOther")]
    public async Task Failed_install_explains_and_keeps_the_release_page(UpdateInstallError error, string key)
    {
        var about = new AboutViewModel(new Version(1, 1, 0), AppEdition.Standard, InstallableChecker(), install: (_, _, _) =>
            Task.FromResult(new UpdateInstallResult(error, "detail")));
        await about.CheckCommand.ExecuteAsync();

        await about.InstallCommand.ExecuteAsync();

        Assert.False(about.IsInstalling);
        Assert.True(about.InstallFailed);
        Assert.True(about.HasUpdate); // "Open release page" stays
        Assert.Equal(Strings.Get(key), about.UpdateStatus);
        Assert.True(about.CanInstall); // the user may try again
    }

    [Fact]
    public async Task Release_without_an_exe_offers_only_the_page()
    {
        _json = Release("v1.2.0");
        var about = new AboutViewModel(new Version(1, 1, 0), AppEdition.Portable, Checker(), install: (_, _, _) => Task.FromResult(UpdateInstallResult.Ok));
        await about.CheckCommand.ExecuteAsync();
        Assert.True(about.HasUpdate);
        Assert.False(about.CanInstall);
    }

    [Fact]
    public async Task Store_build_never_installs()
    {
        var about = new AboutViewModel(new Version(1, 1, 0), AppEdition.Store, InstallableChecker(), install: (_, _, _) => throw new InvalidOperationException("must not run"));
        await about.CheckCommand.ExecuteAsync();
        Assert.False(about.CanInstall);
        Assert.False(about.InstallCommand.CanExecute(null));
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
