using DeviceTray.Core.Localization;
using DeviceTray.Core.Models;
using DeviceTray.Core.Services;
using DeviceTray.Platform.Audio;
using WinRadioState = Windows.Devices.Radios.RadioState;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace DeviceTray.Platform.Bluetooth;

/// <summary>
/// Paired Bluetooth devices via two association-endpoint <see cref="DeviceWatcher"/>s (Classic and LE), the Bluetooth
/// radio via <see cref="Radio"/>, battery levels from the device-node property, and connect/disconnect through
/// <see cref="BluetoothAudioConnector"/> (audio devices, plus a Bluetooth link drop when profiles stay open) or a GATT
/// session (LE devices).
/// <para>Watcher callbacks run on thread-pool threads; all shared state is guarded by <c>_gate</c>.</para>
/// </summary>
public sealed class WinRtBluetoothService : IBluetoothService
{
    private static readonly TimeSpan PublishDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan BatteryInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan WatcherRestartDelay = TimeSpan.FromSeconds(3);

    /// <summary>How long the audio-profile disconnect gets before the whole Bluetooth link is dropped.</summary>
    private static readonly TimeSpan LinkDropDelay = TimeSpan.FromSeconds(4);

    /// <summary>How long a Bluetooth LE device gets to drop its link after our GATT session is closed.</summary>
    private static readonly TimeSpan LeDisconnectCheck = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Extra attempts to find the radio when the adapter just appeared or reading it failed: an adapter that was just
    /// enabled (e.g. in Device Manager) is often not ready yet, and without a retry the app would stay on "no adapter".
    /// </summary>
    /// <summary>
    /// After the radio turns on, the audio endpoints of paired devices take a few seconds to appear; a connect that finds
    /// none in this window says "still starting" instead of "this device has no Bluetooth audio".
    /// </summary>
    private static readonly TimeSpan RadioStartupWindow = TimeSpan.FromSeconds(20);

    /// <summary>A switch Windows takes longer than this to answer usually means the adapter is not responding.</summary>
    private static readonly TimeSpan SlowSwitch = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan[] RadioRetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10)];

    private readonly object _gate = new();
    private readonly BluetoothAudioConnector _audioConnector;
    private readonly Dictionary<string, DeviceInformation> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _battery = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LeConnection> _leConnections = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WatcherSlot> _watchers = [];
    private readonly Timer _publishTimer;
    private readonly Timer _batteryTimer;
    // Deliberately not disposed in Dispose: a radio toggle still awaiting it at exit would then fail in Release.
    // A SemaphoreSlim without AvailableWaitHandle holds no OS handle, so nothing leaks.
    private readonly SemaphoreSlim _radioLock = new(1, 1);
    private IReadOnlySet<Guid> _audioContainers = new HashSet<Guid>();
    private IReadOnlyList<BluetoothDeviceInfo> _snapshot = [];
    private HashSet<string> _connectedIds = new(StringComparer.OrdinalIgnoreCase);
    private DeviceWatcher? _adapterWatcher;
    private Radio? _radio;
    private Core.Models.RadioState _radioState = Core.Models.RadioState.Unknown;
    private bool _started;

    /// <summary>Environment.TickCount64 of the last "turn on" we sent, or of the radio last turning on (0 = never).</summary>
    private long _radioStartedAt;

    /// <summary>A "turn on" request is still waiting for Windows' answer.</summary>
    private volatile bool _turningOn;

    /// <summary>The radio went to "disabled" right after it was turned on: the adapter failed (see AdapterFailed).</summary>
    private volatile bool _adapterFailed;
    private int _radioInitGeneration;
    private volatile bool _disposed;

    public WinRtBluetoothService(BluetoothAudioConnector? audioConnector = null)
    {
        _audioConnector = audioConnector ?? new BluetoothAudioConnector();
        _publishTimer = new Timer(_ => Publish(), null, Timeout.Infinite, Timeout.Infinite);
        _batteryTimer = new Timer(_ => _ = RefreshBatteryAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public event EventHandler<IReadOnlyList<BluetoothDeviceInfo>>? DevicesChanged;

    public event EventHandler<Core.Models.RadioState>? RadioStateChanged;

    /// <summary>Unexpected failures, for logging.</summary>
    public event EventHandler<string>? Error;

    /// <summary>What the Bluetooth switch sent and what Windows answered, for the log.</summary>
    public event EventHandler<string>? Info;

    public Core.Models.RadioState RadioState => _radioState;

    public IReadOnlyList<BluetoothDeviceInfo> Devices => Volatile.Read(ref _snapshot);

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                return;
            }

            _started = true;
            _watchers.Add(new WatcherSlot(BluetoothDevice.GetDeviceSelectorFromPairingState(true)));
            _watchers.Add(new WatcherSlot(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)));
            foreach (var slot in _watchers)
            {
                StartWatcher(slot);
            }
        }

        _ = InitializeRadioWithRetriesAsync("start");
        StartAdapterWatcher();
        _batteryTimer.Change(TimeSpan.FromSeconds(2), BatteryInterval);
    }

    public async Task<ConnectResult> ConnectAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        var info = Find(deviceId);
        if (info is null)
        {
            return ConnectResult.Fail(Strings.Get("Bt_NotPaired"));
        }

        if (_radioState is Core.Models.RadioState.Off or Core.Models.RadioState.Disabled or Core.Models.RadioState.NotPresent or Core.Models.RadioState.AdapterFailed)
        {
            return ConnectResult.Fail(Strings.Get("Bt_TurnOnFirst"));
        }

        if ((info.HasAudio || DeviceClassifier.IsAudioKind(info.Kind)) && info.ContainerId is { } container)
        {
            var result = await Task.Run(() => _audioConnector.Connect(container), cancellationToken).ConfigureAwait(false);
            if (result.NoAudioConnection && IsRadioStarting())
            {
                result = ConnectResult.Fail(Strings.Get("Bt_StillStarting"));
            }

            Info?.Invoke(this, $"Connect \"{info.Name}\": audio profiles {Describe(result)}");
            return result;
        }

        if (info.Transport == BluetoothTransport.LowEnergy)
        {
            return await ConnectLowEnergyAsync(deviceId).ConfigureAwait(false);
        }

        return ConnectResult.Fail(Strings.Get("Bt_CantConnectKind"));
    }

    public async Task<ConnectResult> DisconnectAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        var info = Find(deviceId);
        if (info is null)
        {
            return ConnectResult.Fail(Strings.Get("Bt_NotPaired"));
        }

        if ((info.HasAudio || DeviceClassifier.IsAudioKind(info.Kind)) && info.ContainerId is { } container)
        {
            return await DisconnectAudioDeviceAsync(info, container, cancellationToken).ConfigureAwait(false);
        }

        if (info.Transport == BluetoothTransport.LowEnergy)
        {
            return await DisconnectLowEnergyAsync(info, cancellationToken).ConfigureAwait(false);
        }

        return ConnectResult.Fail(Strings.Get("Bt_CantDisconnectKind"));
    }

    /// <summary>
    /// Closes our own GATT session; Windows drops the LE link only when nothing else uses it. A device that Windows itself
    /// holds (a mouse or keyboard through the HID driver) stays connected: there is no app API to drop an LE link
    /// (IOCTL_BTH_DISCONNECT_DEVICE answers "not connected" for LE), so that is reported as kept by Windows.
    /// </summary>
    private async Task<ConnectResult> DisconnectLowEnergyAsync(BluetoothDeviceInfo info, CancellationToken cancellationToken)
    {
        LeConnection? connection;
        lock (_gate)
        {
            _leConnections.Remove(info.Id, out connection);
        }

        connection?.Dispose();
        if (await WaitUntilDisconnectedAsync(info.Id, LeDisconnectCheck, cancellationToken).ConfigureAwait(false))
        {
            Info?.Invoke(this, $"Disconnect \"{info.Name}\" (LE): disconnected");
            return ConnectResult.Ok;
        }

        Info?.Invoke(this, $"Disconnect \"{info.Name}\" (LE): still connected after {LeDisconnectCheck.TotalSeconds:0} s, kept by Windows{(connection is null ? string.Empty : " (our GATT session closed)")}");
        return ConnectResult.FailKeptByWindows(Strings.Get("Bt_LeCantDisconnect"));
    }

    /// <summary>
    /// First closes the audio profiles (like the Sound panel), then, if Windows still reports the device connected
    /// because the headset keeps another profile open, drops the whole Bluetooth link like Windows Settings does.
    /// </summary>
    private async Task<ConnectResult> DisconnectAudioDeviceAsync(BluetoothDeviceInfo info, Guid container, CancellationToken cancellationToken)
    {
        var audio = await Task.Run(() => _audioConnector.Disconnect(container), cancellationToken).ConfigureAwait(false);
        Info?.Invoke(this, $"Disconnect \"{info.Name}\": audio profiles {Describe(audio)}");
        if (info.Transport != BluetoothTransport.Classic)
        {
            return audio;
        }

        if (await WaitUntilDisconnectedAsync(info.Id, LinkDropDelay, cancellationToken).ConfigureAwait(false))
        {
            Info?.Invoke(this, $"Disconnect \"{info.Name}\": disconnected");
            return ConnectResult.Ok;
        }

        ulong? address;
        lock (_gate)
        {
            address = _devices.TryGetValue(info.Id, out var device) && device.Properties.TryGetValue(AepProperties.DeviceAddress, out var value)
                ? AepProperties.ParseAddress(value)
                : null;
        }

        if (address is not { } bthAddress)
        {
            Info?.Invoke(this, $"Disconnect \"{info.Name}\": still connected, no device address to drop the link");
            return audio;
        }

        int error = await Task.Run(() => BluetoothLinkInterop.Disconnect(bthAddress), cancellationToken).ConfigureAwait(false);
        Info?.Invoke(this, $"Disconnect \"{info.Name}\": still connected after {LinkDropDelay.TotalSeconds:0} s, Bluetooth link drop {(error == 0 ? "accepted" : $"refused (error {error})")}");
        return error == 0 || audio.Success ? ConnectResult.Ok : audio;
    }

    private async Task<bool> WaitUntilDisconnectedAsync(string deviceId, TimeSpan limit, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + limit;
        while (true)
        {
            if (Find(deviceId) is not { IsConnected: true })
            {
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
        }
    }

    private static string Describe(ConnectResult result) => result.Success ? "accepted" : "refused: " + result.Error;

    public async Task<bool> SetRadioStateAsync(bool turnOn)
    {
        var radio = _radio;
        var target = turnOn ? WinRadioState.On : WinRadioState.Off;
        if (radio is null)
        {
            Info?.Invoke(this, $"Bluetooth switch: {target} requested, but there is no radio");
            return false;
        }

        await _radioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // The switch shows the last state Windows reported. Read the real state again: if Windows already is
            // where the user wants it (the switch was out of date), only resync the switch and send nothing.
            var before = radio.State;
            if (before == target)
            {
                Info?.Invoke(this, $"Bluetooth switch: {target} requested, the radio already is {before}; nothing sent");
                UpdateRadioState(radio);
                return true;
            }

            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed)
            {
                Error?.Invoke(this, $"Bluetooth switch: radio access {access}");
                return false;
            }

            Info?.Invoke(this, $"Bluetooth switch: sending {target} (radio was {before})");
            var started = Environment.TickCount64;
            if (turnOn)
            {
                Volatile.Write(ref _radioStartedAt, started);
                _turningOn = true;
            }

            RadioAccessStatus status;
            try
            {
                status = await radio.SetStateAsync(target);
            }
            finally
            {
                _turningOn = false;
            }

            long took = Environment.TickCount64 - started;
            Info?.Invoke(this, $"Bluetooth switch: Windows answered {status} after {took} ms, radio now {radio.State}");
            if (took > SlowSwitch.TotalMilliseconds)
            {
                Info?.Invoke(this, "Bluetooth switch: Windows answered unusually slowly; the adapter may not be responding (System event log, source BTHUSB)");
            }

            UpdateRadioState(radio);
            return status == RadioAccessStatus.Allowed;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Error?.Invoke(this, $"Bluetooth switch: changing the radio to {target} failed: {Describe(ex)}");
            return false;
        }
        finally
        {
            _radioLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _publishTimer.Dispose();
        _batteryTimer.Dispose();
        List<WatcherSlot> watchers;
        List<LeConnection> connections;
        lock (_gate)
        {
            watchers = [.. _watchers];
            connections = [.. _leConnections.Values];
            _leConnections.Clear();
        }

        foreach (var slot in watchers)
        {
            StopWatcher(slot);
        }

        if (_adapterWatcher is { } adapterWatcher)
        {
            adapterWatcher.Added -= OnAdapterChanged;
            adapterWatcher.Removed -= OnAdapterRemoved;
            TryStop(adapterWatcher);
        }

        foreach (var connection in connections)
        {
            connection.Dispose();
        }

        if (_radio is { } radio)
        {
            radio.StateChanged -= OnRadioStateChanged;
        }
    }

    // ---- Device watchers ---------------------------------------------------------------------------------------

    private void StartWatcher(WatcherSlot slot)
    {
        var watcher = DeviceInformation.CreateWatcher(slot.Selector, AepProperties.Requested, DeviceInformationKind.AssociationEndpoint);
        watcher.Added += OnAdded;
        watcher.Updated += OnUpdated;
        watcher.Removed += OnRemoved;
        watcher.EnumerationCompleted += OnEnumerationCompleted;
        watcher.Stopped += OnStopped;
        lock (_gate)
        {
            slot.Watcher = watcher;
        }

        try
        {
            watcher.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Error?.Invoke(this, "Could not start the Bluetooth device watcher: " + ex.Message);
            ScheduleRestart(slot);
        }
    }

    private void StopWatcher(WatcherSlot slot)
    {
        DeviceWatcher? watcher;
        lock (_gate)
        {
            // taken and cleared in one step: Dispose and a watcher's own Stopped event can both get here
            watcher = slot.Watcher;
            slot.Watcher = null;
        }

        if (watcher is null)
        {
            return;
        }

        watcher.Added -= OnAdded;
        watcher.Updated -= OnUpdated;
        watcher.Removed -= OnRemoved;
        watcher.EnumerationCompleted -= OnEnumerationCompleted;
        watcher.Stopped -= OnStopped;
        TryStop(watcher);
    }

    private static void TryStop(DeviceWatcher watcher)
    {
        try
        {
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
            {
                watcher.Stop();
            }
        }
        catch (InvalidOperationException)
        {
            // Already stopping.
        }
    }

    private void OnAdded(DeviceWatcher sender, DeviceInformation info)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _devices[info.Id] = info;
            foreach (var slot in _watchers)
            {
                slot.Stale?.Remove(info.Id);
            }
        }

        SchedulePublish();
    }

    private void OnUpdated(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        lock (_gate)
        {
            if (_disposed || !_devices.TryGetValue(update.Id, out var info))
            {
                return;
            }

            info.Update(update);
        }

        SchedulePublish();
    }

    private void OnRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        LeConnection? connection;
        lock (_gate)
        {
            _devices.Remove(update.Id);
            _battery.Remove(update.Id);
            _leConnections.Remove(update.Id, out connection);
        }

        connection?.Dispose();
        SchedulePublish();
    }

    private void OnEnumerationCompleted(DeviceWatcher sender, object args)
    {
        lock (_gate)
        {
            var slot = _watchers.FirstOrDefault(s => ReferenceEquals(s.Watcher, sender));
            if (slot?.Stale is { } stale)
            {
                foreach (var id in stale)
                {
                    _devices.Remove(id);
                    _battery.Remove(id);
                }

                slot.Stale = null;
            }
        }

        SchedulePublish();
    }

    /// <summary>
    /// Watchers stop on their own when aborted (e.g. Bluetooth stack restart, sleep/resume, adapter unplugged).
    /// Restart them; devices they reported stay listed until the new watcher says otherwise.
    /// </summary>
    private void OnStopped(DeviceWatcher sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        WatcherSlot? slot;
        lock (_gate)
        {
            slot = _watchers.FirstOrDefault(s => ReferenceEquals(s.Watcher, sender));
        }

        if (slot is not null)
        {
            StopWatcher(slot);
            ScheduleRestart(slot);
        }
    }

    private void ScheduleRestart(WatcherSlot slot)
    {
        _ = Task.Delay(WatcherRestartDelay).ContinueWith(
            _ =>
            {
                // checked and reserved under the lock: two restarts due at once must not start two watchers
                lock (_gate)
                {
                    if (_disposed || slot.Watcher is not null || slot.Restarting)
                    {
                        return;
                    }

                    slot.Restarting = true;

                    // Entries from the previous run stay visible until the new run finishes enumerating;
                    // whatever it does not report again is dropped in OnEnumerationCompleted.
                    slot.Stale = new HashSet<string>(_devices.Keys.Where(slot.Owns), StringComparer.OrdinalIgnoreCase);
                }

                try
                {
                    StartWatcher(slot);
                }
                finally
                {
                    lock (_gate)
                    {
                        slot.Restarting = false;
                    }
                }
            },
            TaskScheduler.Default);
    }

    private void SchedulePublish()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _publishTimer.Change(PublishDelay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Publish()
    {
        if (_disposed)
        {
            return;
        }

        IReadOnlySet<Guid> audio;
        try
        {
            audio = _audioConnector.GetAudioContainerIds();
            _audioContainers = audio;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidCastException)
        {
            audio = _audioContainers;
            Error?.Invoke(this, "Reading audio endpoints failed: " + ex.Message);
        }

        bool radioOff = _radioState is Core.Models.RadioState.Off or Core.Models.RadioState.Disabled
            or Core.Models.RadioState.AdapterFailed or Core.Models.RadioState.NotPresent;
        List<BluetoothDeviceInfo> list;
        bool newlyConnected;
        lock (_gate)
        {
            list = new List<BluetoothDeviceInfo>(_devices.Count);
            foreach (var d in _devices.Values)
            {
                int? battery = _battery.TryGetValue(d.Id, out var b) ? b : null;
                var info = AepProperties.ToInfo(d.Id, d.Name, ToDictionary(d.Properties), audio, battery);

                // With the radio off nothing can be connected, but Windows does not always send the "disconnected"
                // update (e.g. when the link was still closing as the radio went off), so the device stayed "connected".
                list.Add(radioOff && info.IsConnected ? info with { IsConnected = false } : info);
            }

            var connected = new HashSet<string>(list.Where(i => i.IsConnected).Select(i => i.Id), StringComparer.OrdinalIgnoreCase);
            newlyConnected = connected.Except(_connectedIds).Any();
            _connectedIds = connected;
            Volatile.Write(ref _snapshot, list);
        }

        DevicesChanged?.Invoke(this, list);
        if (newlyConnected)
        {
            // Headsets report battery a few seconds after the hands-free link comes up.
            _ = Task.Delay(TimeSpan.FromSeconds(4)).ContinueWith(_ => RefreshBatteryAsync(), TaskScheduler.Default);
        }
    }

    private static Dictionary<string, object?> ToDictionary(IReadOnlyDictionary<string, object> properties)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in properties)
        {
            dict[kv.Key] = kv.Value;
        }

        return dict;
    }

    private BluetoothDeviceInfo? Find(string id) =>
        Devices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    // ---- Battery ----------------------------------------------------------------------------------------------

    private async Task RefreshBatteryAsync()
    {
        if (_disposed)
        {
            return;
        }

        var connected = Devices.Where(d => d.IsConnected && d.ContainerId is not null).ToList();
        bool changed = false;
        foreach (var device in connected)
        {
            int? level = await ReadBatteryAsync(device.ContainerId!.Value).ConfigureAwait(false);
            lock (_gate)
            {
                if (level is { } l)
                {
                    changed |= !_battery.TryGetValue(device.Id, out var old) || old != l;
                    _battery[device.Id] = l;
                }
                else
                {
                    changed |= _battery.Remove(device.Id);
                }
            }
        }

        if (changed)
        {
            SchedulePublish();
        }
    }

    internal async Task<int?> ReadBatteryAsync(Guid containerId)
    {
        try
        {
            string aqs = $"{AepProperties.DeviceContainerId}:=\"{{{containerId}}}\"";
            var nodes = await DeviceInformation.FindAllAsync(aqs, [AepProperties.BatteryLevel], DeviceInformationKind.Device);
            foreach (var node in nodes)
            {
                if (node.Properties.TryGetValue(AepProperties.BatteryLevel, out var value) && AepProperties.AsInt(value) is { } level and >= 0 and <= 100)
                {
                    return level;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Error?.Invoke(this, "Reading battery failed: " + ex.Message);
        }

        return null;
    }

    // ---- Low Energy connect --------------------------------------------------------------------------------------

    private async Task<ConnectResult> ConnectLowEnergyAsync(string deviceId)
    {
        try
        {
            var device = await BluetoothLEDevice.FromIdAsync(deviceId);
            if (device is null)
            {
                return ConnectResult.Fail(Strings.Get("Bt_CouldNotOpen"));
            }

            var session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId);
            session.MaintainConnection = true;
            LeConnection? old;
            lock (_gate)
            {
                _leConnections.Remove(deviceId, out old);
                _leConnections[deviceId] = new LeConnection(device, session);
            }

            old?.Dispose();

            // Touching GATT starts the connection attempt immediately.
            _ = device.GetGattServicesAsync(BluetoothCacheMode.Uncached);
            return ConnectResult.Ok;
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ConnectResult.Fail(ex.Message);
        }
    }

    private sealed class LeConnection(BluetoothLEDevice device, GattSession session) : IDisposable
    {
        public void Dispose()
        {
            session.MaintainConnection = false;
            session.Dispose();
            device.Dispose();
        }
    }

    // ---- Radio ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Looks for the radio now and, while none is found, again after <see cref="RadioRetryDelays"/>. A newer call
    /// (another adapter event) takes over from an older one.
    /// </summary>
    private async Task InitializeRadioWithRetriesAsync(string reason)
    {
        int generation = Interlocked.Increment(ref _radioInitGeneration);
        if (await InitializeRadioAsync(reason).ConfigureAwait(false))
        {
            return;
        }

        foreach (var delay in RadioRetryDelays)
        {
            await Task.Delay(delay).ConfigureAwait(false);
            if (_disposed || generation != Volatile.Read(ref _radioInitGeneration))
            {
                return;
            }

            if (await InitializeRadioAsync($"{reason}, retry after {delay.TotalSeconds:0} s").ConfigureAwait(false))
            {
                Info?.Invoke(this, $"Bluetooth radio found ({reason}, retry after {delay.TotalSeconds:0} s)");
                return;
            }
        }
    }

    /// <returns>True when a radio was found.</returns>
    private async Task<bool> InitializeRadioAsync(string reason)
    {
        await _radioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return true;
            }

            Radio? radio = null;
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is not null)
            {
                await Radio.RequestAccessAsync();
                radio = await adapter.GetRadioAsync();
            }

            if (_radio is { } old && !ReferenceEquals(old, radio))
            {
                old.StateChanged -= OnRadioStateChanged;
            }

            _radio = radio;
            if (radio is null)
            {
                SetRadioState(Core.Models.RadioState.NotPresent);
                return false;
            }

            radio.StateChanged -= OnRadioStateChanged;
            radio.StateChanged += OnRadioStateChanged;
            UpdateRadioState(radio);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Error?.Invoke(this, $"Bluetooth radio unavailable ({reason}): {Describe(ex)}");
            SetRadioState(Core.Models.RadioState.NotPresent);
            return false;
        }
        finally
        {
            _radioLock.Release();
        }
    }

    private void StartAdapterWatcher()
    {
        try
        {
            _adapterWatcher = DeviceInformation.CreateWatcher(BluetoothAdapter.GetDeviceSelector());
            _adapterWatcher.Added += OnAdapterChanged;
            _adapterWatcher.Removed += OnAdapterRemoved;
            _adapterWatcher.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Error?.Invoke(this, "Could not watch Bluetooth adapters: " + ex.Message);
        }
    }

    private void OnAdapterChanged(DeviceWatcher sender, DeviceInformation args) => _ = InitializeRadioWithRetriesAsync("adapter added");

    private void OnAdapterRemoved(DeviceWatcher sender, DeviceInformationUpdate args) => _ = InitializeRadioWithRetriesAsync("adapter removed");

    private void OnRadioStateChanged(Radio sender, object args)
    {
        var before = _radioState;
        UpdateRadioState(sender);
        if (before != _radioState)
        {
            Info?.Invoke(this, $"Bluetooth radio is now {_radioState}");
        }
    }

    private static string Describe(Exception ex) =>
        $"{ex.GetType().Name} 0x{ex.HResult:X8}{(string.IsNullOrWhiteSpace(ex.Message) ? string.Empty : " " + ex.Message.Trim())}";

    private void UpdateRadioState(Radio radio) => SetRadioState(MapRadioState(radio.State));

    /// <summary>
    /// Windows' state, except that "disabled" right after the radio was turned on (and from then on, until it reads
    /// On or Off again) means the adapter failed, not airplane mode.
    /// </summary>
    private Core.Models.RadioState MapRadioState(WinRadioState state)
    {
        switch (state)
        {
            case WinRadioState.On:
                _adapterFailed = false;
                if (_radioState is Core.Models.RadioState.Off or Core.Models.RadioState.Disabled or Core.Models.RadioState.AdapterFailed && !_turningOn)
                {
                    Volatile.Write(ref _radioStartedAt, Environment.TickCount64);
                }

                return Core.Models.RadioState.On;
            case WinRadioState.Off:
                _adapterFailed = false;
                return Core.Models.RadioState.Off;
            case WinRadioState.Disabled:
                if (!_adapterFailed && IsRadioStarting())
                {
                    _adapterFailed = true;
                    Info?.Invoke(this, "Bluetooth radio became disabled while turning on: the adapter stopped responding");
                }

                return _adapterFailed ? Core.Models.RadioState.AdapterFailed : Core.Models.RadioState.Disabled;
            default:
                return Core.Models.RadioState.Unknown;
        }
    }

    private TimeSpan SinceRadioStarted()
    {
        long at = Volatile.Read(ref _radioStartedAt);
        return at == 0 ? TimeSpan.MaxValue : TimeSpan.FromMilliseconds(Environment.TickCount64 - at);
    }

    /// <summary>A "turn on" is waiting for Windows, or the radio turned on only moments ago.</summary>
    private bool IsRadioStarting() => _turningOn || SinceRadioStarted() < RadioStartupWindow;

    private void SetRadioState(Core.Models.RadioState state)
    {
        bool checkAdapter = false;
        if (state is Core.Models.RadioState.Disabled or Core.Models.RadioState.NotPresent)
        {
            if (_adapterFailed)
            {
                state = Core.Models.RadioState.AdapterFailed;
            }
            else
            {
                checkAdapter = _radioState is not (Core.Models.RadioState.Disabled or Core.Models.RadioState.NotPresent);
            }
        }

        if (_disposed || _radioState == state)
        {
            return;
        }

        _radioState = state;
        RadioStateChanged?.Invoke(this, state);
        SchedulePublish(); // "connected" is shown only while the radio is on
        if (checkAdapter)
        {
            _ = CheckAdapterHealthAsync(); // after the state is stored: the check only runs while the radio stays off
        }
    }

    /// <summary>The Bluetooth device class; its USB or PCI node is the adapter itself.</summary>
    private const string BluetoothClassAqs = "System.Devices.ClassGuid:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\"";

    /// <summary>Device Manager problem codes that are not a failure: disabled by the user (22), not present (24, 45).</summary>
    private static readonly HashSet<uint> NotAFailure = [0, 22, 24, 45];

    private static readonly TimeSpan[] AdapterHealthChecks = [TimeSpan.Zero, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    /// <summary>
    /// The radio reads "disabled" or vanished: when the adapter's own device node is in error (Windows unloaded its driver,
    /// e.g. after it stopped responding around sleep), say so instead of pointing at airplane mode. Windows marks the node up to a
    /// minute after the radio state changes (once the driver gives up), hence the repeated checks over two minutes.
    /// </summary>
    private async Task CheckAdapterHealthAsync()
    {
        foreach (var delay in AdapterHealthChecks)
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay).ConfigureAwait(false);
            }

            if (_disposed || _adapterFailed || _radioState is not (Core.Models.RadioState.Disabled or Core.Models.RadioState.NotPresent))
            {
                return;
            }

            if (await FindFailedAdapterAsync().ConfigureAwait(false) is { } failed)
            {
                _adapterFailed = true;
                Info?.Invoke(this, $"Bluetooth adapter {failed.Name} is in error (Device Manager problem code {failed.Code}): the adapter stopped responding");
                SetRadioState(_radioState);
                return;
            }
        }
    }

    private static async Task<(string Name, uint Code)?> FindFailedAdapterAsync()
    {
        try
        {
            var nodes = await DeviceInformation.FindAllAsync(BluetoothClassAqs, [], DeviceInformationKind.Device);
            foreach (var node in nodes)
            {
                bool isAdapter = node.Id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)
                    || node.Id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase);
                if (isAdapter && DevNodeStatus.GetProblemCode(node.Id) is { } code && !NotAFailure.Contains(code))
                {
                    return (node.Name, code);
                }
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private sealed class WatcherSlot(string selector)
    {
        public string Selector { get; } = selector;

        public DeviceWatcher? Watcher { get; set; }

        /// <summary>A restart is starting a new watcher right now (guarded by <c>_gate</c>).</summary>
        public bool Restarting { get; set; }

        /// <summary>Ids reported by the previous (aborted) run and not yet seen again.</summary>
        public HashSet<string>? Stale { get; set; }

        public bool IsLowEnergy { get; } = selector.Contains("BB7BB05E", StringComparison.OrdinalIgnoreCase);

        public bool Owns(string id) => AepProperties.IsLowEnergyId(id) == IsLowEnergy;
    }
}
