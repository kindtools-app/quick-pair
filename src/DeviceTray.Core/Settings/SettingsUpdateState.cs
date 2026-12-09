using Kindtools.Common.Updates;

namespace DeviceTray.Core.Settings;

/// <summary>The update check's state, kept in <see cref="AppSettings"/> through <see cref="SettingsManager"/>.</summary>
public sealed class SettingsUpdateState(SettingsManager settings) : IUpdateCheckState
{
    public bool CheckForUpdates => settings.Current.CheckForUpdates;

    public DateTimeOffset? LastUpdateCheck => settings.Current.LastUpdateCheck;

    public string? SkippedVersion => settings.Current.SkippedVersion;

    public void MarkChecked(DateTimeOffset checkedAt) => settings.Update(s => s.LastUpdateCheck = checkedAt);

    public void Skip(string version) => settings.Update(s => s.SkippedVersion = version);
}
