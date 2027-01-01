using System.Text.Json.Serialization;

namespace DeviceTray.Core.Settings;

public enum ThemeMode
{
    System,
    Light,
    Dark,
}

/// <summary>Screen edge the mini bar sits at.</summary>
public enum ScreenEdge
{
    Right,
    Left,
}

/// <summary>User settings persisted as JSON in settings.json (folder: see <see cref="DataLocation"/>).</summary>
public sealed class AppSettings
{
    public const int CurrentVersion = 1;
    public const string DefaultOpenFlyoutHotkey = "Win+Shift+B";
    public const string DefaultCycleOutputHotkey = "Win+Shift+O";

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Device or endpoint ids pinned to the top of their list.</summary>
    public HashSet<string> Favorites { get; set; } = NewSet();

    /// <summary>Device or endpoint ids not shown in the flyout.</summary>
    public HashSet<string> Hidden { get; set; } = NewSet();

    /// <summary>Custom display names keyed by device or endpoint id.</summary>
    public Dictionary<string, string> DisplayNames { get; set; } = NewMap();

    /// <summary>Output endpoint ids that become the default as soon as they appear (e.g. a headset connecting).</summary>
    public HashSet<string> AutoSwitchOutputs { get; set; } = NewSet();

    /// <summary>Empty or null disables the hotkey.</summary>
    public string? OpenFlyoutHotkey { get; set; } = DefaultOpenFlyoutHotkey;

    public string? CycleOutputHotkey { get; set; } = DefaultCycleOutputHotkey;

    /// <summary>Mutes and unmutes the microphone. Off until the user picks a combination.</summary>
    public string? MuteMicrophoneHotkey { get; set; } = string.Empty;

    /// <summary>Flyout sections the user folded (see <see cref="ViewModels.SectionViewModel"/>).</summary>
    public HashSet<string> CollapsedSections { get; set; } = NewSet();

    public ThemeMode Theme { get; set; } = ThemeMode.System;

    public bool ShowBattery { get; set; } = true;

    public bool ShowVolumeSliders { get; set; } = true;

    /// <summary>Show the Wi-Fi on/off switch at the top of the flyout (only when the PC has Wi-Fi).</summary>
    public bool ShowWifiToggle { get; set; } = true;

    /// <summary>Play the soft volume sound after the user changes the volume of the default playback device.</summary>
    public bool VolumeSound { get; set; } = true;

    /// <summary>Show the "Apps" section (Kindtools Volume Leveler's apps) in the flyout.</summary>
    public bool ShowAppsSection { get; set; } = true;

    /// <summary>
    /// How to start Volume Leveler again: its exe path or a "shell:AppsFolder\…" id, remembered from the last verified
    /// connection. Checked again before use.
    /// </summary>
    public string? LevelerLaunchTarget { get; set; }

    /// <summary>Moving one playback slider moves the other visible playback sliders by the same amount.</summary>
    public bool LinkOutputVolumes { get; set; }

    /// <summary>Same as <see cref="LinkOutputVolumes"/>, for recording devices.</summary>
    public bool LinkInputVolumes { get; set; }

    /// <summary>Show the mini bar at a screen edge.</summary>
    public bool ShowMiniBar { get; set; }

    /// <summary>Mini bar stays open instead of folding into a tab when the mouse leaves.</summary>
    public bool MiniBarPinned { get; set; }

    public ScreenEdge MiniBarEdge { get; set; } = ScreenEdge.Right;

    /// <summary>Id of the mini bar's monitor (<see cref="Layout.DisplayInfo.Id"/>). Empty = the main one, also used while the
    /// chosen monitor is disconnected.</summary>
    public string MiniBarMonitor { get; set; } = string.Empty;

    /// <summary>Vertical position of the mini bar: 0 = top of the work area, 1 = bottom.</summary>
    public double MiniBarPosition { get; set; } = 0.5;

    /// <summary>Show a small on-screen notice after a hotkey switched the output device or muted the microphone.</summary>
    public bool ShowCycleNotification { get; set; } = true;

    /// <summary>UI language code ("en", "pl", …). Empty follows the Windows display language.</summary>
    public string Language { get; set; } = string.Empty;

    /// <summary>Look for a newer version on GitHub about once a day (exe / portable build only).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>When the last update check finished (successfully or not), so restarts don't check again.</summary>
    public DateTimeOffset? LastUpdateCheck { get; set; }

    /// <summary>A newer version the user chose to skip; no notice is shown for it again.</summary>
    public string? SkippedVersion { get; set; }

    [JsonIgnore]
    public bool IsFirstRun { get; set; }

    /// <summary>Re-creates collections with case-insensitive comparers and drops junk (JSON gives default comparers / nulls).</summary>
    public AppSettings Normalize()
    {
        Favorites = Clean(Favorites);
        Hidden = Clean(Hidden);
        AutoSwitchOutputs = Clean(AutoSwitchOutputs);
        CollapsedSections = Clean(CollapsedSections);
        MiniBarMonitor = MiniBarMonitor?.Trim() ?? string.Empty;
        var names = NewMap();
        foreach (var (key, value) in DisplayNames ?? [])
        {
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
            {
                names[key] = value.Trim();
            }
        }

        DisplayNames = names;
        Language = Language?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!string.IsNullOrEmpty(Language) && !Localization.Strings.SupportedLanguages.Contains(Language))
        {
            Language = string.Empty;
        }

        if (!Enum.IsDefined(Theme))
        {
            Theme = ThemeMode.System;
        }

        if (!Enum.IsDefined(MiniBarEdge))
        {
            MiniBarEdge = ScreenEdge.Right;
        }

        MiniBarPosition = double.IsFinite(MiniBarPosition) ? Math.Clamp(MiniBarPosition, 0, 1) : 0.5;
        Version = CurrentVersion;
        return this;
    }

    public AppSettings Clone() => new AppSettings
    {
        Version = Version,
        Favorites = NewSet(Favorites),
        Hidden = NewSet(Hidden),
        DisplayNames = new Dictionary<string, string>(DisplayNames, StringComparer.OrdinalIgnoreCase),
        AutoSwitchOutputs = NewSet(AutoSwitchOutputs),
        OpenFlyoutHotkey = OpenFlyoutHotkey,
        CycleOutputHotkey = CycleOutputHotkey,
        MuteMicrophoneHotkey = MuteMicrophoneHotkey,
        CollapsedSections = NewSet(CollapsedSections),
        Theme = Theme,
        ShowBattery = ShowBattery,
        ShowVolumeSliders = ShowVolumeSliders,
        ShowWifiToggle = ShowWifiToggle,
        VolumeSound = VolumeSound,
        ShowAppsSection = ShowAppsSection,
        LevelerLaunchTarget = LevelerLaunchTarget,
        LinkOutputVolumes = LinkOutputVolumes,
        LinkInputVolumes = LinkInputVolumes,
        ShowMiniBar = ShowMiniBar,
        MiniBarPinned = MiniBarPinned,
        MiniBarEdge = MiniBarEdge,
        MiniBarMonitor = MiniBarMonitor,
        MiniBarPosition = MiniBarPosition,
        ShowCycleNotification = ShowCycleNotification,
        Language = Language,
        CheckForUpdates = CheckForUpdates,
        LastUpdateCheck = LastUpdateCheck,
        SkippedVersion = SkippedVersion,
        IsFirstRun = IsFirstRun,
    };

    private static HashSet<string> NewSet(IEnumerable<string>? items = null) =>
        new(items ?? [], StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> NewMap() => new(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> Clean(HashSet<string>? set) =>
        NewSet((set ?? []).Where(s => !string.IsNullOrWhiteSpace(s)));
}
