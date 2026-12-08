using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceTray.Core.Settings;

public interface ISettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);
}

/// <summary>
/// JSON settings file with atomic writes (temp file + replace) and recovery from a corrupt file
/// (the bad file is kept as settings.corrupt-*.json and defaults are used).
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

    private readonly object _gate = new();

    public JsonSettingsStore(string filePath)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }

    /// <summary>Last load problem (e.g. corrupt file), for display/logging.</summary>
    public string? LastError { get; private set; }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeviceTray", "settings.json");

    public AppSettings Load()
    {
        lock (_gate)
        {
            LastError = null;
            if (!File.Exists(FilePath))
            {
                return new AppSettings { IsFirstRun = true }.Normalize();
            }

            try
            {
                var json = File.ReadAllText(FilePath, Encoding.UTF8);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, Options)
                    ?? throw new JsonException("Settings file is empty.");
                return settings.Normalize();
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                LastError = $"Settings file was unreadable and has been reset ({ex.Message}).";
                TryQuarantine();
                return new AppSettings().Normalize();
            }
            catch (IOException ex)
            {
                LastError = $"Could not read settings: {ex.Message}";
                return new AppSettings().Normalize();
            }
            catch (UnauthorizedAccessException ex)
            {
                LastError = $"Could not read settings: {ex.Message}";
                return new AppSettings().Normalize();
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

            var json = JsonSerializer.Serialize(settings, Options);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, FilePath, overwrite: true);
        }
    }

    private void TryQuarantine()
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var target = Path.Combine(Path.GetDirectoryName(FilePath) ?? ".", $"settings.corrupt-{stamp}.json");
            File.Move(FilePath, target, overwrite: true);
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
