using Kindtools.Common;
using DeviceTray.Core.Hotkeys;
using DeviceTray.Core.Layout;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Mvvm;
using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;

namespace DeviceTray.Core.ViewModels;

/// <summary>Settings window. Changes apply immediately (no OK/Cancel), like Windows Settings.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly SettingsManager _settings;
    private readonly IStartupRegistration _startup;
    private readonly Func<IReadOnlyDictionary<HotkeyAction, string?>, IReadOnlyDictionary<HotkeyAction, string>> _applyHotkeys;
    private readonly Dictionary<HotkeyAction, string?> _errors = [];
    private string? _startupError;

    /// <param name="applyHotkeys">Registers the given hotkeys, returning an error per action that failed.</param>
    public SettingsViewModel(
        SettingsManager settings,
        IStartupRegistration startup,
        Func<IReadOnlyDictionary<HotkeyAction, string?>, IReadOnlyDictionary<HotkeyAction, string>> applyHotkeys)
    {
        _settings = settings;
        _startup = startup;
        _applyHotkeys = applyHotkeys;
        ClearOpenFlyoutHotkeyCommand = new RelayCommand(() => SetHotkey(HotkeyAction.OpenFlyout, null));
        ClearCycleOutputHotkeyCommand = new RelayCommand(() => SetHotkey(HotkeyAction.CycleOutput, null));
        ClearMuteMicrophoneHotkeyCommand = new RelayCommand(() => SetHotkey(HotkeyAction.MuteMicrophone, null));
        ResetHotkeysCommand = new RelayCommand(ResetHotkeys);
        ResetHiddenCommand = new RelayCommand(() => _settings.Update(s => s.Hidden.Clear()), () => HiddenCount > 0);
        ResetNamesCommand = new RelayCommand(() => _settings.Update(s => s.DisplayNames.Clear()), () => RenamedCount > 0);
        _settings.Changed += (_, _) => RaiseCounts();
    }

    /// <summary>Raised after the user picked another UI language; the app applies it and calls <see cref="RefreshTexts"/>.</summary>
    public event EventHandler? LanguageChanged;

    public IReadOnlyList<Choice<ThemeMode>> ThemeOptions =>
    [
        new(ThemeMode.System, Strings.Get("Theme_System")),
        new(ThemeMode.Light, Strings.Get("Theme_Light")),
        new(ThemeMode.Dark, Strings.Get("Theme_Dark")),
    ];

    /// <summary>"" = Windows language, then every translation by its own name ("Deutsch", "Polski", …).</summary>
    public IReadOnlyList<Choice<string>> LanguageOptions =>
    [
        new(string.Empty, Strings.Get("Language_System")),
        .. Strings.SupportedLanguages.Select(code => new Choice<string>(code, Strings.NativeName(code))),
    ];

    public string Language
    {
        get => _settings.Current.Language;
        set
        {
            value ??= string.Empty;
            if (!string.Equals(value, Language, StringComparison.Ordinal))
            {
                _settings.Update(s => s.Language = value);
                OnPropertyChanged();
                LanguageChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool CheckForUpdates
    {
        get => _settings.Current.CheckForUpdates;
        set => UpdateBool(value, CheckForUpdates, s => s.CheckForUpdates = value);
    }

    /// <summary>The Store build updates itself: the option is hidden there.</summary>
    public bool ShowUpdateSettings { get; init; } = true;

    public bool StartWithWindows
    {
        get => _startup.IsEnabled;
        set
        {
            try
            {
                _startup.SetEnabled(value);
                StartupError = null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException or InvalidOperationException)
            {
                StartupError = Strings.Format("Settings_StartupError", ex.Message);
            }

            OnPropertyChanged();
        }
    }

    public string? StartupError
    {
        get => _startupError;
        private set => SetProperty(ref _startupError, value);
    }

    public ThemeMode Theme
    {
        get => _settings.Current.Theme;
        set
        {
            if (value != Theme)
            {
                _settings.Update(s => s.Theme = value);
                OnPropertyChanged();
            }
        }
    }

    public bool ShowBattery
    {
        get => _settings.Current.ShowBattery;
        set => UpdateBool(value, ShowBattery, s => s.ShowBattery = value);
    }

    public bool ShowVolumeSliders
    {
        get => _settings.Current.ShowVolumeSliders;
        set => UpdateBool(value, ShowVolumeSliders, s => s.ShowVolumeSliders = value);
    }

    public bool ShowMiniBar
    {
        get => _settings.Current.ShowMiniBar;
        set => UpdateBool(value, ShowMiniBar, s => s.ShowMiniBar = value);
    }

    // ---- Mini bar

    /// <summary>The connected monitors (asked again by <see cref="RefreshDisplays"/>).</summary>
    public Func<IReadOnlyList<DisplayInfo>> Displays { get; init; } = () => [];

    public IReadOnlyList<Choice<ScreenEdge>> EdgeOptions =>
    [
        new(ScreenEdge.Right, Strings.Get("Edge_Right")),
        new(ScreenEdge.Left, Strings.Get("Edge_Left")),
    ];

    public ScreenEdge MiniBarEdge
    {
        get => _settings.Current.MiniBarEdge;
        set
        {
            if (value != MiniBarEdge)
            {
                _settings.Update(s => s.MiniBarEdge = value);
            }
        }
    }

    /// <summary>The main monitor, then every connected one. A chosen monitor that is disconnected stays in the list.</summary>
    public IReadOnlyList<Choice<string>> MonitorOptions
    {
        get
        {
            var displays = Displays().Where(d => d.Id.Length > 0).OrderBy(d => d.Number).ToList();
            var options = new List<Choice<string>> { new(string.Empty, Strings.Get("Monitor_Main")) };
            foreach (var d in displays)
            {
                string text = Strings.Format("Monitor_Item", d.Number, d.Bounds.Width, d.Bounds.Height);
                options.Add(new(d.Id, d.IsPrimary ? $"{text} · {Strings.Get("Monitor_Primary")}" : text));
            }

            string chosen = _settings.Current.MiniBarMonitor;
            if (chosen.Length > 0 && DisplayPicker.Find(displays, chosen) is null)
            {
                options.Add(new(chosen, Strings.Get("Monitor_Disconnected")));
            }

            return options;
        }
    }

    public string? MiniBarMonitor
    {
        get => DisplayPicker.Find(Displays(), _settings.Current.MiniBarMonitor)?.Id ?? _settings.Current.MiniBarMonitor;
        set
        {
            // null: the combo box lets go of its selection while the list is replaced
            if (value is not null && value != MiniBarMonitor)
            {
                _settings.Update(s => s.MiniBarMonitor = value);
            }
        }
    }

    /// <summary>With one monitor there is nothing to choose.</summary>
    public bool ShowMonitorChoice => MonitorOptions.Count > 2;

    public bool FoldMiniBar
    {
        get => !_settings.Current.MiniBarPinned;
        set => UpdateBool(value, FoldMiniBar, s => s.MiniBarPinned = !value);
    }

    /// <summary>Monitors were connected, removed or changed, or the window opens.</summary>
    public void RefreshDisplays()
    {
        OnPropertyChanged(nameof(MonitorOptions));
        OnPropertyChanged(nameof(MiniBarMonitor));
        OnPropertyChanged(nameof(ShowMonitorChoice));
    }

    public bool VolumeSound
    {
        get => _settings.Current.VolumeSound;
        set => UpdateBool(value, VolumeSound, s => s.VolumeSound = value);
    }

    public bool ShowWifiToggle
    {
        get => _settings.Current.ShowWifiToggle;
        set => UpdateBool(value, ShowWifiToggle, s => s.ShowWifiToggle = value);
    }

    public bool ShowAppsSection
    {
        get => _settings.Current.ShowAppsSection;
        set => UpdateBool(value, ShowAppsSection, s => s.ShowAppsSection = value);
    }

    public bool ShowCycleNotification
    {
        get => _settings.Current.ShowCycleNotification;
        set => UpdateBool(value, ShowCycleNotification, s => s.ShowCycleNotification = value);
    }

    public string OpenFlyoutHotkey => Display(_settings.Current.OpenFlyoutHotkey);

    public string CycleOutputHotkey => Display(_settings.Current.CycleOutputHotkey);

    public string MuteMicrophoneHotkey => Display(_settings.Current.MuteMicrophoneHotkey);

    public string? OpenFlyoutHotkeyError => _errors.GetValueOrDefault(HotkeyAction.OpenFlyout);

    public string? CycleOutputHotkeyError => _errors.GetValueOrDefault(HotkeyAction.CycleOutput);

    public string? MuteMicrophoneHotkeyError => _errors.GetValueOrDefault(HotkeyAction.MuteMicrophone);

    /// <summary>Every shortcut that does not work, one sentence each.</summary>
    public IReadOnlyList<string> HotkeyProblems => [.. _errors.OrderBy(e => e.Key).Select(e => e.Value).OfType<string>()];

    public int HiddenCount => _settings.Current.Hidden.Count;

    public int RenamedCount => _settings.Current.DisplayNames.Count;

    public string HiddenCountText => Strings.Format("Settings_HiddenCount", HiddenCount);

    public string RenamedCountText => Strings.Format("Settings_RenamedCount", RenamedCount);

    public int AutoSwitchCount => _settings.Current.AutoSwitchOutputs.Count;

    public RelayCommand ClearOpenFlyoutHotkeyCommand { get; }

    public RelayCommand ClearCycleOutputHotkeyCommand { get; }

    public RelayCommand ClearMuteMicrophoneHotkeyCommand { get; }

    public RelayCommand ResetHotkeysCommand { get; }

    public RelayCommand ResetHiddenCommand { get; }

    public RelayCommand ResetNamesCommand { get; }

    public string SettingsFilePath { get; init; } = string.Empty;

    // ---- USB selective suspend (prevents Bluetooth adapters failing after sleep) ----------------------------------

    private string? _usbSleepResult;
    private bool _isUsbSleepBusy;
    private AsyncRelayCommand? _disableUsbSleepCommand;

    /// <summary>The power-plan setting; null hides the row (demo, tests).</summary>
    public IUsbPowerSettings? UsbPower { get; init; }

    /// <summary>The row is shown only when the setting can be read.</summary>
    public bool ShowUsbSleep => UsbPower?.IsSelectiveSuspendOnAc is not null;

    public string UsbSleepStatusText =>
        Strings.Get(UsbPower?.IsSelectiveSuspendOnAc == false ? "Settings_UsbSleepOff" : "Settings_UsbSleepOn");

    /// <summary>What the last attempt did; null before any.</summary>
    public string? UsbSleepResult
    {
        get => _usbSleepResult;
        private set
        {
            if (SetProperty(ref _usbSleepResult, value))
            {
                OnPropertyChanged(nameof(HasUsbSleepResult));
            }
        }
    }

    public bool HasUsbSleepResult => _usbSleepResult is not null;

    public AsyncRelayCommand DisableUsbSleepCommand => _disableUsbSleepCommand ??= new AsyncRelayCommand(
        DisableUsbSleepAsync,
        () => !_isUsbSleepBusy && UsbPower?.IsSelectiveSuspendOnAc == true,
        ex => UsbSleepResult = ex.Message);

    /// <summary>Re-reads the power setting (it may have been changed outside Quick Pair) when the window opens.</summary>
    public void RefreshUsbSleep()
    {
        OnPropertyChanged(nameof(ShowUsbSleep));
        OnPropertyChanged(nameof(UsbSleepStatusText));
        DisableUsbSleepCommand.RaiseCanExecuteChanged();
    }

    private async Task DisableUsbSleepAsync()
    {
        if (UsbPower is null)
        {
            return;
        }

        _isUsbSleepBusy = true;
        DisableUsbSleepCommand.RaiseCanExecuteChanged();
        try
        {
            var result = await UsbPower.DisableSelectiveSuspendOnAcAsync().ConfigureAwait(true);
            UsbSleepResult = Strings.Get(result switch
            {
                UsbPowerResult.Done => "Settings_UsbSleepDone",
                UsbPowerResult.Cancelled => "UsbFix_Cancelled",
                _ => "UsbFix_Failed",
            });
        }
        finally
        {
            _isUsbSleepBusy = false;
            OnPropertyChanged(nameof(UsbSleepStatusText));
            DisableUsbSleepCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Re-reads every text after the UI language changed (hotkey errors are produced again in the new language).</summary>
    public void RefreshTexts()
    {
        if (_errors.Count > 0)
        {
            ApplyStoredHotkeys();
        }

        StartupError = null;
        OnAllPropertiesChanged();
    }

    /// <summary>Registers the hotkeys stored in settings (app start). Errors are shown next to each hotkey.</summary>
    public void ApplyStoredHotkeys()
    {
        var errors = _applyHotkeys(CurrentMap());
        _errors.Clear();
        foreach (var (action, error) in errors)
        {
            _errors[action] = error;
        }

        RaiseHotkeys();
    }

    /// <summary>
    /// Sets a hotkey (null/empty disables it). Invalid or already-taken combinations are rejected and the previous
    /// hotkey stays active. Returns true when the new hotkey is in effect.
    /// </summary>
    public bool SetHotkey(HotkeyAction action, string? text)
    {
        string? normalized = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!Hotkey.TryParse(text, out var parsed, out var parseError))
            {
                _errors[action] = parseError;
                RaiseHotkeys();
                return false;
            }

            normalized = parsed.ToString();
        }

        var previous = CurrentMap();
        var proposed = new Dictionary<HotkeyAction, string?>(previous) { [action] = normalized };
        var errors = _applyHotkeys(proposed);
        if (errors.TryGetValue(action, out var error))
        {
            _applyHotkeys(previous); // restore what was working
            _errors[action] = error;
            RaiseHotkeys();
            return false;
        }

        _errors.Clear();
        foreach (var (a, e) in errors)
        {
            _errors[a] = e;
        }

        _settings.Update(s =>
        {
            string value = normalized ?? string.Empty;
            switch (action)
            {
                case HotkeyAction.OpenFlyout:
                    s.OpenFlyoutHotkey = value;
                    break;
                case HotkeyAction.CycleOutput:
                    s.CycleOutputHotkey = value;
                    break;
                case HotkeyAction.MuteMicrophone:
                    s.MuteMicrophoneHotkey = value;
                    break;
            }
        });
        RaiseHotkeys();
        return true;
    }

    private void ResetHotkeys()
    {
        _settings.Update(s =>
        {
            s.OpenFlyoutHotkey = AppSettings.DefaultOpenFlyoutHotkey;
            s.CycleOutputHotkey = AppSettings.DefaultCycleOutputHotkey;
            s.MuteMicrophoneHotkey = string.Empty;
        });
        ApplyStoredHotkeys();
    }

    private Dictionary<HotkeyAction, string?> CurrentMap() => new()
    {
        [HotkeyAction.OpenFlyout] = _settings.Current.OpenFlyoutHotkey,
        [HotkeyAction.CycleOutput] = _settings.Current.CycleOutputHotkey,
        [HotkeyAction.MuteMicrophone] = _settings.Current.MuteMicrophoneHotkey,
    };

    private static string Display(string? hotkey) => string.IsNullOrWhiteSpace(hotkey) ? Strings.Get("Hotkey_None") : hotkey;

    private void UpdateBool(bool value, bool current, Action<AppSettings> change)
    {
        if (value != current)
        {
            _settings.Update(change);
        }
    }

    private void RaiseHotkeys()
    {
        OnPropertyChanged(nameof(OpenFlyoutHotkey));
        OnPropertyChanged(nameof(CycleOutputHotkey));
        OnPropertyChanged(nameof(MuteMicrophoneHotkey));
        OnPropertyChanged(nameof(MuteMicrophoneHotkeyError));
        OnPropertyChanged(nameof(OpenFlyoutHotkeyError));
        OnPropertyChanged(nameof(CycleOutputHotkeyError));
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(RenamedCount));
        OnPropertyChanged(nameof(HiddenCountText));
        OnPropertyChanged(nameof(RenamedCountText));
        OnPropertyChanged(nameof(CheckForUpdates));
        OnPropertyChanged(nameof(AutoSwitchCount));
        OnPropertyChanged(nameof(ShowBattery));
        OnPropertyChanged(nameof(ShowVolumeSliders));
        OnPropertyChanged(nameof(ShowWifiToggle));
        OnPropertyChanged(nameof(VolumeSound));
        OnPropertyChanged(nameof(ShowAppsSection));
        OnPropertyChanged(nameof(ShowMiniBar));
        OnPropertyChanged(nameof(MiniBarEdge));
        OnPropertyChanged(nameof(MiniBarMonitor));
        OnPropertyChanged(nameof(FoldMiniBar));
        OnPropertyChanged(nameof(ShowCycleNotification));
        OnPropertyChanged(nameof(Theme));
        ResetHiddenCommand.RaiseCanExecuteChanged();
        ResetNamesCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>A choice in a combo box: the stored value and its (translated) label.</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
