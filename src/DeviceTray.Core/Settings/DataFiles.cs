using Kindtools.Common.Storage;

namespace DeviceTray.Core.Settings;

/// <summary>Quick Pair's files and folders (see <see cref="DataLocation"/>). Names are kept from Device Tray.</summary>
public static class DataFiles
{
    public const string OverrideVariable = "DEVICETRAY_DATA";
    public const string Settings = "settings.json";
    public const string Log = "devicetray.log";

    /// <summary>Settings in %APPDATA%\DeviceTray, log in %LOCALAPPDATA%\DeviceTray, unless portable or overridden.</summary>
    public static DataLocationOptions Options => new(
        OverrideVariable,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeviceTray"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeviceTray"));

    /// <summary>The per-user settings folder; a first portable start copies from it.</summary>
    public static string ProfileSettingsDirectory => Options.ProfileSettingsDirectory;
}
