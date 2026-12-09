using System.Collections.ObjectModel;
using System.Globalization;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Mvvm;
using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;
using Kindtools.Common.Interop;

namespace DeviceTray.Core.ViewModels;

/// <summary>
/// The flyout's "Apps" section: what Kindtools Volume Leveler is doing, read-only. Shows the Leveler's apps while it
/// runs, a short hint with Start / Hide / Download links while it does not, and nothing when the user hid the section.
/// <see cref="ApplyStatus"/> must be called on the UI thread.
/// </summary>
public sealed class AppsSectionViewModel : ObservableObject, IDisposable
{
    /// <summary>More rows would push the device lists out of the flyout; the Leveler shows the rest.</summary>
    public const int MaxRows = 12;

    private readonly SettingsManager _settings;
    private readonly ILevelerActions _actions;
    private LevelerStatus? _status;
    private string? _notice;

    public AppsSectionViewModel(SettingsManager settings, ILevelerActions actions)
    {
        _settings = settings;
        _actions = actions;
        OpenLevelerCommand = new AsyncRelayCommand(OpenAsync);
        StartLevelerCommand = new RelayCommand(Start, () => _actions.CanStart);
        HideSectionCommand = new RelayCommand(() => _settings.Update(s => s.ShowAppsSection = false));
        DownloadCommand = new RelayCommand(_actions.OpenDownloadPage);
        _settings.Changed += OnSettingsChanged;
    }

    public ObservableCollection<LevelerAppViewModel> Apps { get; } = [];

    public AsyncRelayCommand OpenLevelerCommand { get; }

    public RelayCommand StartLevelerCommand { get; }

    public RelayCommand HideSectionCommand { get; }

    public RelayCommand DownloadCommand { get; }

    /// <summary>The whole section (header included).</summary>
    public bool IsVisible => _settings.Current.ShowAppsSection;

    public bool IsConnected => _status is not null;

    public bool ShowNotRunning => !IsConnected;

    public bool CanStart => _actions.CanStart;

    public bool ShowNoApps => IsConnected && Apps.Count == 0;

    public bool IsLevelingOn => _status?.LevelingEnabled == true;

    public string LevelingText => Strings.Get(IsLevelingOn ? "Apps_LevelingOn" : "Apps_LevelingOff");

    /// <summary>Short message after a failed start; null otherwise.</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    /// <summary>New status from the Leveler, or null when it went away.</summary>
    public void ApplyStatus(LevelerStatus? status)
    {
        bool wasConnected = IsConnected;
        _status = status;
        if (status is not null) Notice = null;
        var rows = (status?.Apps ?? [])
            .Select((app, index) => (app, index))
            .OrderBy(x => x.app.Active ? 0 : 1)
            .ThenBy(x => x.index)
            .Take(MaxRows)
            .Select(x => x.app)
            .ToList();
        Sync(rows, status?.LevelingEnabled == true);
        if (wasConnected != IsConnected)
        {
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(ShowNotRunning));
            OnPropertyChanged(nameof(CanStart));
            StartLevelerCommand.RaiseCanExecuteChanged();
        }

        OnPropertyChanged(nameof(ShowNoApps));
        OnPropertyChanged(nameof(IsLevelingOn));
        OnPropertyChanged(nameof(LevelingText));
    }

    /// <summary>Texts after a language change.</summary>
    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(LevelingText));
        foreach (var app in Apps) app.RefreshTexts();
    }

    public void Dispose() => _settings.Changed -= OnSettingsChanged;

    private void Sync(List<LevelerApp> rows, bool levelingOn)
    {
        // Same keys in the same order (the usual case: only values changed): update in place, no flicker.
        if (rows.Count == Apps.Count && rows.Select(r => r.Key).SequenceEqual(Apps.Select(a => a.Key), StringComparer.OrdinalIgnoreCase))
        {
            for (int i = 0; i < rows.Count; i++) Apps[i].Update(rows[i], levelingOn);
            return;
        }

        var existing = Apps.ToDictionary(a => a.Key, StringComparer.OrdinalIgnoreCase);
        Apps.Clear();
        foreach (var row in rows)
        {
            if (!existing.TryGetValue(row.Key, out var vm)) vm = new LevelerAppViewModel(row.Key, OpenLevelerCommand);
            vm.Update(row, levelingOn);
            Apps.Add(vm);
        }
    }

    private async Task OpenAsync()
    {
        if (!await _actions.ShowAsync().ConfigureAwait(true)) Notice = Strings.Get("Apps_StartFailed");
    }

    private void Start()
    {
        Notice = _actions.Start() ? null : Strings.Get("Apps_StartFailed");
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(CanStart));
        StartLevelerCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>One app in the "Apps" section.</summary>
public sealed class LevelerAppViewModel : ObservableObject
{
    private static readonly string[] TileColors = ["#1ED760", "#8C9EFF", "#FFD54F", "#90CAF9", "#F48FB1", "#80CBC4", "#FFAB91", "#CE93D8"];
    private LevelerApp? _app;
    private bool _levelingOn;

    public LevelerAppViewModel(string key, System.Windows.Input.ICommand openCommand)
    {
        Key = key;
        OpenCommand = openCommand;
        uint hash = 2166136261;
        foreach (char c in key.ToUpperInvariant()) hash = (hash ^ c) * 16777619;
        TileColor = TileColors[hash % (uint)TileColors.Length];
    }

    /// <summary>The Leveler's id of the app: usually the full path of its exe (used for the icon).</summary>
    public string Key { get; }

    public System.Windows.Input.ICommand OpenCommand { get; }

    /// <summary>Background of the letter tile shown when the exe has no usable icon.</summary>
    public string TileColor { get; }

    public string Name => _app?.Name ?? string.Empty;

    public string Initial => Name.Length > 0 ? char.ToUpper(Name[0], CultureInfo.CurrentCulture).ToString() : "?";

    public bool IsActive => _app?.Active == true;

    public bool IsVoiceChat => _app?.VoiceChat == true;

    public bool IsMuted => _app?.Muted == true;

    /// <summary>The Leveler adjusts this app right now (the master switch and the app's own setting).</summary>
    public bool IsLeveling => _levelingOn && _app?.Leveling == true;

    /// <summary>Highlight the state text and volume bar.</summary>
    public bool IsAccent => IsActive && IsLeveling && !IsMuted;

    /// <summary>0–100.</summary>
    public double Volume => Math.Round((_app?.Volume ?? 0) * 100);

    public string VolumeText => string.Create(CultureInfo.CurrentCulture, $"{Volume:0}%");

    public string StateText
    {
        get
        {
            if (_app is null) return string.Empty;
            if (_app.Muted) return Strings.Get("Apps_Muted");
            if (!_app.Active) return Strings.Get("Apps_Silent");
            if (!IsLeveling) return Strings.Get("Apps_NotLeveled");
            if (_app.GainDb == 0) return Strings.Get("Apps_Level");
            return string.Create(CultureInfo.CurrentCulture, $"{(_app.GainDb > 0 ? "+" : "−")}{Math.Abs(_app.GainDb)} dB");
        }
    }

    public string AutomationName => Strings.Format("Apps_RowName", Name, StateText, VolumeText);

    public void Update(LevelerApp app, bool levelingOn)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app == _app && levelingOn == _levelingOn) return;
        _app = app;
        _levelingOn = levelingOn;
        OnAllPropertiesChanged();
    }

    public void RefreshTexts() => OnAllPropertiesChanged();
}
