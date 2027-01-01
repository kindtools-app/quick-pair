using System.Collections.ObjectModel;
using System.Text;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Models;
using DeviceTray.Core.Mvvm;
using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;

namespace DeviceTray.Core.ViewModels;

/// <summary>
/// The flyout: Bluetooth devices + radio, playback and recording devices. Service events arrive on any thread and
/// are marshalled to the UI thread through <see cref="IUiDispatcher"/>; everything else runs on the UI thread.
/// </summary>
public sealed class FlyoutViewModel : ObservableObject, IDisposable
{
    private readonly IBluetoothService _bluetooth;
    private readonly IAudioService _audio;
    private readonly IWifiService? _wifi;
    private readonly SettingsManager _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly TimeProvider _time;
    private readonly TimeSpan? _connectTimeout;
    private readonly Dictionary<string, BluetoothDeviceViewModel> _btById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AudioDeviceViewModel> _audioById = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _knownOutputIds;
    private string? _requestedOutputId;
    private string? _lastDefaultOutputId;
    private DateTimeOffset _requestedOutputAt;
    private RadioState _radioState;
    private bool _isRadioBusy;
    private RadioState _wifiState = RadioState.Unknown;
    private bool _isWifiBusy;
    private readonly IUsbPowerSettings? _usbPower;
    private bool _isUsbFixExpanded;
    private bool _isUsbFixBusy;
    private bool _usbFixDone;
    private string? _notice;
    private AppsSectionViewModel? _apps;
    private ITimer? _noticeTimer;
    private bool _disposed;

    public FlyoutViewModel(
        IBluetoothService bluetooth,
        IAudioService audio,
        SettingsManager settings,
        IUiDispatcher dispatcher,
        TimeProvider? timeProvider = null,
        TimeSpan? connectTimeout = null,
        IWifiService? wifi = null,
        IUsbPowerSettings? usbPower = null)
    {
        _bluetooth = bluetooth;
        _audio = audio;
        _settings = settings;
        _dispatcher = dispatcher;
        _time = timeProvider ?? TimeProvider.System;
        _connectTimeout = connectTimeout;
        _radioState = bluetooth.RadioState;
        _wifi = wifi;
        _wifiState = wifi?.State ?? RadioState.NotPresent;
        _usbPower = usbPower;

        BluetoothSection = new SectionViewModel("bluetooth", settings, BluetoothSummary);
        PlaybackSection = new SectionViewModel("playback", settings, expanded => expanded ? null : AudioSummary(DefaultOutput));
        AppsSection = new SectionViewModel("apps", settings, _ => Apps is { IsConnected: true } apps ? apps.LevelingText : null);
        RecordingSection = new SectionViewModel("recording", settings, expanded => expanded ? null : AudioSummary(DefaultInput));
        ToggleRadioCommand = new AsyncRelayCommand(ToggleRadioAsync, () => CanToggleRadio, ex => ShowNotice(ex.Message));
        HiddenBluetooth = new HiddenSectionViewModel(() => _btById.Values.Count(d => d.IsHidden), RebuildBluetooth);
        HiddenPlayback = new HiddenSectionViewModel(() => _audioById.Values.Count(d => d.Flow == AudioFlow.Render && d.IsHidden), RebuildAudio);
        HiddenRecording = new HiddenSectionViewModel(() => _audioById.Values.Count(d => d.Flow == AudioFlow.Capture && d.IsHidden), RebuildAudio);
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
        ExpandUsbFixCommand = new RelayCommand(() => IsUsbFixExpanded = true);
        UsbFixCommand = new AsyncRelayCommand(FixUsbPowerAsync, () => !_isUsbFixBusy, ex => ShowNotice(ex.Message));
        ToggleWifiCommand = new AsyncRelayCommand(ToggleWifiAsync, () => CanToggleWifi, ex => ShowNotice(ex.Message));
        ToggleLinkOutputCommand = new RelayCommand(() => _settings.Update(s => s.LinkOutputVolumes = !s.LinkOutputVolumes));
        ToggleLinkInputCommand = new RelayCommand(() => _settings.Update(s => s.LinkInputVolumes = !s.LinkInputVolumes));

        _bluetooth.DevicesChanged += OnBluetoothDevicesChanged;
        _bluetooth.RadioStateChanged += OnRadioStateChanged;
        _audio.EndpointsChanged += OnEndpointsChanged;
        _audio.VolumeChanged += OnVolumeChanged;
        _settings.Changed += OnSettingsChanged;
        if (_wifi is not null)
        {
            _wifi.StateChanged += OnWifiStateChanged;
        }
    }

    /// <summary>Raised when an output device was switched automatically or via the cycle hotkey. Arg: display name.</summary>
    public event EventHandler<string>? OutputSwitched;

    public ObservableCollection<BluetoothDeviceViewModel> BluetoothDevices { get; } = [];

    /// <summary>The "Apps" section (Kindtools Volume Leveler); null hides it.</summary>
    public AppsSectionViewModel? Apps
    {
        get => _apps;
        set
        {
            _apps = value;
            if (value is not null)
            {
                value.PropertyChanged += (_, _) => AppsSection.Refresh();
            }
        }
    }

    // ---- Foldable sections

    public SectionViewModel BluetoothSection { get; }

    public SectionViewModel PlaybackSection { get; }

    public SectionViewModel AppsSection { get; }

    public SectionViewModel RecordingSection { get; }

    public ObservableCollection<AudioDeviceViewModel> OutputDevices { get; } = [];

    public ObservableCollection<AudioDeviceViewModel> InputDevices { get; } = [];

    public RadioState RadioState
    {
        get => _radioState;
        private set
        {
            if (SetProperty(ref _radioState, value))
            {
                OnPropertyChanged(nameof(IsRadioOn));
                OnPropertyChanged(nameof(ShowRadioToggle));
                OnPropertyChanged(nameof(CanToggleRadio));
                OnPropertyChanged(nameof(BluetoothBanner));
                OnPropertyChanged(nameof(HasBluetoothBanner));
                OnPropertyChanged(nameof(ShowUsbFix));
                OnPropertyChanged(nameof(BluetoothStatusText));
                OnPropertyChanged(nameof(ShowNoDevicesHint));
                BluetoothSection.Refresh();
                ToggleRadioCommand.RaiseCanExecuteChanged();
                foreach (var vm in _btById.Values)
                {
                    vm.SetRadioAvailable(value is RadioState.On or RadioState.Unknown);
                }
            }
        }
    }

    public bool IsRadioOn => _radioState == RadioState.On;

    /// <summary>The switch only makes sense when Windows lets us flip the radio.</summary>
    public bool ShowRadioToggle => _radioState is RadioState.On or RadioState.Off;

    public bool CanToggleRadio => !_isRadioBusy && _radioState is RadioState.On or RadioState.Off;

    public bool IsRadioBusy
    {
        get => _isRadioBusy;
        private set
        {
            if (SetProperty(ref _isRadioBusy, value))
            {
                OnPropertyChanged(nameof(CanToggleRadio));
                ToggleRadioCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// A banner only for states the switch cannot change. On / Off is shown next to the header instead (like Wi-Fi),
    /// so flipping the switch never changes the flyout's height (a height change makes the window jump).
    /// </summary>
    public string? BluetoothBanner => _radioState switch
    {
        RadioState.Disabled => Strings.Get("Flyout_BluetoothBlocked"),
        RadioState.AdapterFailed => Strings.Get("Flyout_AdapterFailed"),
        RadioState.NotPresent => Strings.Get("Flyout_NoAdapter"),
        _ => null,
    };

    public bool HasBluetoothBanner => BluetoothBanner is not null;

    /// <summary>
    /// "Prevent this" under the adapter-failed banner: only when Windows' USB selective suspend (the likely cause) is on
    /// for mains power, and not after the user already turned it off here.
    /// </summary>
    public bool ShowUsbFix => _radioState == RadioState.AdapterFailed && !_usbFixDone && _usbPower?.IsSelectiveSuspendOnAc == true;

    /// <summary>The explanation and the confirm button under "Prevent this".</summary>
    public bool IsUsbFixExpanded
    {
        get => _isUsbFixExpanded;
        set
        {
            if (SetProperty(ref _isUsbFixExpanded, value))
            {
                OnPropertyChanged(nameof(ShowUsbFixLink));
            }
        }
    }

    /// <summary>The "Prevent this" link opens the explanation once and makes way for it (a second click does not hide it again).</summary>
    public bool ShowUsbFixLink => !_isUsbFixExpanded;

    public RelayCommand ExpandUsbFixCommand { get; }

    public AsyncRelayCommand UsbFixCommand { get; }

    /// <summary>"On" / "Off" next to the Bluetooth header while the switch is shown.</summary>
    public string BluetoothStatusText => Strings.Get(_radioState == RadioState.On ? "Wifi_On" : "Wifi_Off");

    public bool ShowNoDevicesHint => BluetoothDevices.Count == 0 && _radioState is RadioState.On or RadioState.Off or RadioState.Unknown;

    /// <summary>Any paired device connected (hidden ones included) - drives the tray icon badge.</summary>
    public bool AnyBluetoothConnected => _btById.Values.Any(d => d.IsConnected);

    public bool HasOutputDevices => OutputDevices.Count > 0;

    public bool HasInputDevices => InputDevices.Count > 0;

    public bool ShowVolumeSliders => _settings.Current.ShowVolumeSliders;

    public bool IsOutputLinked => _settings.Current.LinkOutputVolumes;

    public bool IsInputLinked => _settings.Current.LinkInputVolumes;

    public string OutputLinkTip => Strings.Get(IsOutputLinked ? "Flyout_UnlinkVolumes" : "Flyout_LinkVolumes");

    public string InputLinkTip => Strings.Get(IsInputLinked ? "Flyout_UnlinkVolumes" : "Flyout_LinkVolumes");

    /// <summary>The link buttons only make sense with sliders and at least two devices in the section.</summary>
    public bool ShowOutputLink => ShowVolumeSliders && OutputDevices.Count > 1;

    public bool ShowInputLink => ShowVolumeSliders && InputDevices.Count > 1;

    public RadioState WifiState
    {
        get => _wifiState;
        private set
        {
            if (SetProperty(ref _wifiState, value))
            {
                OnPropertyChanged(nameof(IsWifiOn));
                OnPropertyChanged(nameof(ShowWifi));
                OnPropertyChanged(nameof(CanToggleWifi));
                OnPropertyChanged(nameof(WifiStatusText));
                ToggleWifiCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsWifiOn => _wifiState == RadioState.On;

    /// <summary>The Wi-Fi row: only when the PC has a Wi-Fi radio and the user did not turn the row off.</summary>
    public bool ShowWifi => _settings.Current.ShowWifiToggle && _wifiState is RadioState.On or RadioState.Off or RadioState.Disabled;

    public bool CanToggleWifi => !_isWifiBusy && _wifiState is RadioState.On or RadioState.Off;

    public string WifiStatusText => _wifiState switch
    {
        RadioState.On => Strings.Get("Wifi_On"),
        RadioState.Disabled => Strings.Get("Wifi_Blocked"),
        _ => Strings.Get("Wifi_Off"),
    };

    public bool IsWifiBusy
    {
        get => _isWifiBusy;
        private set
        {
            if (SetProperty(ref _isWifiBusy, value))
            {
                OnPropertyChanged(nameof(CanToggleWifi));
                ToggleWifiCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>"Show hidden devices" link under the Bluetooth list.</summary>
    public HiddenSectionViewModel HiddenBluetooth { get; }

    /// <summary>"Show hidden devices" link under the Playback list.</summary>
    public HiddenSectionViewModel HiddenPlayback { get; }

    /// <summary>"Show hidden devices" link under the Recording list.</summary>
    public HiddenSectionViewModel HiddenRecording { get; }

    /// <summary>Transient message (errors, auto-switch info) shown at the bottom of the flyout.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => _notice is not null;

    public AsyncRelayCommand ToggleRadioCommand { get; }

    public RelayCommand DismissNoticeCommand { get; }

    public AsyncRelayCommand ToggleWifiCommand { get; }

    public RelayCommand ToggleLinkOutputCommand { get; }

    public RelayCommand ToggleLinkInputCommand { get; }

    /// <summary>Default output, for the tray tooltip.</summary>
    public AudioDeviceViewModel? DefaultOutput => _audioById.Values.FirstOrDefault(a => a.Flow == AudioFlow.Render && a.IsDefault);

    /// <summary>Default recording device (the mini bar's microphone mute button).</summary>
    public AudioDeviceViewModel? DefaultInput => _audioById.Values.FirstOrDefault(a => a.Flow == AudioFlow.Capture && a.IsDefault);

    /// <summary>
    /// What programs record from: the default microphone and, when it is another one, the default for calls
    /// (Teams and Discord use that one).
    /// </summary>
    private List<AudioDeviceViewModel> Microphones =>
        [.. _audioById.Values.Where(a => a.Flow == AudioFlow.Capture && (a.IsDefault || a.IsDefaultCommunications))];

    /// <summary>Nothing can be heard through the default microphones (drives the red dot on the tray icon).</summary>
    public bool IsMicrophoneMuted => Microphones is { Count: > 0 } microphones && microphones.All(m => m.IsMuted);

    /// <summary>
    /// Mutes the default microphones, or turns them back on when they are all muted. Returns their names, or null when
    /// there is no microphone or Windows refused (the reason is in <see cref="Notice"/>); <see cref="IsMicrophoneMuted"/> tells the result.
    /// </summary>
    public string? ToggleMicrophoneMute()
    {
        var microphones = Microphones;
        if (microphones.Count == 0)
        {
            ShowNotice(Strings.Get("MiniBar_NoMic"));
            return null;
        }

        bool mute = !IsMicrophoneMuted;
        foreach (var microphone in microphones)
        {
            microphone.IsMuted = mute;
        }

        return microphones.All(m => m.IsMuted == mute) ? string.Join(", ", microphones.Select(m => m.DisplayName)) : null;
    }

    /// <summary>Starts the services and loads the current state. Call once, on the UI thread.</summary>
    public void Start()
    {
        _bluetooth.Start();
        _audio.Start();
        _wifi?.Start();
        RadioState = _bluetooth.RadioState;
        WifiState = _wifi?.State ?? RadioState.NotPresent;
        ApplyBluetooth(_bluetooth.Devices);
        ApplyEndpoints(_audio.Endpoints);
    }

    /// <summary>Tooltip for the tray icon (max 127 chars, as required by Shell_NotifyIcon).</summary>
    public string BuildTooltip()
    {
        var sb = new StringBuilder("Quick Pair");
        if (IsMicrophoneMuted)
        {
            sb.Append('\n').Append(Strings.Get("MiniBar_MicMuted"));
        }

        foreach (var bt in _btById.Values.Where(b => b.IsConnected).OrderBy(b => b.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            sb.Append('\n').Append(bt.DisplayName);
            if (bt.BatteryPercent is { } p)
            {
                sb.Append(" · ").Append(p).Append('%');
            }
        }

        if (DefaultOutput is { } output)
        {
            sb.Append('\n').Append(Strings.Format("Tooltip_Output", output.DisplayName));
        }

        var text = sb.ToString();
        return text.Length <= 127 ? text : string.Concat(text.AsSpan(0, 126), "…");
    }

    /// <summary>
    /// Switches the default output to the next visible output device (wraps around). Returns the new device or null.
    /// Repeated presses before Windows reports the change continue from the last requested device.
    /// </summary>
    public AudioDeviceViewModel? CycleOutput()
    {
        var candidates = OutputDevices.Where(d => !d.IsHidden).ToList();
        if (candidates.Count == 0)
        {
            ShowNotice(Strings.Get("Flyout_NothingToCycle"));
            return null;
        }

        bool pending = false;
        string? currentId = DefaultOutput?.Id;
        if (_requestedOutputId is not null
            && _time.GetUtcNow() - _requestedOutputAt < TimeSpan.FromSeconds(3)
            && candidates.Any(c => c.Id == _requestedOutputId))
        {
            currentId = _requestedOutputId;
            pending = true;
        }

        int index = candidates.FindIndex(c => string.Equals(c.Id, currentId, StringComparison.OrdinalIgnoreCase));
        var next = candidates[(index + 1) % candidates.Count];
        if (candidates.Count == 1 && next.IsDefault && !pending)
        {
            OutputSwitched?.Invoke(this, next.DisplayName);
            return next;
        }

        if (!RequestDefault(next))
        {
            return null;
        }

        OutputSwitched?.Invoke(this, next.DisplayName);
        return next;
    }

    /// <summary>Re-reads every text (rows included) after the UI language changed.</summary>
    public void RefreshTexts()
    {
        foreach (var vm in _btById.Values)
        {
            vm.RefreshTexts();
        }

        foreach (var vm in _audioById.Values)
        {
            vm.RefreshTexts();
        }

        Apps?.RefreshTexts();
        RaiseHiddenChanged();
        RefreshSections();
        OnAllPropertiesChanged();
    }

    public void ShowNotice(string message, TimeSpan? duration = null)
    {
        Notice = message;
        _noticeTimer?.Dispose();
        _noticeTimer = _time.CreateTimer(
            _ => _dispatcher.Post(() =>
            {
                if (Notice == message)
                {
                    Notice = null;
                }
            }),
            null,
            duration ?? TimeSpan.FromSeconds(8),
            Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _bluetooth.DevicesChanged -= OnBluetoothDevicesChanged;
        _bluetooth.RadioStateChanged -= OnRadioStateChanged;
        _audio.EndpointsChanged -= OnEndpointsChanged;
        _audio.VolumeChanged -= OnVolumeChanged;
        _settings.Changed -= OnSettingsChanged;
        if (_wifi is not null)
        {
            _wifi.StateChanged -= OnWifiStateChanged;
        }

        _noticeTimer?.Dispose();
        foreach (var vm in _btById.Values)
        {
            vm.Dispose();
        }
    }

    internal void ApplyBluetooth(IReadOnlyList<BluetoothDeviceInfo> devices)
    {
        if (_disposed)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in devices)
        {
            if (!seen.Add(info.Id))
            {
                continue; // duplicate ids from two watchers: first wins
            }

            if (_btById.TryGetValue(info.Id, out var vm))
            {
                vm.Update(info);
            }
            else
            {
                vm = new BluetoothDeviceViewModel(info, _bluetooth, _settings, _time, _connectTimeout);
                vm.SetRadioAvailable(_radioState is RadioState.On or RadioState.Unknown);
                _btById[info.Id] = vm;
            }
        }

        foreach (var id in _btById.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _btById[id].Dispose();
            _btById.Remove(id);
        }

        RebuildBluetooth();
    }

    internal void ApplyEndpoints(IReadOnlyList<AudioEndpointInfo> endpoints)
    {
        if (_disposed)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in endpoints)
        {
            if (!seen.Add(info.Id))
            {
                continue;
            }

            if (_audioById.TryGetValue(info.Id, out var vm))
            {
                vm.Update(info);
            }
            else
            {
                var created = new AudioDeviceViewModel(info, _audio, _settings, msg => ShowNotice(msg));
                created.UserVolumeChanged += OnUserVolumeChanged;
                created.PropertyChanged += OnAudioDeviceChanged;
                _audioById[info.Id] = created;
            }
        }

        foreach (var id in _audioById.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _audioById[id].UserVolumeChanged -= OnUserVolumeChanged;
            _audioById[id].PropertyChanged -= OnAudioDeviceChanged;
            _audioById.Remove(id);
        }

        var outputIds = new HashSet<string>(
            endpoints.Where(e => e.Flow == AudioFlow.Render).Select(e => e.Id),
            StringComparer.OrdinalIgnoreCase);

        // Windows reported a (new) default: any pending cycle request is either fulfilled or overridden
        // (e.g. the user picked another device meanwhile), so stop continuing from it.
        string? defaultId = DefaultOutput?.Id;
        if (!string.Equals(defaultId, _lastDefaultOutputId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(defaultId, _requestedOutputId, StringComparison.OrdinalIgnoreCase))
        {
            _requestedOutputId = null;
        }

        _lastDefaultOutputId = defaultId;

        // Only devices that appear after a non-empty baseline count as "just connected"; otherwise a late or
        // failed first enumeration would make every existing device look new.
        if (_knownOutputIds is { Count: > 0 })
        {
            var appeared = endpoints.FirstOrDefault(e =>
                e.Flow == AudioFlow.Render
                && !e.IsDefault
                && !_knownOutputIds.Contains(e.Id)
                && _settings.IsAutoSwitch(e.Id));
            if (appeared is not null && _audioById.TryGetValue(appeared.Id, out var target) && RequestDefault(target))
            {
                ShowNotice(Strings.Format("Flyout_SwitchedTo", target.DisplayName));
                OutputSwitched?.Invoke(this, target.DisplayName);
            }
        }

        _knownOutputIds = outputIds;
        RebuildAudio();
        OnPropertyChanged(nameof(DefaultOutput));
        OnPropertyChanged(nameof(DefaultInput));
        OnPropertyChanged(nameof(IsMicrophoneMuted));
        PlaybackSection.Refresh();
        RecordingSection.Refresh();
    }

    private void OnAudioDeviceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AudioDeviceViewModel.IsMuted) or nameof(AudioDeviceViewModel.VolumeText))
        {
            (sender is AudioDeviceViewModel { IsOutput: true } ? PlaybackSection : RecordingSection).Refresh();
            if (e.PropertyName == nameof(AudioDeviceViewModel.IsMuted))
            {
                OnPropertyChanged(nameof(IsMicrophoneMuted));
            }
        }
    }

    private string? BluetoothSummary(bool expanded) => !ShowRadioToggle ? null
        : expanded || !IsRadioOn ? BluetoothStatusText
        : Strings.Format("Flyout_ConnectedCount", _btById.Values.Count(d => d.IsConnected && !d.IsHidden));

    private static string? AudioSummary(AudioDeviceViewModel? device) => device is null ? null
        : device.IsMuted ? $"{device.DisplayName} · {Strings.Get("Flyout_MutedShort")}"
        : Strings.Format("Flyout_DeviceVolume", device.DisplayName, device.VolumeText);

    private void RefreshSections()
    {
        BluetoothSection.Refresh();
        PlaybackSection.Refresh();
        AppsSection.Refresh();
        RecordingSection.Refresh();
    }

    private bool RequestDefault(AudioDeviceViewModel device)
    {
        if (!device.RequestDefault())
        {
            return false;
        }

        _requestedOutputId = device.Id;
        _requestedOutputAt = _time.GetUtcNow();
        return true;
    }

    private void RebuildAll()
    {
        RebuildBluetooth();
        RebuildAudio();
    }

    private void RebuildBluetooth()
    {
        var visible = _btById.Values.Where(d => HiddenBluetooth.Show || !d.IsHidden).ToList();
        visible.Sort(DeviceItemViewModel.CompareForDisplay);
        BluetoothDevices.SyncTo(visible);
        OnPropertyChanged(nameof(ShowNoDevicesHint));
        OnPropertyChanged(nameof(AnyBluetoothConnected));
        BluetoothSection.Refresh();
        RaiseHiddenChanged();
    }

    private void RebuildAudio()
    {
        var outputs = _audioById.Values.Where(a => a.Flow == AudioFlow.Render && (HiddenPlayback.Show || !a.IsHidden)).ToList();
        var inputs = _audioById.Values.Where(a => a.Flow == AudioFlow.Capture && (HiddenRecording.Show || !a.IsHidden)).ToList();
        outputs.Sort(DeviceItemViewModel.CompareForDisplay);
        inputs.Sort(DeviceItemViewModel.CompareForDisplay);
        OutputDevices.SyncTo(outputs);
        InputDevices.SyncTo(inputs);
        OnPropertyChanged(nameof(HasOutputDevices));
        OnPropertyChanged(nameof(HasInputDevices));
        OnPropertyChanged(nameof(ShowOutputLink));
        OnPropertyChanged(nameof(ShowInputLink));
        RaiseHiddenChanged();
    }

    /// <summary>A slider moved: with the section linked, move the other visible sliders of that section by the same amount.</summary>
    private void OnUserVolumeChanged(object? sender, double delta)
    {
        if (sender is not AudioDeviceViewModel source || delta == 0)
        {
            return;
        }

        bool linked = source.Flow == AudioFlow.Render ? IsOutputLinked : IsInputLinked;
        if (!linked)
        {
            return;
        }

        var section = source.Flow == AudioFlow.Render ? OutputDevices : InputDevices;
        foreach (var other in section)
        {
            if (!ReferenceEquals(other, source))
            {
                other.ApplyLinkedChange(delta);
            }
        }
    }

    private async Task ToggleWifiAsync()
    {
        if (_wifi is null)
        {
            return;
        }

        bool turnOn = _wifiState != RadioState.On;
        IsWifiBusy = true;
        try
        {
            if (!await _wifi.SetStateAsync(turnOn).ConfigureAwait(true))
            {
                ShowNotice(turnOn ? Strings.Get("Wifi_OnFailed") : Strings.Get("Wifi_OffFailed"));
            }
        }
        finally
        {
            IsWifiBusy = false;
            WifiState = _wifi.State;
            OnPropertyChanged(nameof(IsWifiOn));
        }
    }

    private void OnWifiStateChanged(object? sender, RadioState state) =>
        _dispatcher.Post(() =>
        {
            if (!_disposed)
            {
                WifiState = state;
            }
        });

    private void RaiseHiddenChanged()
    {
        HiddenBluetooth.Refresh();
        HiddenPlayback.Refresh();
        HiddenRecording.Refresh();
    }

    private async Task FixUsbPowerAsync()
    {
        if (_usbPower is null)
        {
            return;
        }

        _isUsbFixBusy = true;
        UsbFixCommand.RaiseCanExecuteChanged();
        try
        {
            var result = await _usbPower.DisableSelectiveSuspendOnAcAsync().ConfigureAwait(true);
            switch (result)
            {
                case UsbPowerResult.Done:
                    _usbFixDone = true;
                    IsUsbFixExpanded = false;
                    OnPropertyChanged(nameof(ShowUsbFix));
                    ShowNotice(Strings.Get("UsbFix_Done"), TimeSpan.FromSeconds(15));
                    break;
                case UsbPowerResult.Cancelled:
                    ShowNotice(Strings.Get("UsbFix_Cancelled"));
                    break;
                default:
                    ShowNotice(Strings.Get("UsbFix_Failed"));
                    break;
            }
        }
        finally
        {
            _isUsbFixBusy = false;
            UsbFixCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task ToggleRadioAsync()
    {
        bool turnOn = _radioState != RadioState.On;
        IsRadioBusy = true;
        try
        {
            if (!await _bluetooth.SetRadioStateAsync(turnOn).ConfigureAwait(true))
            {
                ShowNotice(turnOn ? Strings.Get("Flyout_RadioOnFailed") : Strings.Get("Flyout_RadioOffFailed"));
            }
        }
        finally
        {
            IsRadioBusy = false;
            RadioState = _bluetooth.RadioState;

            // The switch flipped itself on click; snap it back to the real state if nothing changed.
            OnPropertyChanged(nameof(IsRadioOn));
        }
    }

    private void OnBluetoothDevicesChanged(object? sender, IReadOnlyList<BluetoothDeviceInfo> devices) =>
        _dispatcher.Post(() => ApplyBluetooth(devices));

    private void OnRadioStateChanged(object? sender, RadioState state) =>
        _dispatcher.Post(() =>
        {
            if (!_disposed)
            {
                RadioState = state;
            }
        });

    private void OnEndpointsChanged(object? sender, IReadOnlyList<AudioEndpointInfo> endpoints) =>
        _dispatcher.Post(() => ApplyEndpoints(endpoints));

    private void OnVolumeChanged(object? sender, VolumeChangedEventArgs e) =>
        _dispatcher.Post(() =>
        {
            if (_audioById.TryGetValue(e.EndpointId, out var vm))
            {
                vm.ApplyVolume(e.Volume, e.IsMuted);
            }
        });

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        foreach (var vm in _btById.Values)
        {
            vm.RefreshSettings();
        }

        foreach (var vm in _audioById.Values)
        {
            vm.RefreshSettings();
        }

        OnPropertyChanged(nameof(ShowVolumeSliders));
        OnPropertyChanged(nameof(IsOutputLinked));
        OnPropertyChanged(nameof(IsInputLinked));
        OnPropertyChanged(nameof(OutputLinkTip));
        OnPropertyChanged(nameof(InputLinkTip));
        OnPropertyChanged(nameof(ShowWifi));
        RebuildAll();
        RefreshSections();
    }
}
