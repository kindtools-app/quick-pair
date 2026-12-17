using DeviceTray.Core.Localization;
using DeviceTray.Core.Models;
using DeviceTray.Core.Services;
using Kindtools.Common.Interop;

namespace DeviceTray.App.Services;

/// <summary>
/// <c>--demo</c>: made-up devices for screenshots and store listings. Nothing on the real system is read or changed.
/// </summary>
internal sealed class DemoBluetoothService : IBluetoothService
{
    private readonly Lock _gate = new();
    private List<BluetoothDeviceInfo> _devices =
    [
        new("demo-bt-headphones", "Studio Headphones", DeviceKind.Headphones, BluetoothTransport.Classic, IsConnected: true, BatteryPercent: 80, HasAudio: true, CanConnect: true),
        new("demo-bt-speaker", "Travel Speaker", DeviceKind.Speaker, BluetoothTransport.Classic, IsConnected: false, HasAudio: true, CanConnect: true),
        new("demo-bt-mouse", "Wireless Mouse", DeviceKind.Mouse, BluetoothTransport.LowEnergy, IsConnected: true, BatteryPercent: 55, CanConnect: true),
        new("demo-bt-keyboard", "Compact Keyboard", DeviceKind.Keyboard, BluetoothTransport.LowEnergy, IsConnected: false),
    ];

    public event EventHandler<IReadOnlyList<BluetoothDeviceInfo>>? DevicesChanged;

    public event EventHandler<RadioState>? RadioStateChanged;

    public RadioState RadioState { get; private set; } = RadioState.On;

    public IReadOnlyList<BluetoothDeviceInfo> Devices
    {
        get
        {
            lock (_gate)
            {
                return [.. _devices];
            }
        }
    }

    public void Start()
    {
        RadioStateChanged?.Invoke(this, RadioState);
        DevicesChanged?.Invoke(this, Devices);
    }

    public Task<ConnectResult> ConnectAsync(string deviceId, CancellationToken cancellationToken = default) => SetConnectedAsync(deviceId, true, cancellationToken);

    public Task<ConnectResult> DisconnectAsync(string deviceId, CancellationToken cancellationToken = default) => SetConnectedAsync(deviceId, false, cancellationToken);

    public Task<bool> SetRadioStateAsync(bool turnOn)
    {
        RadioState = turnOn ? RadioState.On : RadioState.Off;
        RadioStateChanged?.Invoke(this, RadioState);
        return Task.FromResult(true);
    }

    public void Dispose()
    {
    }

    private async Task<ConnectResult> SetConnectedAsync(string deviceId, bool connected, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        if (!connected && Devices.FirstOrDefault(d => d.Id == deviceId) is { Transport: BluetoothTransport.LowEnergy, Kind: DeviceKind.Mouse or DeviceKind.Keyboard })
        {
            // Like a real Bluetooth LE mouse or keyboard: Windows keeps it connected.
            return ConnectResult.FailKeptByWindows(Strings.Get("Bt_LeCantDisconnect"));
        }

        lock (_gate)
        {
            _devices = [.. _devices.Select(d => d.Id == deviceId ? d with { IsConnected = connected } : d)];
        }

        DevicesChanged?.Invoke(this, Devices);
        return ConnectResult.Ok;
    }
}

/// <inheritdoc cref="DemoBluetoothService"/>
internal sealed class DemoAudioService : IAudioService
{
    private readonly Lock _gate = new();
    private List<AudioEndpointInfo> _endpoints =
    [
        new("demo-out-speakers", "Speakers", "High Definition Audio Device", AudioFlow.Render, DeviceKind.Speaker, IsDefault: false, IsDefaultCommunications: false, Volume: 0.45f, IsMuted: false),
        new("demo-out-headphones", "Headphones", "Studio Headphones", AudioFlow.Render, DeviceKind.Headphones, IsDefault: true, IsDefaultCommunications: true, Volume: 0.7f, IsMuted: false),
        new("demo-out-monitor", "Monitor", "Display Audio", AudioFlow.Render, DeviceKind.Display, IsDefault: false, IsDefaultCommunications: false, Volume: 0.3f, IsMuted: true),
        new("demo-in-mic", "Microphone", "USB Microphone", AudioFlow.Capture, DeviceKind.Microphone, IsDefault: true, IsDefaultCommunications: true, Volume: 0.8f, IsMuted: false),
    ];

    public event EventHandler<IReadOnlyList<AudioEndpointInfo>>? EndpointsChanged;

    public event EventHandler<VolumeChangedEventArgs>? VolumeChanged;

    public IReadOnlyList<AudioEndpointInfo> Endpoints
    {
        get
        {
            lock (_gate)
            {
                return [.. _endpoints];
            }
        }
    }

    public void Start() => EndpointsChanged?.Invoke(this, Endpoints);

    public void SetDefault(string endpointId)
    {
        lock (_gate)
        {
            var flow = _endpoints.FirstOrDefault(e => e.Id == endpointId)?.Flow;
            _endpoints = [.. _endpoints.Select(e => e.Flow == flow ? e with { IsDefault = e.Id == endpointId, IsDefaultCommunications = e.Id == endpointId } : e)];
        }

        EndpointsChanged?.Invoke(this, Endpoints);
    }

    public void SetVolume(string endpointId, float volume) => Change(endpointId, e => e with { Volume = volume });

    public void SetMute(string endpointId, bool muted) => Change(endpointId, e => e with { IsMuted = muted });

    public void Dispose()
    {
    }

    private void Change(string endpointId, Func<AudioEndpointInfo, AudioEndpointInfo> change)
    {
        AudioEndpointInfo? changed = null;
        lock (_gate)
        {
            _endpoints = [.. _endpoints.Select(e => e.Id == endpointId ? changed = change(e) : e)];
        }

        if (changed is not null)
        {
            VolumeChanged?.Invoke(this, new VolumeChangedEventArgs(changed.Id, changed.Volume, changed.IsMuted));
        }
    }
}

/// <summary>Wi-Fi radio for --demo: starts on, the switch flips it after a short delay.</summary>
internal sealed class DemoWifiService : IWifiService
{
    public event EventHandler<RadioState>? StateChanged;

    public RadioState State { get; private set; } = RadioState.On;

    public void Start()
    {
    }

    public async Task<bool> SetStateAsync(bool turnOn)
    {
        await Task.Delay(300).ConfigureAwait(false);
        State = turnOn ? RadioState.On : RadioState.Off;
        StateChanged?.Invoke(this, State);
        return true;
    }

    public void Dispose()
    {
    }
}

/// <summary>Volume Leveler as shown on the screenshots (--demo); nothing is started.</summary>
internal sealed class DemoLevelerActions : ILevelerActions
{
    public static LevelerStatus Status { get; } = new(true, "Headphones", [
        new LevelerApp(@"C:\Demo\Spotify.exe", "Spotify", true, true, false, false, 0.8, -4),
        new LevelerApp(@"C:\Demo\Discord.exe", "Discord", true, true, true, false, 1.0, 3),
        new LevelerApp(@"C:\Demo\chrome.exe", "Google Chrome", true, false, false, false, 0.65, 0),
        new LevelerApp(@"C:\Demo\game.exe", "Steam game", false, true, false, false, 0.5, 0),
        new LevelerApp("#system", "System sounds", false, false, false, true, 0.4, 0),
    ]);

    public bool CanStart => true;

    public bool Start() => true;

    public Task<bool> ShowAsync() => Task.FromResult(true);

    public void OpenDownloadPage()
    {
    }
}
