using DeviceTray.Core.Services;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using WinRadioState = Windows.Devices.Radios.RadioState;

namespace DeviceTray.Platform.Wifi;

/// <summary>
/// The Wi-Fi radio via <see cref="Radio"/> (the same switch as the Wi-Fi tile in Windows quick settings).
/// Radios are re-read when a radio device appears or disappears (e.g. a USB Wi-Fi stick).
/// </summary>
public sealed class WinRtWifiService : IWifiService
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private DeviceWatcher? _watcher;
    private Radio? _radio;
    private Core.Models.RadioState _state = Core.Models.RadioState.Unknown;
    private bool _started;
    private volatile bool _disposed;

    public event EventHandler<Core.Models.RadioState>? StateChanged;

    /// <summary>Unexpected failures, for logging.</summary>
    public event EventHandler<string>? Error;

    public Core.Models.RadioState State => _state;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        _started = true;
        _ = InitializeAsync();
        try
        {
            _watcher = DeviceInformation.CreateWatcher(Radio.GetDeviceSelector());
            _watcher.Added += OnRadioDeviceAdded;
            _watcher.Removed += OnRadioDeviceRemoved;
            _watcher.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Error?.Invoke(this, "Could not watch radios: " + ex.Message);
        }
    }

    public async Task<bool> SetStateAsync(bool turnOn)
    {
        var radio = _radio;
        if (radio is null)
        {
            return false;
        }

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed)
            {
                Error?.Invoke(this, $"Wi-Fi radio access: {access}");
                return false;
            }

            var status = await radio.SetStateAsync(turnOn ? WinRadioState.On : WinRadioState.Off);
            Update(radio);
            return status == RadioAccessStatus.Allowed;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Error?.Invoke(this, "Changing the Wi-Fi radio failed: " + ex.Message);
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_watcher is { } watcher)
        {
            watcher.Added -= OnRadioDeviceAdded;
            watcher.Removed -= OnRadioDeviceRemoved;
            try
            {
                if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                {
                    watcher.Stop();
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // Already stopping.
            }
        }

        if (_radio is { } radio)
        {
            radio.StateChanged -= OnRadioStateChanged;
        }
    }

    private async Task InitializeAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            await Radio.RequestAccessAsync();
            var radios = await Radio.GetRadiosAsync();
            var radio = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);

            if (_radio is { } old && !ReferenceEquals(old, radio))
            {
                old.StateChanged -= OnRadioStateChanged;
            }

            _radio = radio;
            if (radio is null)
            {
                SetState(Core.Models.RadioState.NotPresent);
                return;
            }

            radio.StateChanged -= OnRadioStateChanged;
            radio.StateChanged += OnRadioStateChanged;
            Update(radio);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Error?.Invoke(this, "Wi-Fi radio unavailable: " + ex.Message);
            SetState(Core.Models.RadioState.NotPresent);
        }
        finally
        {
            _lock.Release();
        }
    }

    private void OnRadioDeviceAdded(DeviceWatcher sender, DeviceInformation args) => _ = InitializeAsync();

    private void OnRadioDeviceRemoved(DeviceWatcher sender, DeviceInformationUpdate args) => _ = InitializeAsync();

    private void OnRadioStateChanged(Radio sender, object args) => Update(sender);

    private void Update(Radio radio) => SetState(radio.State switch
    {
        WinRadioState.On => Core.Models.RadioState.On,
        WinRadioState.Off => Core.Models.RadioState.Off,
        WinRadioState.Disabled => Core.Models.RadioState.Disabled,
        _ => Core.Models.RadioState.Unknown,
    });

    private void SetState(Core.Models.RadioState state)
    {
        if (_disposed || _state == state)
        {
            return;
        }

        _state = state;
        StateChanged?.Invoke(this, state);
    }
}
