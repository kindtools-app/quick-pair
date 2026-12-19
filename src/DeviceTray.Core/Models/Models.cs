namespace DeviceTray.Core.Models;

public enum DeviceKind
{
    Unknown,
    Headphones,
    Headset,
    Speaker,
    Microphone,
    Mouse,
    Keyboard,
    Gamepad,
    Pen,
    Phone,
    Computer,
    Watch,
    Car,
    Display,
}

public enum BluetoothTransport
{
    Classic,
    LowEnergy,
}

public enum AudioFlow
{
    Render,
    Capture,
}

public enum RadioState
{
    /// <summary>Not yet determined.</summary>
    Unknown,
    On,
    Off,

    /// <summary>Radio present but disabled by a hardware switch, airplane mode or policy.</summary>
    Disabled,

    /// <summary>No usable Bluetooth adapter (missing, or disabled in Device Manager).</summary>
    NotPresent,

    /// <summary>
    /// The adapter stopped answering while it was being turned on and Windows unloaded its driver (the radio then reads
    /// "disabled", but airplane mode is not the reason). Stays until the radio reports On or Off again.
    /// </summary>
    AdapterFailed,
}

/// <summary>Immutable snapshot of one paired Bluetooth device.</summary>
/// <param name="Id">Association endpoint id (stable for a pairing).</param>
/// <param name="HasAudio">True when Windows created audio endpoints for this device (connectable via kernel streaming).</param>
/// <param name="CanConnect">True when this app knows a way to connect/disconnect the device.</param>
public sealed record BluetoothDeviceInfo(
    string Id,
    string Name,
    DeviceKind Kind,
    BluetoothTransport Transport,
    bool IsConnected,
    int? BatteryPercent = null,
    bool HasAudio = false,
    bool CanConnect = false,
    Guid? ContainerId = null);

/// <summary>Immutable snapshot of one active audio endpoint.</summary>
/// <param name="Name">Endpoint name, e.g. "Speakers" or "Headphones".</param>
/// <param name="AdapterName">Interface/adapter name, e.g. "Realtek(R) Audio" or the Bluetooth device name.</param>
/// <param name="Volume">Master volume scalar, 0..1.</param>
public sealed record AudioEndpointInfo(
    string Id,
    string Name,
    string AdapterName,
    AudioFlow Flow,
    DeviceKind Kind,
    bool IsDefault,
    bool IsDefaultCommunications,
    float Volume,
    bool IsMuted,
    Guid? ContainerId = null)
{
    /// <summary>"Speakers (Realtek(R) Audio)" style name, as Windows shows it.</summary>
    public string FullName =>
        string.IsNullOrWhiteSpace(AdapterName) || string.Equals(AdapterName, Name, StringComparison.Ordinal)
            ? Name
            : $"{Name} ({AdapterName})";
}

/// <param name="KeptByWindows">
/// The request was refused because Windows itself keeps the device connected (e.g. a Bluetooth LE mouse held by the HID
/// driver): no app can change that, so the row explains it for longer instead of a plain failure.
/// </param>
public sealed record ConnectResult(bool Success, string? Error = null, bool KeptByWindows = false, bool NoAudioConnection = false)
{
    public static ConnectResult Ok { get; } = new(true);

    public static ConnectResult Fail(string error) => new(false, error);

    public static ConnectResult FailKeptByWindows(string error) => new(false, error, KeptByWindows: true);

    /// <summary>No audio endpoint of the device was found (also while Bluetooth is still starting).</summary>
    public static ConnectResult FailNoAudioConnection(string error) => new(false, error, NoAudioConnection: true);
}
