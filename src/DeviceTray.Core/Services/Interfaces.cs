using DeviceTray.Core.Models;

namespace DeviceTray.Core.Services;

public enum UsbPowerResult
{
    Done,

    /// <summary>The user declined the administrator prompt; nothing changed.</summary>
    Cancelled,
    Failed,
}

/// <summary>
/// "USB selective suspend" in the Windows power plan. Some Bluetooth adapters (seen with Intel AX200) do not wake up
/// after Windows suspends their USB port and then fail when Bluetooth is turned on.
/// </summary>
public interface IUsbPowerSettings
{
    /// <summary>Whether selective suspend is on for mains power; null when it cannot be read.</summary>
    bool? IsSelectiveSuspendOnAc { get; }

    /// <summary>Turns it off for mains power only (asks for administrator permission).</summary>
    Task<UsbPowerResult> DisableSelectiveSuspendOnAcAsync();
}

/// <summary>Paired Bluetooth devices and the Bluetooth radio. Events may be raised on any thread.</summary>
public interface IBluetoothService : IDisposable
{
    /// <summary>Raised with a full snapshot whenever any device changes.</summary>
    event EventHandler<IReadOnlyList<BluetoothDeviceInfo>>? DevicesChanged;

    event EventHandler<RadioState>? RadioStateChanged;

    RadioState RadioState { get; }

    IReadOnlyList<BluetoothDeviceInfo> Devices { get; }

    void Start();

    /// <summary>
    /// Requests a connection. Success means the request was accepted by the stack;
    /// the real state arrives later via <see cref="DevicesChanged"/>.
    /// </summary>
    Task<ConnectResult> ConnectAsync(string deviceId, CancellationToken cancellationToken = default);

    Task<ConnectResult> DisconnectAsync(string deviceId, CancellationToken cancellationToken = default);

    Task<bool> SetRadioStateAsync(bool turnOn);
}

/// <summary>The Wi-Fi radio (on/off). Events may be raised on any thread.</summary>
public interface IWifiService : IDisposable
{
    event EventHandler<RadioState>? StateChanged;

    RadioState State { get; }

    void Start();

    Task<bool> SetStateAsync(bool turnOn);
}

/// <summary>Active audio endpoints. Events may be raised on any thread.</summary>
public interface IAudioService : IDisposable
{
    /// <summary>Raised with a full snapshot when endpoints are added/removed, defaults change or names change.</summary>
    event EventHandler<IReadOnlyList<AudioEndpointInfo>>? EndpointsChanged;

    /// <summary>Raised when an endpoint's volume or mute state changes outside this app.</summary>
    event EventHandler<VolumeChangedEventArgs>? VolumeChanged;

    IReadOnlyList<AudioEndpointInfo> Endpoints { get; }

    void Start();

    /// <summary>Makes the endpoint the default for all roles (console, multimedia, communications).</summary>
    void SetDefault(string endpointId);

    void SetVolume(string endpointId, float volume);

    void SetMute(string endpointId, bool muted);
}

public sealed class VolumeChangedEventArgs(string endpointId, float volume, bool isMuted) : EventArgs
{
    public string EndpointId { get; } = endpointId;

    public float Volume { get; } = volume;

    public bool IsMuted { get; } = isMuted;
}

/// <summary>Marshals work onto the UI thread.</summary>
/// <summary>Starting and showing Kindtools Volume Leveler (the flyout's "Apps" section).</summary>
public interface ILevelerActions
{
    /// <summary>Quick Pair knows how to start the Leveler (it has seen it before, or it starts with Windows).</summary>
    bool CanStart { get; }

    /// <summary>Starts the Leveler; false when that failed.</summary>
    bool Start();

    /// <summary>Brings the running Leveler's window to the front, or starts it; false when neither worked.</summary>
    Task<bool> ShowAsync();

    /// <summary>Opens the Leveler's download page.</summary>
    void OpenDownloadPage();
}

public interface IUiDispatcher
{
    bool CheckAccess();

    void Post(Action action);
}

/// <summary>Runs <paramref name="action"/> inline (tests, or when already on the UI thread).</summary>
public sealed class InlineDispatcher : IUiDispatcher
{
    public bool CheckAccess() => true;

    public void Post(Action action) => action();
}

