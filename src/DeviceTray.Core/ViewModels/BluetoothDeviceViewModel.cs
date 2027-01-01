
using DeviceTray.Core.Localization;
using DeviceTray.Core.Models;
using DeviceTray.Core.Mvvm;
using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;

namespace DeviceTray.Core.ViewModels;

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Disconnecting,
    Failed,
}

/// <summary>
/// One paired Bluetooth device row. Owns the connect/disconnect state machine:
/// <code>
/// Disconnected --click--> Connecting --(reported connected)--> Connected
///                             \--(request rejected | timeout)--> Failed --(after FailedDisplayTime)--> real state
/// Connected --click--> Disconnecting --(reported disconnected)--> Disconnected
/// </code>
/// The service only accepts a request; the outcome is what the device watcher reports afterwards.
/// If the device reaches the target state while a request is still running, the request completes early.
/// The time limit covers the whole request, including a service call that never returns.
/// Must be used from one thread (the UI thread).
/// </summary>
public sealed class BluetoothDeviceViewModel : DeviceItemViewModel, IDisposable
{
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan FailedDisplayTime = TimeSpan.FromSeconds(6);

    /// <summary>A device Windows keeps connected: the explanation stays up longer so it can be read.</summary>
    public static readonly TimeSpan KeptByWindowsDisplayTime = TimeSpan.FromSeconds(15);

    private readonly IBluetoothService _service;
    private readonly TimeProvider _time;
    private readonly TimeSpan _timeout;
    private readonly CancellationTokenSource _lifetime = new();
    private BluetoothDeviceInfo _info;
    private ConnectionState _state;
    private string? _error;
    private bool? _pendingTarget;
    private TaskCompletionSource? _targetReached;
    private int _generation;
    private bool _radioAvailable = true;
    private bool _showBattery = true;
    private bool _pendingFailureWasConnect = true;
    private bool _failureKeptByWindows;

    public BluetoothDeviceViewModel(
        BluetoothDeviceInfo info,
        IBluetoothService service,
        SettingsManager settings,
        TimeProvider? timeProvider = null,
        TimeSpan? connectTimeout = null)
        : base(info.Id, info.Name, settings)
    {
        _info = info;
        _service = service;
        _time = timeProvider ?? TimeProvider.System;
        _timeout = connectTimeout ?? DefaultConnectTimeout;
        _state = info.IsConnected ? ConnectionState.Connected : ConnectionState.Disconnected;
        ToggleCommand = new AsyncRelayCommand(ToggleAsync, () => CanToggle);
        _showBattery = settings.Current.ShowBattery;
    }

    public BluetoothDeviceInfo Info => _info;

    public DeviceKind Kind => _info.Kind;

    public string Glyph => DeviceGlyphs.For(_info.Kind);

    public bool IsConnected => _info.IsConnected;

    public ConnectionState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(ActionText));
                OnPropertyChanged(nameof(CanToggle));
                OnPropertyChanged(nameof(IsFailed));
                OnPropertyChanged(nameof(IsKeptByWindows));
                ToggleCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsBusy => _state is ConnectionState.Connecting or ConnectionState.Disconnecting;

    public bool IsFailed => _state == ConnectionState.Failed;

    /// <summary>The last failure was Windows keeping the device connected (Bluetooth LE mouse, keyboard, ...).</summary>
    public bool IsKeptByWindows => IsFailed && _failureKeptByWindows;

    /// <summary>Last failure message (tooltip).</summary>
    public string? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    public bool CanToggle => _info.CanConnect && _radioAvailable && !IsBusy;

    public int? BatteryPercent => _showBattery && _info.IsConnected ? _info.BatteryPercent : null;

    public string? BatteryGlyph => BatteryPercent is { } p ? DeviceGlyphs.Battery(p) : null;

    public string StatusText => _state switch
    {
        ConnectionState.Connecting => Strings.Get("Bt_Connecting"),
        ConnectionState.Disconnecting => Strings.Get("Bt_Disconnecting"),
        ConnectionState.Failed => _failureKeptByWindows ? Strings.Get("Bt_LeCantDisconnectShort")
            : _pendingFailureWasConnect ? Strings.Get("Bt_ConnectFailed") : Strings.Get("Bt_DisconnectFailed"),
        ConnectionState.Connected => BatteryPercent is { } p ? Strings.Format("Bt_ConnectedBattery", p) : Strings.Get("Bt_Connected"),
        _ => _info.CanConnect ? Strings.Get("Bt_NotConnected") : Strings.Get("Bt_NotConnectedAuto"),
    };

    /// <summary>Text for the accessible action / tooltip.</summary>
    public string ActionText => _state switch
    {
        ConnectionState.Connected => Strings.Get("Bt_Disconnect"),
        ConnectionState.Disconnected or ConnectionState.Failed => _info.IsConnected ? Strings.Get("Bt_Disconnect") : Strings.Get("Bt_Connect"),
        _ => string.Empty,
    };

    public AsyncRelayCommand ToggleCommand { get; }



    /// <summary>Applies a fresh snapshot from the device watcher.</summary>
    public void Update(BluetoothDeviceInfo info)
    {
        if (!string.Equals(info.Id, Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Snapshot belongs to another device.", nameof(info));
        }

        var old = _info;
        _info = info;
        OriginalName = info.Name;
        if (_pendingTarget is { } target && info.IsConnected == target)
        {
            _targetReached?.TrySetResult();
        }

        // A failure message gives way as soon as the device connects or disconnects after all (e.g. switched on a bit later).
        if (!IsBusy && (_state != ConnectionState.Failed || old.IsConnected != info.IsConnected))
        {
            Error = null;
            State = info.IsConnected ? ConnectionState.Connected : ConnectionState.Disconnected;
        }

        if (old != info)
        {
            RaiseInfoChanged();
        }
    }

    /// <summary>Radio off / adapter missing disables the row.</summary>
    public void SetRadioAvailable(bool available)
    {
        if (_radioAvailable != available)
        {
            _radioAvailable = available;
            OnPropertyChanged(nameof(CanToggle));
            ToggleCommand.RaiseCanExecuteChanged();
        }
    }

    public override void RefreshSettings()
    {
        base.RefreshSettings();
        _showBattery = Settings.Current.ShowBattery;
        RaiseInfoChanged();
    }

    /// <summary>Click on the row: connect when disconnected, disconnect when connected.</summary>
    public async Task ToggleAsync()
    {
        if (!CanToggle)
        {
            return;
        }

        bool target = !_info.IsConnected;
        int generation = ++_generation;
        _pendingTarget = target;
        _pendingFailureWasConnect = target;
        _failureKeptByWindows = false;
        _targetReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Error = null;
        State = target ? ConnectionState.Connecting : ConnectionState.Disconnecting;

        string? failure = null;
        bool keptByWindows = false;
        try
        {
            var token = _lifetime.Token;
            var reached = _targetReached.Task;
            // One time limit for the whole request, so the spinner always ends even if the service call hangs.
            var timeout = Task.Delay(_timeout, _time, token);
            var request = target ? _service.ConnectAsync(Id, token) : _service.DisconnectAsync(Id, token);
            var first = await Task.WhenAny(request, reached, timeout).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            if (first == request)
            {
                var result = await request.ConfigureAwait(true);
                if (!result.Success)
                {
                    failure = result.Error ?? (target ? Strings.Get("Bt_NotAccepted") : Strings.Get("Bt_NotDisconnected"));
                    keptByWindows = result.KeptByWindows;
                }
                else if (_info.IsConnected != target && await Task.WhenAny(reached, timeout).ConfigureAwait(true) != reached)
                {
                    token.ThrowIfCancellationRequested();
                    failure = TimeoutText(target);
                }
            }
            else
            {
                ObserveLater(request);
                if (first == timeout)
                {
                    failure = TimeoutText(target);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return; // row disposed (device unpaired / app closing)
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }
        finally
        {
            if (generation == _generation)
            {
                _pendingTarget = null;
                _targetReached = null;
            }
        }

        if (_lifetime.IsCancellationRequested || generation != _generation)
        {
            return;
        }

        if (failure is null)
        {
            State = _info.IsConnected ? ConnectionState.Connected : ConnectionState.Disconnected;
            return;
        }

        Error = failure;
        _failureKeptByWindows = keptByWindows;
        State = ConnectionState.Failed;
        // The command completes now; the error clears itself later.
        _ = ResetFailedLaterAsync(generation, keptByWindows ? KeptByWindowsDisplayTime : FailedDisplayTime);
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _targetReached?.TrySetCanceled();
        _lifetime.Dispose();
    }

    private async Task ResetFailedLaterAsync(int generation, TimeSpan displayTime)
    {
        try
        {
            await Task.Delay(displayTime, _time, _lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (generation == _generation && _state == ConnectionState.Failed)
        {
            Error = null; // the mini bar's tooltip would keep showing it
            State = _info.IsConnected ? ConnectionState.Connected : ConnectionState.Disconnected;
        }
    }

    private static string TimeoutText(bool connect) =>
        connect ? Strings.Get("Bt_NoResponse") : Strings.Get("Bt_StillConnected");

    /// <summary>A request left behind (target reached or timed out) must not raise an unobserved-task error later.</summary>
    private static void ObserveLater(Task task) =>
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private void RaiseInfoChanged()
    {
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(BatteryPercent));
        OnPropertyChanged(nameof(BatteryGlyph));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(CanToggle));
        ToggleCommand.RaiseCanExecuteChanged();
    }
}
