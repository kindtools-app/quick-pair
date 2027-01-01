using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DeviceTray.Core.Settings;

public interface ISettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);
}

/// <summary>
/// JSON settings file with atomic writes (temp file + replace). One unreadable value (e.g. from a newer version) costs only
/// that value; a damaged file is kept as settings.corrupt-*.json and the last good copy (settings.json.bak) is used.
/// A file that another program holds open is never overwritten with defaults.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private const int ReadAttempts = 20;

    private readonly object _gate = new();

    /// <summary>Set while the user's file could not be read: what the session started from. Saving then writes only the
    /// differences into the file instead of replacing it with defaults.</summary>
    private JsonObject? _unreadBaseline;

    public JsonSettingsStore(string filePath)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }

    /// <summary>Pause between the attempts to read a file another program holds open.</summary>
    public TimeSpan ReadRetryDelay { get; init; } = TimeSpan.FromMilliseconds(100);

    private string BackupPath => FilePath + ".bak";

    /// <summary>Last load problem (e.g. corrupt file), for display/logging.</summary>
    public string? LastError { get; private set; }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeviceTray", "settings.json");

    public AppSettings Load()
    {
        lock (_gate)
        {
            LastError = null;
            _unreadBaseline = null;
            if (!File.Exists(FilePath))
            {
                return new AppSettings { IsFirstRun = true }.Normalize();
            }

            try
            {
                var settings = Parse(ReadPatiently(), out var skipped);
                if (skipped.Count > 0)
                {
                    LastError = $"Some settings were unreadable and have been reset: {string.Join(", ", skipped)}.";
                    TryQuarantine(keepOriginal: true);
                }

                return settings;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                TryQuarantine(keepOriginal: false);
                if (TryLoadBackup() is { } backup)
                {
                    LastError = $"Settings file was unreadable; the last good copy is used ({ex.Message}).";
                    return backup;
                }

                LastError = $"Settings file was unreadable and has been reset ({ex.Message}).";
                return new AppSettings().Normalize();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastError = $"Could not read settings: {ex.Message}";
                var defaults = new AppSettings().Normalize();
                _unreadBaseline = ToJson(defaults);
                return defaults;
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = _unreadBaseline is null ? JsonSerializer.Serialize(settings, Options) : MergeIntoUnreadFile(settings);
            var temp = FilePath + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json));
                stream.Flush(flushToDisk: true); // a power cut right after the rename must not leave an empty file
            }

            File.Move(temp, FilePath, overwrite: true);
            TryBackup();
        }
    }

    /// <summary>Virus scanners and backup programs hold the file for a moment, often right after sign-in.</summary>
    private string ReadPatiently()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllText(FilePath, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < ReadAttempts)
            {
                Thread.Sleep(ReadRetryDelay);
            }
        }
    }

    private static AppSettings Parse(string json, out List<string> skipped)
    {
        skipped = [];
        try
        {
            return (JsonSerializer.Deserialize<AppSettings>(json, Options) ?? throw new JsonException("Settings file is empty.")).Normalize();
        }
        catch (JsonException)
        {
            // Valid JSON with a value we don't understand: leave out just that value.
            var values = ParseObject(json);
            foreach (var name in values.Select(p => p.Key).ToList())
            {
                try
                {
                    new JsonObject { [name] = values[name]?.DeepClone() }.Deserialize<AppSettings>(Options);
                }
                catch (JsonException)
                {
                    values.Remove(name);
                    skipped.Add(name);
                }
            }

            return values.Deserialize<AppSettings>(Options)!.Normalize();
        }
    }

    private static JsonObject ParseObject(string json) =>
        JsonNode.Parse(
            json,
            new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
        ?? throw new JsonException("Settings file is not an object.");

    private static JsonObject ToJson(AppSettings settings) => JsonSerializer.SerializeToNode(settings, Options)!.AsObject();

    /// <summary>What changed since the start goes into the user's file, everything else in it stays. Throws while the file is still busy.</summary>
    private string MergeIntoUnreadFile(AppSettings settings)
    {
        var current = ToJson(settings);
        if (!File.Exists(FilePath))
        {
            return current.ToJsonString(Options);
        }

        JsonObject file;
        try
        {
            file = ToJson(Parse(File.ReadAllText(FilePath, Encoding.UTF8), out _));
        }
        catch (JsonException)
        {
            TryQuarantine(keepOriginal: false);
            return current.ToJsonString(Options);
        }

        foreach (var (name, value) in current)
        {
            if (!JsonNode.DeepEquals(value, _unreadBaseline![name]))
            {
                file[name] = value?.DeepClone();
            }
        }

        return file.ToJsonString(Options);
    }

    private AppSettings? TryLoadBackup()
    {
        try
        {
            return File.Exists(BackupPath) ? Parse(File.ReadAllText(BackupPath, Encoding.UTF8), out _) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Only files we have just written ourselves are copied, so the copy is always a good one.</summary>
    private void TryBackup()
    {
        try
        {
            File.Copy(FilePath, BackupPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The settings themselves are saved; the copy is written again next time.
        }
    }

    private void TryQuarantine(bool keepOriginal)
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var target = Path.Combine(Path.GetDirectoryName(FilePath) ?? ".", $"settings.corrupt-{stamp}.json");
            if (keepOriginal)
            {
                File.Copy(FilePath, target, overwrite: true);
            }
            else
            {
                File.Move(FilePath, target, overwrite: true);
            }
        }
        catch (IOException)
        {
            // Best effort: the next save overwrites the bad file anyway.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
