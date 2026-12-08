using System.Text.Json;
using DeviceTray.Core.Settings;

namespace DeviceTray.Core.Updates;

/// <summary>A newer release published on GitHub.</summary>
public sealed record UpdateInfo(Version Version, string PageUrl);

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Failed,
}

public sealed record UpdateCheckResult(UpdateCheckStatus Status, UpdateInfo? Update = null);

/// <summary>
/// Looks for a newer release of the exe / portable build, at most once per <see cref="Interval"/>.
/// The only request is an anonymous GET of the latest release from the GitHub API: no identifiers, no
/// analytics; GitHub sees the IP address and the User-Agent "DeviceTray/&lt;version&gt;". Nothing is downloaded or
/// installed: the user gets a notice with a link to the release page. Disabled in the Store build (the Store updates
/// the app) and when the user turns <see cref="AppSettings.CheckForUpdates"/> off.
/// </summary>
public sealed class UpdateChecker
{
    public const string Repository = "kindtools-app/device-tray";
    public const string LatestReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    public const string ReleasesPage = AppLinks.Releases;
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    private readonly Func<CancellationToken, Task<string?>> _fetchLatestJson;
    private readonly SettingsManager _settings;
    private readonly Version _currentVersion;
    private readonly TimeProvider _time;

    /// <param name="fetchLatestJson">Returns the body of <see cref="LatestReleaseApi"/>, or null when there is no release yet (404).</param>
    public UpdateChecker(Func<CancellationToken, Task<string?>> fetchLatestJson, SettingsManager settings, Version currentVersion, TimeProvider? time = null)
    {
        _fetchLatestJson = fetchLatestJson;
        _settings = settings;
        _currentVersion = Normalize(currentVersion);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The automatic check is due: enabled and the last one was long enough ago (or in the future: clock change).</summary>
    public bool IsDue()
    {
        if (!_settings.Current.CheckForUpdates)
        {
            return false;
        }

        var last = _settings.Current.LastUpdateCheck;
        var now = _time.GetUtcNow();
        return last is null || now - last.Value >= Interval || last.Value > now + TimeSpan.FromMinutes(5);
    }

    public Version CurrentVersion => _currentVersion;

    /// <summary>
    /// Asks GitHub for the latest release. <see cref="UpdateCheckStatus.UpdateAvailable"/> when it is newer than this
    /// build and, unless <paramref name="includeSkipped"/> (a manual check), not the version the user skipped.
    /// Network problems give <see cref="UpdateCheckStatus.Failed"/>; the automatic check doesn't bother the user with them.
    /// Settings are updated on the calling thread's behalf through <see cref="SettingsManager"/>, so call it from the UI thread.
    /// </summary>
    public async Task<UpdateCheckResult> CheckAsync(bool includeSkipped = false, CancellationToken cancellationToken = default)
    {
        string? json;
        try
        {
            json = await _fetchLatestJson(cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            _settings.Update(s => s.LastUpdateCheck = _time.GetUtcNow());
            return new UpdateCheckResult(UpdateCheckStatus.Failed);
        }

        _settings.Update(s => s.LastUpdateCheck = _time.GetUtcNow());
        var latest = json is null ? null : Parse(json);
        if (latest is null || latest.Version <= _currentVersion)
        {
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
        }

        if (!includeSkipped && string.Equals(_settings.Current.SkippedVersion, Format(latest.Version), StringComparison.Ordinal))
        {
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
        }

        return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, latest);
    }

    public void Skip(UpdateInfo update)
    {
        ArgumentNullException.ThrowIfNull(update);
        _settings.Update(s => s.SkippedVersion = Format(update.Version));
    }

    /// <summary>Reads tag_name / html_url of a GitHub release; drafts, pre-releases and odd tags are ignored.</summary>
    public static UpdateInfo? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || IsTrue(root, "draft")
                || IsTrue(root, "prerelease")
                || !root.TryGetProperty("tag_name", out var tag)
                || tag.ValueKind != JsonValueKind.String
                || !TryParseVersion(tag.GetString(), out var version))
            {
                return null;
            }

            string page = root.TryGetProperty("html_url", out var url) && url.ValueKind == JsonValueKind.String
                && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                && uri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase)
                    ? uri.AbsoluteUri
                    : ReleasesPage;
            return new UpdateInfo(version, page);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"v1.2", "1.2.3", "V1.2.3.0" → 1.2.3 (missing parts are 0, a 4th part is ignored).</summary>
    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        var trimmed = text?.Trim().TrimStart('v', 'V');
        if (string.IsNullOrEmpty(trimmed) || !Version.TryParse(trimmed.Contains('.', StringComparison.Ordinal) ? trimmed : trimmed + ".0", out var parsed))
        {
            return false;
        }

        version = Normalize(parsed);
        return true;
    }

    public static string Format(Version version) => Normalize(version).ToString(3);

    private static Version Normalize(Version v) => new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    private static bool IsTrue(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
