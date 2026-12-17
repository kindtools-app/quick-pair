using DeviceTray.Core.Models;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

public sealed class BluetoothDeviceViewModelTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly FakeBluetoothService _service = new();
    private readonly FakeTimeProvider _time = new();
    private readonly SettingsManager _settings = new(new MemorySettingsStore(), new FakeTimeProvider());

    private BluetoothDeviceViewModel Create(BluetoothDeviceInfo info) => new(info, _service, _settings, _time, Timeout);

    [Fact]
    public void Initial_state_follows_the_snapshot()
    {
        Assert.Equal(ConnectionState.Connected, Create(Devices.Bt("a", connected: true)).State);
        Assert.Equal(ConnectionState.Disconnected, Create(Devices.Bt("a")).State);
    }

    [Fact]
    public async Task Connect_completes_when_the_watcher_reports_connected()
    {
        var info = Devices.Bt("a");
        var vm = Create(info);

        var toggle = vm.ToggleAsync();
        Assert.Equal(ConnectionState.Connecting, vm.State);
        Assert.True(vm.IsBusy);
        Assert.False(vm.CanToggle);
        Assert.Equal("Connecting…", vm.StatusText);

        vm.Update(info with { IsConnected = true, BatteryPercent = 80 });
        await toggle;

        Assert.Equal(ConnectionState.Connected, vm.State);
        Assert.Equal("Connected · 80%", vm.StatusText);
        Assert.Equal([("a", true)], _service.Requests);
    }

    [Fact]
    public async Task Disconnect_completes_when_the_watcher_reports_disconnected()
    {
        var info = Devices.Bt("a", connected: true);
        var vm = Create(info);

        var toggle = vm.ToggleAsync();
        Assert.Equal(ConnectionState.Disconnecting, vm.State);
        vm.Update(info with { IsConnected = false });
        await toggle;

        Assert.Equal(ConnectionState.Disconnected, vm.State);
        Assert.Equal([("a", false)], _service.Requests);
    }

    [Fact]
    public async Task Rejected_request_shows_failure_then_reverts_to_real_state()
    {
        _service.Handler = (_, _) => Task.FromResult(ConnectResult.Fail("Driver said no"));
        var vm = Create(Devices.Bt("a"));

        await vm.ToggleAsync();

        Assert.Equal(ConnectionState.Failed, vm.State);
        Assert.Equal("Driver said no", vm.Error);
        Assert.Equal("Couldn't connect", vm.StatusText);
        Assert.True(vm.CanToggle); // user may retry right away

        _time.Advance(BluetoothDeviceViewModel.FailedDisplayTime);
        await Wait.UntilAsync(() => vm.State == ConnectionState.Disconnected);
    }

    [Fact]
    public async Task Device_kept_by_windows_explains_it_for_longer()
    {
        _service.Handler = (_, _) => Task.FromResult(ConnectResult.FailKeptByWindows("Windows keeps it"));
        var vm = Create(Devices.Bt("a", connected: true));

        await vm.ToggleAsync();

        Assert.Equal(ConnectionState.Failed, vm.State);
        Assert.True(vm.IsKeptByWindows);
        Assert.Equal("Windows keeps it", vm.Error);
        Assert.Equal("Can't disconnect", vm.StatusText);

        _time.Advance(BluetoothDeviceViewModel.FailedDisplayTime);
        await Task.Yield();
        Assert.Equal(ConnectionState.Failed, vm.State); // still readable after the normal 6 s

        _time.Advance(BluetoothDeviceViewModel.KeptByWindowsDisplayTime - BluetoothDeviceViewModel.FailedDisplayTime);
        await Wait.UntilAsync(() => vm.State == ConnectionState.Connected);
        Assert.False(vm.IsKeptByWindows);
    }

    [Fact]
    public async Task Ordinary_failure_after_kept_by_windows_uses_the_normal_text()
    {
        _service.Handler = (_, _) => Task.FromResult(ConnectResult.FailKeptByWindows("Windows keeps it"));
        var vm = Create(Devices.Bt("a", connected: true));
        await vm.ToggleAsync();

        _service.Handler = (_, _) => Task.FromResult(ConnectResult.Fail("Driver said no"));
        await vm.ToggleAsync();

        Assert.False(vm.IsKeptByWindows);
        Assert.Equal("Couldn't disconnect", vm.StatusText);
        _time.Advance(BluetoothDeviceViewModel.FailedDisplayTime);
        await Wait.UntilAsync(() => vm.State == ConnectionState.Connected);
    }

    [Fact]
    public async Task Low_energy_device_that_disconnects_is_a_plain_success()
    {
        var info = Devices.Bt("a", connected: true);
        var vm = Create(info);
        _service.Handler = (_, _) =>
        {
            vm.Update(info with { IsConnected = false });
            return Task.FromResult(ConnectResult.Ok);
        };

        await vm.ToggleAsync();

        Assert.Equal(ConnectionState.Disconnected, vm.State);
        Assert.False(vm.IsKeptByWindows);
        Assert.Null(vm.Error);
    }

    [Fact]
    public async Task No_response_times_out_as_failure()
    {
        var vm = Create(Devices.Bt("a"));

        var toggle = vm.ToggleAsync();
        _time.Advance(Timeout);
        await toggle;

        Assert.Equal(ConnectionState.Failed, vm.State);
        Assert.Contains("didn't respond", vm.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Disconnect_that_never_returns_still_ends_after_the_timeout()
    {
        _service.Handler = (_, _) => new TaskCompletionSource<ConnectResult>().Task; // service call hangs
        var vm = Create(Devices.Bt("a", connected: true));

        var toggle = vm.ToggleAsync();
        Assert.Equal(ConnectionState.Disconnecting, vm.State);
        _time.Advance(Timeout);
        await toggle;

        Assert.Equal(ConnectionState.Failed, vm.State);
        Assert.Equal("Couldn't disconnect", vm.StatusText);
        Assert.True(vm.CanToggle);
    }

    [Fact]
    public async Task Timeout_counts_from_the_click_not_from_when_the_service_returns()
    {
        var pending = new TaskCompletionSource<ConnectResult>();
        _service.Handler = (_, _) => pending.Task;
        var vm = Create(Devices.Bt("a", connected: true));

        var toggle = vm.ToggleAsync();
        _time.Advance(Timeout - TimeSpan.FromSeconds(1));
        pending.SetResult(ConnectResult.Ok); // accepted late, device still connected
        await Task.Yield();
        Assert.Equal(ConnectionState.Disconnecting, vm.State);
        _time.Advance(TimeSpan.FromSeconds(1));
        await toggle;

        Assert.Equal(ConnectionState.Failed, vm.State);
    }

    [Fact]
    public async Task Service_exception_becomes_a_failure_not_a_crash()
    {
        _service.Handler = (_, _) => throw new InvalidOperationException("boom");
        var vm = Create(Devices.Bt("a"));

        await vm.ToggleAsync();

        Assert.Equal(ConnectionState.Failed, vm.State);
        Assert.Equal("boom", vm.Error);
    }

    [Fact]
    public async Task Device_that_connects_before_the_request_returns_completes_immediately()
    {
        var info = Devices.Bt("a");
        var pending = new TaskCompletionSource<ConnectResult>();
        _service.Handler = (_, _) => pending.Task;
        var vm = Create(info);

        var toggle = vm.ToggleAsync();
        vm.Update(info with { IsConnected = true }); // arrives while the KS call is still running
        Assert.Equal(ConnectionState.Connecting, vm.State);
        pending.SetResult(ConnectResult.Ok);
        await toggle;

        Assert.Equal(ConnectionState.Connected, vm.State);
    }

    [Fact]
    public async Task Device_dropping_mid_disconnect_ends_disconnected()
    {
        var info = Devices.Bt("a", connected: true);
        var pending = new TaskCompletionSource<ConnectResult>();
        _service.Handler = (_, _) => pending.Task;
        var vm = Create(info);

        var toggle = vm.ToggleAsync();
        vm.Update(info with { IsConnected = false }); // e.g. headset switched off by the user meanwhile
        pending.SetResult(ConnectResult.Fail("already gone"));
        await toggle;

        // The request "failed" but the device is where the user wanted it: still reported as a failure,
        // and reverting shows the real (disconnected) state.
        _time.Advance(BluetoothDeviceViewModel.FailedDisplayTime);
        await Wait.UntilAsync(() => vm.State == ConnectionState.Disconnected);
    }

    [Fact]
    public async Task Connection_dropping_while_idle_updates_state()
    {
        var info = Devices.Bt("a", connected: true);
        var vm = Create(info);

        vm.Update(info with { IsConnected = false });

        Assert.Equal(ConnectionState.Disconnected, vm.State);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Second_click_while_busy_is_ignored()
    {
        var pending = new TaskCompletionSource<ConnectResult>();
        _service.Handler = (_, _) => pending.Task;
        var vm = Create(Devices.Bt("a"));

        var first = vm.ToggleAsync();
        await vm.ToggleAsync();
        vm.ToggleCommand.Execute(null);

        Assert.Single(_service.Requests);
        pending.SetResult(ConnectResult.Fail("x"));
        await first;
    }

    [Fact]
    public async Task New_attempt_after_failure_is_not_reset_by_the_old_timer()
    {
        var info = Devices.Bt("a");
        _service.Handler = (_, _) => Task.FromResult(ConnectResult.Fail("first"));
        var vm = Create(info);
        await vm.ToggleAsync();

        _service.Handler = (_, _) => Task.FromResult(ConnectResult.Ok);
        var second = vm.ToggleAsync();
        _time.Advance(BluetoothDeviceViewModel.FailedDisplayTime); // old reset timer fires; must not touch the new attempt
        await Task.Delay(50);
        Assert.Equal(ConnectionState.Connecting, vm.State);

        vm.Update(info with { IsConnected = true });
        await second;
        Assert.Equal(ConnectionState.Connected, vm.State);
    }

    [Fact]
    public async Task Dispose_during_request_cancels_quietly()
    {
        var vm = Create(Devices.Bt("a"));
        var toggle = vm.ToggleAsync();

        vm.Dispose();
        await toggle; // must not throw

        Assert.Equal(ConnectionState.Connecting, vm.State);
    }

    [Fact]
    public void Radio_off_disables_toggling()
    {
        var vm = Create(Devices.Bt("a"));

        vm.SetRadioAvailable(false);

        Assert.False(vm.CanToggle);
        Assert.False(vm.ToggleCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unsupported_device_cannot_be_toggled()
    {
        var vm = Create(Devices.Bt("a", canConnect: false));

        await vm.ToggleAsync();

        Assert.Empty(_service.Requests);
        Assert.Contains("connects when turned on", vm.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void Battery_shows_only_while_connected_and_when_enabled()
    {
        var info = Devices.Bt("a", connected: true, battery: 42);
        var vm = Create(info);
        Assert.Equal(42, vm.BatteryPercent);
        Assert.NotNull(vm.BatteryGlyph);

        vm.Update(info with { IsConnected = false });
        Assert.Null(vm.BatteryPercent);

        vm.Update(info);
        _settings.Update(s => s.ShowBattery = false);
        vm.RefreshSettings();
        Assert.Null(vm.BatteryPercent);
        Assert.Equal("Connected", vm.StatusText);
    }

    [Fact]
    public void Update_for_another_device_is_rejected()
    {
        var vm = Create(Devices.Bt("a"));

        Assert.Throws<ArgumentException>(() => vm.Update(Devices.Bt("b")));
    }

    [Fact]
    public void Rename_inline_commits_trimmed_name_and_cancel_keeps_old()
    {
        var vm = Create(Devices.Bt("a", name: "WH-1000XM4"));

        vm.BeginRename();
        Assert.Equal("WH-1000XM4", vm.EditName);
        vm.EditName = "  Sony  ";
        vm.CommitRename();
        vm.RefreshSettings();
        Assert.Equal("Sony", vm.DisplayName);
        Assert.True(vm.HasCustomName);

        vm.BeginRename();
        vm.EditName = "Something";
        vm.CancelRename();
        Assert.Equal("Sony", vm.DisplayName);

        vm.ResetNameCommand.Execute(null);
        vm.RefreshSettings();
        Assert.Equal("WH-1000XM4", vm.DisplayName);
    }
}
