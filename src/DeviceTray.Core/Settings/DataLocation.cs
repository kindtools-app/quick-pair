namespace DeviceTray.Core.Settings;

/// <summary>
/// Where Device Tray keeps its settings and log. Order:
/// <list type="number">
/// <item><c>DEVICETRAY_DATA</c> environment variable (a separate profile, e.g. for tests);</item>
/// <item>Store (MSIX) build: always the per-user folders (the install folder is read-only);</item>
/// <item>portable: the <c>Data</c> folder next to the exe, when files can be written there;</item>
/// <item>otherwise <c>%APPDATA%\DeviceTray</c> (settings) and <c>%LOCALAPPDATA%\DeviceTray</c> (log), e.g. for an exe in Program Files.</item>
/// </list>
/// </summary>
public sealed record DataLocation(string SettingsDirectory, string LogDirectory, bool IsPortable)
{
    public const string FolderName = "Data";
    public const string OverrideVariable = "DEVICETRAY_DATA";
    public const string SettingsFileName = "settings.json";

    public string SettingsFile => Path.Combine(SettingsDirectory, SettingsFileName);

    public static string LegacySettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeviceTray");

    public static string LegacyLogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeviceTray");

    /// <summary>Resolves the location for this process.</summary>
    public static DataLocation ForCurrentProcess(bool isPackaged) => Resolve(
        Environment.GetEnvironmentVariable(OverrideVariable),
        Path.GetDirectoryName(Environment.ProcessPath), // AppContext.BaseDirectory is unreliable in single-file
        isPackaged,
        LegacySettingsDirectory,
        LegacyLogDirectory,
        CanWrite);

    public static DataLocation Resolve(
        string? overrideDirectory,
        string? exeDirectory,
        bool isPackaged,
        string legacySettings,
        string legacyLog,
        Func<string, bool> canWrite)
    {
        ArgumentNullException.ThrowIfNull(canWrite);
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            var full = Path.GetFullPath(overrideDirectory);
            return new DataLocation(full, full, IsPortable: false);
        }

        if (!isPackaged && !string.IsNullOrEmpty(exeDirectory))
        {
            var portable = Path.Combine(exeDirectory, FolderName);
            if (Directory.Exists(portable) ? canWrite(portable) : canWrite(exeDirectory))
            {
                return new DataLocation(portable, portable, IsPortable: true);
            }
        }

        return new DataLocation(legacySettings, legacyLog, IsPortable: false);
    }

    /// <summary>A trial file can be created (and is removed again) in the folder.</summary>
    public static bool CanWrite(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, ".devicetray-write-test-" + Guid.NewGuid().ToString("N")[..8]);
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// First portable start: copies settings from the old per-user folder, so moving to the portable exe keeps
    /// favorites, names and hotkeys. Never overwrites or deletes anything. Returns true when a file was copied.
    /// </summary>
    public bool MigrateFrom(string legacySettingsDirectory)
    {
        if (!IsPortable || File.Exists(SettingsFile))
        {
            return false;
        }

        var legacyFile = Path.Combine(legacySettingsDirectory, SettingsFileName);
        if (!File.Exists(legacyFile))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.Copy(legacyFile, SettingsFile, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
