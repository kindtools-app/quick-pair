using System.Runtime.InteropServices;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Models;
using DeviceTray.Core.Services;
using DeviceTray.Platform.Interop;

namespace DeviceTray.Platform.Audio;

/// <summary>
/// <see cref="IAudioService"/> on top of Core Audio (MMDevice API). All COM work happens on MTA threads.
/// Endpoint notifications are debounced (bursts of 5-20 notifications are normal when a headset connects).
/// </summary>
public sealed class CoreAudioService : IAudioService
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(150);

    // _gate guards the fields below and is only held briefly. _refresh serialises Refresh (the slow COM
    // enumeration runs under it, not under _gate, so slider moves never wait for a slow Bluetooth driver)
    // and Dispose. Lock order: _refresh before _gate.
    private readonly object _gate = new();
    private readonly object _refresh = new();
    private readonly LatestWins<float> _volumeWriter;
    private readonly Dictionary<string, VolumeControl> _volumes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Guid _eventContext = Guid.NewGuid();
    private readonly Timer _refreshTimer;
    private IMMDeviceEnumerator? _enumerator;
    private NotificationClient? _client;
    private IReadOnlyList<AudioEndpointInfo> _endpoints = [];
    private bool _disposed;

    public CoreAudioService()
    {
        _refreshTimer = new Timer(_ => SafeRefresh(), null, Timeout.Infinite, Timeout.Infinite);
        _volumeWriter = new LatestWins<float>(ApplyVolume, (id, ex) => Error?.Invoke(this, "Volume change failed: " + ex.Message));
    }

    public event EventHandler<IReadOnlyList<AudioEndpointInfo>>? EndpointsChanged;

    public event EventHandler<VolumeChangedEventArgs>? VolumeChanged;

    /// <summary>Raised for unexpected failures (for logging).</summary>
    public event EventHandler<string>? Error;

    public IReadOnlyList<AudioEndpointInfo> Endpoints => Volatile.Read(ref _endpoints);

    public void Start()
    {
        Mta.Run(() =>
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_enumerator is not null)
                {
                    return;
                }

                _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCoClass();
                _client = new NotificationClient(this);
                int hr = _enumerator.RegisterEndpointNotificationCallback(_client);
                if (!HResult.Succeeded(hr))
                {
                    Error?.Invoke(this, "Could not subscribe to audio device changes: " + EndpointReader.Describe(hr));
                }
            }

            SafeRefresh();
        });
    }

    public void SetDefault(string endpointId)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpointId);
        Mta.Run(() =>
        {
            var policy = (IPolicyConfig)new PolicyConfigClientCoClass();
            try
            {
                foreach (var role in new[] { ERole.Console, ERole.Multimedia, ERole.Communications })
                {
                    int hr = policy.SetDefaultEndpoint(endpointId, role);
                    if (!HResult.Succeeded(hr))
                    {
                        throw new InvalidOperationException(EndpointReader.Describe(hr));
                    }
                }
            }
            finally
            {
                ComObjects.Release(policy);
            }
        });
        ScheduleRefresh();
    }

    /// <summary>
    /// Returns at once: the level is set on a background (MTA) thread, and while one is being set newer ones replace
    /// each other (a slider drag). A device that has just disappeared is skipped quietly (the list refresh removes its
    /// row a moment later, no "error" for a slider moved during an unplug); other failures go to <see cref="Error"/>.
    /// </summary>
    public void SetVolume(string endpointId, float volume)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpointId);
        _volumeWriter.Post(endpointId, Math.Clamp(volume, 0f, 1f));
    }

    private void ApplyVolume(string endpointId, float level)
    {
        VolumeControl? control;
        lock (_gate)
        {
            if (_disposed || !_volumes.TryGetValue(endpointId, out control))
            {
                return; // gone in the meantime
            }
        }

        var context = _eventContext;
        int hr;
        try
        {
            hr = control.Volume.SetMasterVolumeLevelScalar(level, ref context);
        }
        catch (InvalidComObjectException)
        {
            return; // released by a refresh that saw the device go
        }

        if (!HResult.Succeeded(hr) && hr != HResult.AUDCLNT_E_DEVICE_INVALIDATED)
        {
            throw new InvalidOperationException(EndpointReader.Describe(hr));
        }
    }

    public void SetMute(string endpointId, bool muted)
    {
        var control = GetVolumeControl(endpointId);
        Mta.Run(() =>
        {
            var context = _eventContext;
            int hr = control.Volume.SetMute(muted, ref context);
            if (!HResult.Succeeded(hr) && hr != HResult.AUDCLNT_E_DEVICE_INVALIDATED)
            {
                throw new InvalidOperationException(EndpointReader.Describe(hr));
            }
        });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _refreshTimer.Dispose();
        Mta.Run(() =>
        {
            lock (_refresh) // waits for a refresh in progress
            lock (_gate)
            {
                if (_enumerator is not null && _client is not null)
                {
                    _enumerator.UnregisterEndpointNotificationCallback(_client);
                }

                foreach (var control in _volumes.Values)
                {
                    control.Dispose();
                }

                _volumes.Clear();
                ComObjects.Release(_enumerator);
                _enumerator = null;
                _client = null;
            }
        });
    }

    /// <summary>
    /// Called from audiosrv notification threads. Must NOT take <see cref="_gate"/>: Unregister*Callback (called under
    /// the gate) waits for in-flight callbacks to return, so locking here could deadlock.
    /// </summary>
    internal void ScheduleRefresh()
    {
        if (Volatile.Read(ref _disposed))
        {
            return;
        }

        try
        {
            _refreshTimer.Change(Debounce, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Raced with Dispose.
        }
    }

    private VolumeControl GetVolumeControl(string endpointId)
    {
        lock (_gate)
        {
            return _volumes.TryGetValue(endpointId, out var control)
                ? control
                : throw new InvalidOperationException(Strings.Get("Audio_Gone"));
        }
    }

    private void SafeRefresh()
    {
        try
        {
            Refresh();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException)
        {
            Error?.Invoke(this, "Audio refresh failed: " + ex.Message);
        }
    }

    private void Refresh()
    {
        IReadOnlyList<AudioEndpointInfo> snapshot;
        lock (_refresh)
        {
            IMMDeviceEnumerator enumerator;
            Dictionary<string, VolumeControl> known;
            lock (_gate)
            {
                if (_disposed || _enumerator is null)
                {
                    return;
                }

                enumerator = _enumerator; // released only by Dispose, which waits for _refresh
                known = new Dictionary<string, VolumeControl>(_volumes, StringComparer.OrdinalIgnoreCase);
            }

            // The slow part (hundreds of ms with some Bluetooth drivers), without _gate.
            string? defaultRender = EndpointReader.GetDefaultId(enumerator, EDataFlow.Render, ERole.Console);
            string? defaultRenderComms = EndpointReader.GetDefaultId(enumerator, EDataFlow.Render, ERole.Communications);
            string? defaultCapture = EndpointReader.GetDefaultId(enumerator, EDataFlow.Capture, ERole.Console);
            string? defaultCaptureComms = EndpointReader.GetDefaultId(enumerator, EDataFlow.Capture, ERole.Communications);

            var list = new List<AudioEndpointInfo>();
            var present = new Dictionary<string, VolumeControl>(StringComparer.OrdinalIgnoreCase);
            foreach (var flow in new[] { EDataFlow.Render, EDataFlow.Capture })
            {
                foreach (var props in EndpointReader.Enumerate(enumerator, flow, DeviceState.Active))
                {
                    var control = known.TryGetValue(props.Id, out var existing) ? existing : CreateVolume(enumerator, props.Id);
                    float volume = 1f;
                    bool muted = false;
                    if (control is not null)
                    {
                        present[props.Id] = control;
                        control.Volume.GetMasterVolumeLevelScalar(out volume);
                        control.Volume.GetMute(out muted);
                    }

                    var audioFlow = flow == EDataFlow.Render ? AudioFlow.Render : AudioFlow.Capture;
                    bool isDefault = string.Equals(props.Id, flow == EDataFlow.Render ? defaultRender : defaultCapture, StringComparison.OrdinalIgnoreCase);
                    bool isComms = string.Equals(props.Id, flow == EDataFlow.Render ? defaultRenderComms : defaultCaptureComms, StringComparison.OrdinalIgnoreCase);
                    list.Add(new AudioEndpointInfo(
                        props.Id,
                        EndpointNames.Name(props),
                        EndpointNames.Adapter(props),
                        audioFlow,
                        Core.Models.DeviceClassifier.FromAudioFormFactor(props.FormFactor, audioFlow),
                        isDefault,
                        isComms,
                        volume,
                        muted,
                        props.ContainerId));
                }
            }

            // Swap in the new set briefly under _gate; controls of devices that went away are released after it.
            List<VolumeControl> gone;
            lock (_gate)
            {
                gone = _volumes.Where(kv => !present.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
                _volumes.Clear();
                foreach (var kv in present)
                {
                    _volumes[kv.Key] = kv.Value;
                }

                snapshot = list;
                Volatile.Write(ref _endpoints, snapshot);
            }

            foreach (var control in gone)
            {
                control.Dispose();
            }
        }

        EndpointsChanged?.Invoke(this, snapshot);
    }

    private VolumeControl? CreateVolume(IMMDeviceEnumerator enumerator, string id)
    {
        if (!HResult.Succeeded(enumerator.GetDevice(id, out var device)) || device is null)
        {
            return null;
        }

        try
        {
            var iid = AudioIids.IAudioEndpointVolume;
            if (!HResult.Succeeded(device.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out var obj)) || obj is not IAudioEndpointVolume volume)
            {
                return null;
            }

            return new VolumeControl(id, volume, this);
        }
        finally
        {
            ComObjects.Release(device);
        }
    }

    private void OnVolumeNotification(string id, AudioVolumeNotificationData data)
    {
        if (data.EventContext == _eventContext)
        {
            return; // our own change
        }

        VolumeChanged?.Invoke(this, new VolumeChangedEventArgs(id, data.MasterVolume, data.Muted != 0));
    }

    /// <summary>IAudioEndpointVolume plus its registered change callback.</summary>
    private sealed class VolumeControl : IDisposable
    {
        private readonly VolumeCallback _callback;

        public VolumeControl(string id, IAudioEndpointVolume volume, CoreAudioService owner)
        {
            Volume = volume;
            _callback = new VolumeCallback(id, owner);
            volume.RegisterControlChangeNotify(_callback);
        }

        public IAudioEndpointVolume Volume { get; }

        public void Dispose()
        {
            Volume.UnregisterControlChangeNotify(_callback);
            ComObjects.Release(Volume);
        }
    }

    [ComVisible(true)]
    private sealed class VolumeCallback(string id, CoreAudioService owner) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(IntPtr notifyData)
        {
            try
            {
                if (notifyData != IntPtr.Zero)
                {
                    owner.OnVolumeNotification(id, Marshal.PtrToStructure<AudioVolumeNotificationData>(notifyData));
                }
            }
#pragma warning disable CA1031 // Never let exceptions cross the COM boundary into audiosrv's thread.
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            return HResult.S_OK;
        }
    }

    [ComVisible(true)]
    private sealed class NotificationClient(CoreAudioService owner) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, uint newState) => owner.ScheduleRefresh();

        public void OnDeviceAdded(string deviceId) => owner.ScheduleRefresh();

        public void OnDeviceRemoved(string deviceId) => owner.ScheduleRefresh();

        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId) => owner.ScheduleRefresh();

        public void OnPropertyValueChanged(string deviceId, PropertyKey key)
        {
            // Property changes fire constantly (e.g. audio format, jack info); only names matter to us.
            if (key.FormatId == PropertyKeys.DeviceFriendlyName.FormatId
                || key.FormatId == PropertyKeys.DeviceInterfaceFriendlyName.FormatId)
            {
                owner.ScheduleRefresh();
            }
        }
    }
}

/// <summary>Display names for endpoints, mirroring the Windows sound flyout.</summary>
internal static class EndpointNames
{
    public static string Name(EndpointProperties p)
    {
        if (!string.IsNullOrWhiteSpace(p.Description))
        {
            return p.Description!;
        }

        return string.IsNullOrWhiteSpace(p.FriendlyName) ? Strings.Get("Audio_UnknownDevice") : p.FriendlyName!;
    }

    public static string Adapter(EndpointProperties p) => p.InterfaceName ?? string.Empty;
}
