using DeviceTray.Core.Localization;
using DeviceTray.Core.Models;
using DeviceTray.Core.Mvvm;
using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;

namespace DeviceTray.Core.ViewModels;

/// <summary>One playback or recording endpoint row.</summary>
public sealed class AudioDeviceViewModel : DeviceItemViewModel
{
    private readonly IAudioService _service;
    private readonly Action<string>? _reportError;
    private AudioEndpointInfo _info;
    private double _volume;
    private bool _isMuted;
    private bool _applyingLinked;
    private double? _linkedPosition;

    public AudioDeviceViewModel(AudioEndpointInfo info, IAudioService service, SettingsManager settings, Action<string>? reportError = null)
        : base(info.Id, info.Name, settings)
    {
        _info = info;
        _service = service;
        _reportError = reportError;
        _volume = ToPercent(info.Volume);
        _isMuted = info.IsMuted;
        SetDefaultCommand = new RelayCommand(SetAsDefault, () => !IsDefault);
        ToggleMuteCommand = new RelayCommand(() => IsMuted = !IsMuted);
        ToggleAutoSwitchCommand = new RelayCommand(() => Settings.SetAutoSwitch(Id, !IsAutoSwitch), () => Flow == AudioFlow.Render);
    }

    /// <summary>Raised after the user picked this device as default (for the cycle notification / tooltip).</summary>
    public event EventHandler? DefaultRequested;

    /// <summary>Raised when the volume was changed through <see cref="Volume"/> (the slider), with the change in percent points.
    /// Not raised for outside changes or for <see cref="ApplyLinkedChange"/>.</summary>
    public event EventHandler<double>? UserVolumeChanged;

    public AudioEndpointInfo Info => _info;

    public AudioFlow Flow => _info.Flow;

    public bool IsOutput => _info.Flow == AudioFlow.Render;

    public string AdapterName => _info.AdapterName;

    public string Glyph => DeviceGlyphs.For(_info.Kind);

    public bool IsDefault => _info.IsDefault;

    public bool IsDefaultCommunications => _info.IsDefaultCommunications;

    /// <summary>Shown when the communications default differs from the main default.</summary>
    public bool IsCommunicationsOnly => _info.IsDefaultCommunications && !_info.IsDefault;

    public bool IsAutoSwitch => Settings.IsAutoSwitch(Id);

    public string AutoSwitchMenuText => IsAutoSwitch ? Strings.Get("Audio_AutoSwitchOff") : Strings.Get("Audio_AutoSwitchOn");

    public string Subtitle
    {
        get
        {
            if (IsCommunicationsOnly)
            {
                return string.IsNullOrEmpty(AdapterName) ? Strings.Get("Audio_DefaultForCalls") : Strings.Format("Audio_AdapterDefaultForCalls", AdapterName);
            }

            return AdapterName;
        }
    }

    /// <summary>Volume in percent (0..100), bound to the slider.</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            double clamped = Math.Clamp(Math.Round(value), 0, 100);
            double previous = _volume;
            if (SetProperty(ref _volume, clamped))
            {
                OnPropertyChanged(nameof(VolumeText));
                OnPropertyChanged(nameof(VolumeGlyph));
                if (!Try(() => _service.SetVolume(Id, (float)(clamped / 100.0)), "Audio_ErrorVolume"))
                {
                    _volume = previous; // show what is really set
                    _linkedPosition = null;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(VolumeText));
                    OnPropertyChanged(nameof(VolumeGlyph));
                    return;
                }

                if (!_applyingLinked)
                {
                    _linkedPosition = null;
                    if (IsOutput && clamped > 0)
                    {
                        IsMuted = false; // like Windows; a microphone never turns on by itself
                    }

                    UserVolumeChanged?.Invoke(this, clamped - previous);
                }
            }
        }
    }

    public string VolumeText => $"{(int)_volume}";

    /// <summary>Accessible name of the volume slider.</summary>
    public string VolumeLabel => Strings.Format("Audio_VolumeOf", DisplayName);

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (value == _isMuted)
            {
                return;
            }

            // Only what Windows accepted is shown: a microphone that is still on must never look muted.
            if (Try(() => _service.SetMute(Id, value), value ? "Audio_ErrorMute" : "Audio_ErrorUnmute"))
            {
                _isMuted = value;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeGlyph));
        }
    }

    public string VolumeGlyph => Flow == AudioFlow.Capture
        ? (_isMuted ? DeviceGlyphs.MicOff : "")
        : _isMuted ? DeviceGlyphs.Mute : _volume switch
        {
            <= 0 => "",
            < 34 => "",
            < 67 => "",
            _ => "",
        };

    public RelayCommand SetDefaultCommand { get; }

    public RelayCommand ToggleMuteCommand { get; }

    public RelayCommand ToggleAutoSwitchCommand { get; }

    public void SetAsDefault()
    {
        if (!IsDefault)
        {
            RequestDefault();
        }
    }

    /// <summary>Asks Windows even when this device is still shown as the default: another request may be on its way.</summary>
    /// <returns>False when Windows refused (the error is already reported).</returns>
    public bool RequestDefault()
    {
        if (!Try(() => _service.SetDefault(Id), "Audio_ErrorDefault"))
        {
            return false;
        }

        DefaultRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Moves the volume by <paramref name="delta"/> points because a linked slider moved (clamped to 0..100). The place
    /// beyond the end is remembered, so sliders pulled down to 0 and back keep the distance they had.
    /// </summary>
    public void ApplyLinkedChange(double delta)
    {
        _applyingLinked = true;
        try
        {
            double position = Math.Clamp((_linkedPosition ?? _volume) + delta, -100, 200);
            _linkedPosition = position;
            Volume = position;
        }
        finally
        {
            _applyingLinked = false;
        }
    }

    public void Update(AudioEndpointInfo info)
    {
        var old = _info;
        _info = info;
        OriginalName = info.Name;
        ApplyVolume(info.Volume, info.IsMuted);
        if (old.IsDefault != info.IsDefault || old.IsDefaultCommunications != info.IsDefaultCommunications)
        {
            OnPropertyChanged(nameof(IsDefault));
            OnPropertyChanged(nameof(IsDefaultCommunications));
            OnPropertyChanged(nameof(IsCommunicationsOnly));
            SetDefaultCommand.RaiseCanExecuteChanged();
        }

        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(AdapterName));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Glyph));
    }

    /// <summary>Volume/mute changed outside the app (keyboard keys, Windows mixer...). Does not echo back to the service.</summary>
    public void ApplyVolume(float volume, bool muted)
    {
        double percent = ToPercent(volume);
        if (Math.Abs(percent - _volume) >= 0.5)
        {
            _volume = percent;
            _linkedPosition = null;
            OnPropertyChanged(nameof(Volume));
            OnPropertyChanged(nameof(VolumeText));
            OnPropertyChanged(nameof(VolumeGlyph));
        }

        if (muted != _isMuted)
        {
            _isMuted = muted;
            OnPropertyChanged(nameof(IsMuted));
            OnPropertyChanged(nameof(VolumeGlyph));
        }
    }

    public override void RefreshSettings()
    {
        base.RefreshSettings();
        OnPropertyChanged(nameof(VolumeLabel));
        OnPropertyChanged(nameof(IsAutoSwitch));
        OnPropertyChanged(nameof(AutoSwitchMenuText));
    }

    /// <param name="errorKey">Resource with {0} = device name, {1} = reason.</param>
    private bool Try(Action action, string errorKey)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentException)
        {
            _reportError?.Invoke(Strings.Format(errorKey, DisplayName, ex.Message));
            return false;
        }
    }

    private static double ToPercent(float scalar) => Math.Round(Math.Clamp(scalar, 0f, 1f) * 100.0);
}
