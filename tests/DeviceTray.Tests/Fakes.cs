using Kindtools.Common;
using System.Collections.Concurrent;
using DeviceTray.Core.Hotkeys;
using DeviceTray.Core.Models;
using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;

namespace DeviceTray.Tests;

internal sealed class FakeBluetoothService : IBluetoothService
{
    public event EventHandler<IReadOnlyList<BluetoothDeviceInfo>>? DevicesChanged;

    public event EventHandler<RadioState>? RadioStateChanged;

    public RadioState RadioState { get; set; } = RadioState.On;

    public IReadOnlyList<BluetoothDeviceInfo> Devices { get; set; } = [];

    public List<(string Id, bool Connect)> Requests { get; } = [];

    /// <summary>Result returned by Connect/Disconnect. Replace with a TaskCompletionSource-backed task to hold the request.</summary>
    public Func<string, bool, Task<ConnectResult>> Handler { get; set; } = (_, _) => Task.FromResult(ConnectResult.Ok);

    public Func<bool, Task<bool>> RadioHandler { get; set; } = _ => Task.FromResult(true);

    public bool Started { get; private set; }

    public bool Disposed { get; private set; }

    public void Start() => Started = true;

    public Task<ConnectResult> ConnectAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        Requests.Add((deviceId, true));
        return Handler(deviceId, true);
    }

    public Task<ConnectResult> DisconnectAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        Requests.Add((deviceId, false));
        return Handler(deviceId, false);
    }

    public Task<bool> SetRadioStateAsync(bool turnOn) => RadioHandler(turnOn);

    public void Publish(params BluetoothDeviceInfo[] devices)
    {
        Devices = devices;
        DevicesChanged?.Invoke(this, devices);
    }

    public void PublishRadio(RadioState state)
    {
        RadioState = state;
        RadioStateChanged?.Invoke(this, state);
    }

    public void Dispose() => Disposed = true;
}

internal sealed class FakeAudioService : IAudioService
{
    public event EventHandler<IReadOnlyList<AudioEndpointInfo>>? EndpointsChanged;

    public event EventHandler<VolumeChangedEventArgs>? VolumeChanged;

    public IReadOnlyList<AudioEndpointInfo> Endpoints { get; set; } = [];

    public List<string> DefaultRequests { get; } = [];

    public List<(string Id, float Volume)> VolumeRequests { get; } = [];

    public List<(string Id, bool Muted)> MuteRequests { get; } = [];

    public Exception? ThrowOnSetDefault { get; set; }

    public Exception? ThrowOnSetVolume { get; set; }

    public Exception? ThrowOnSetMute { get; set; }

    public void Start()
    {
    }

    public void SetDefault(string endpointId)
    {
        if (ThrowOnSetDefault is { } ex)
        {
            throw ex;
        }

        DefaultRequests.Add(endpointId);
    }

    public void SetVolume(string endpointId, float volume)
    {
        if (ThrowOnSetVolume is { } ex)
        {
            throw ex;
        }

        VolumeRequests.Add((endpointId, volume));
    }

    public void SetMute(string endpointId, bool muted)
    {
        if (ThrowOnSetMute is { } ex)
        {
            throw ex;
        }

        MuteRequests.Add((endpointId, muted));
    }

    public void Publish(params AudioEndpointInfo[] endpoints)
    {
        Endpoints = endpoints;
        EndpointsChanged?.Invoke(this, endpoints);
    }

    public void RaiseVolume(string id, float volume, bool muted) =>
        VolumeChanged?.Invoke(this, new VolumeChangedEventArgs(id, volume, muted));

    public void Dispose()
    {
    }
}

internal sealed class FakeWifiService : IWifiService
{
    public event EventHandler<RadioState>? StateChanged;

    public RadioState State { get; set; } = RadioState.On;

    public bool Started { get; private set; }

    public bool Succeed { get; set; } = true;

    public List<bool> Requests { get; } = [];

    public void Start() => Started = true;

    public Task<bool> SetStateAsync(bool turnOn)
    {
        Requests.Add(turnOn);
        if (Succeed)
        {
            State = turnOn ? RadioState.On : RadioState.Off;
        }

        return Task.FromResult(Succeed);
    }

    public void Raise(RadioState state)
    {
        State = state;
        StateChanged?.Invoke(this, state);
    }

    public void Dispose()
    {
    }
}

/// <summary>Queues posted work until <see cref="RunAll"/> – mimics the UI thread so tests can check marshalling.</summary>
internal sealed class QueueDispatcher : IUiDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new();

    public int Pending => _queue.Count;

    public bool CheckAccess() => false;

    public void Post(Action action) => _queue.Enqueue(action);

    public void RunAll()
    {
        while (_queue.TryDequeue(out var action))
        {
            action();
        }
    }
}

internal sealed class MemorySettingsStore : ISettingsStore
{
    public AppSettings Stored { get; set; } = new AppSettings().Normalize();

    public int SaveCount { get; private set; }

    public Exception? ThrowOnSave { get; set; }

    public AppSettings Load() => Stored.Clone();

    public void Save(AppSettings settings)
    {
        if (ThrowOnSave is { } ex)
        {
            throw ex;
        }

        SaveCount++;
        Stored = settings.Clone();
    }
}

internal sealed class FakeHotkeyRegistrar : IHotkeyRegistrar
{
    public event EventHandler<HotkeyAction>? Pressed;

    public Dictionary<HotkeyAction, Hotkey> Registered { get; } = [];

    /// <summary>Combinations "owned by another app".</summary>
    public HashSet<Hotkey> TakenBySystem { get; } = [];

    public HotkeyRegistrationResult Register(HotkeyAction action, Hotkey hotkey)
    {
        if (TakenBySystem.Contains(hotkey))
        {
            return HotkeyRegistrationResult.InUse;
        }

        Registered[action] = hotkey;
        return HotkeyRegistrationResult.Registered;
    }

    public void Unregister(HotkeyAction action) => Registered.Remove(action);

    public void Press(HotkeyAction action) => Pressed?.Invoke(this, action);
}

internal sealed class FakeStartup : IStartupRegistration
{
    public bool IsEnabled { get; private set; }

    public Exception? ThrowOnSet { get; set; }

    public void SetEnabled(bool enabled)
    {
        if (ThrowOnSet is { } ex)
        {
            throw ex;
        }

        IsEnabled = enabled;
    }
}

internal static class Devices
{
    public static BluetoothDeviceInfo Bt(string id, string name = "Headphones", bool connected = false, int? battery = null,
        DeviceKind kind = DeviceKind.Headphones, bool canConnect = true) =>
        new(id, name, kind, BluetoothTransport.Classic, connected, battery, HasAudio: true, CanConnect: canConnect, ContainerId: Guid.NewGuid());

    public static AudioEndpointInfo Out(string id, string name, bool isDefault = false, float volume = 0.5f, bool comms = false) =>
        new(id, name, "Adapter", AudioFlow.Render, DeviceKind.Speaker, isDefault, comms || isDefault, volume, false);

    public static AudioEndpointInfo In(string id, string name, bool isDefault = false) =>
        new(id, name, "Adapter", AudioFlow.Capture, DeviceKind.Microphone, isDefault, isDefault, 0.8f, false);
}

internal static class Wait
{
    /// <summary>Polls a condition set by thread-pool continuations (fake timers complete tasks asynchronously).</summary>
    public static async Task UntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Condition was not met in time.");
            }

            await Task.Delay(5);
        }
    }
}
