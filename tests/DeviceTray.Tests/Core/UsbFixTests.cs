using DeviceTray.Core.Models;
using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Core;

public sealed class UsbFixTests : IDisposable
{
    private readonly FakeBluetoothService _bt = new();
    private readonly FakeAudioService _audio = new();
    private readonly FakeUsbPower _usb = new();
    private readonly SettingsManager _settings = new(new MemorySettingsStore(), new FakeTimeProvider());
    private readonly QueueDispatcher _dispatcher = new();
    private readonly FlyoutViewModel _vm;

    public UsbFixTests()
    {
        _vm = new FlyoutViewModel(_bt, _audio, _settings, _dispatcher, new FakeTimeProvider(), usbPower: _usb);
        _vm.Start();
    }

    public void Dispose() => _vm.Dispose();

    private void Radio(RadioState state)
    {
        _bt.PublishRadio(state);
        _dispatcher.RunAll();
    }

    [Theory]
    [InlineData(RadioState.On)]
    [InlineData(RadioState.Off)]
    [InlineData(RadioState.Disabled)]
    [InlineData(RadioState.NotPresent)]
    public void Offered_only_after_an_adapter_failure(RadioState state)
    {
        Radio(state);
        Assert.False(_vm.ShowUsbFix);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void Not_offered_when_suspend_is_already_off_or_unknown(bool? suspend)
    {
        _usb.Suspend = suspend;
        Radio(RadioState.AdapterFailed);
        Assert.False(_vm.ShowUsbFix);
    }

    [Fact]
    public async Task Done_hides_the_offer_and_says_what_to_do_next()
    {
        Radio(RadioState.AdapterFailed);
        Assert.True(_vm.ShowUsbFix);
        _vm.ExpandUsbFixCommand.Execute(null);
        Assert.True(_vm.IsUsbFixExpanded);
        Assert.False(_vm.ShowUsbFixLink);
        _vm.ExpandUsbFixCommand.Execute(null);
        Assert.True(_vm.IsUsbFixExpanded);

        _usb.Result = UsbPowerResult.Done;
        await _vm.UsbFixCommand.ExecuteAsync();

        Assert.Equal(1, _usb.Calls);
        Assert.False(_vm.ShowUsbFix);
        Assert.False(_vm.IsUsbFixExpanded);
        Assert.Contains("Device Manager", _vm.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Declined_prompt_keeps_the_offer()
    {
        Radio(RadioState.AdapterFailed);
        _usb.Result = UsbPowerResult.Cancelled;
        await _vm.UsbFixCommand.ExecuteAsync();

        Assert.True(_vm.ShowUsbFix);
        Assert.Equal("Nothing was changed.", _vm.Notice);
    }

    private sealed class FakeUsbPower : IUsbPowerSettings
    {
        public bool? Suspend { get; set; } = true;

        public UsbPowerResult Result { get; set; } = UsbPowerResult.Done;

        public int Calls { get; private set; }

        public bool? IsSelectiveSuspendOnAc => Suspend;

        public Task<UsbPowerResult> DisableSelectiveSuspendOnAcAsync()
        {
            Calls++;
            if (Result == UsbPowerResult.Done)
            {
                Suspend = false;
            }

            return Task.FromResult(Result);
        }
    }
}

public sealed class UsbSleepSettingsTests
{
    private sealed class Usb(bool? suspend, UsbPowerResult result) : IUsbPowerSettings
    {
        public bool? IsSelectiveSuspendOnAc { get; private set; } = suspend;

        public Task<UsbPowerResult> DisableSelectiveSuspendOnAcAsync()
        {
            if (result == UsbPowerResult.Done)
            {
                IsSelectiveSuspendOnAc = false;
            }

            return Task.FromResult(result);
        }
    }

    private static SettingsViewModel Create(IUsbPowerSettings? usb) =>
        new(new SettingsManager(new MemorySettingsStore(), new FakeTimeProvider()), new FakeStartup(), _ => new Dictionary<DeviceTray.Core.Hotkeys.HotkeyAction, string>())
        {
            UsbPower = usb,
        };

    [Fact]
    public void Row_hidden_without_a_readable_setting()
    {
        Assert.False(Create(null).ShowUsbSleep);
        Assert.False(Create(new Usb(null, UsbPowerResult.Done)).ShowUsbSleep);
    }

    [Fact]
    public async Task Turning_off_updates_the_status_and_disables_the_button()
    {
        var vm = Create(new Usb(true, UsbPowerResult.Done));
        Assert.True(vm.ShowUsbSleep);
        Assert.EndsWith("on", vm.UsbSleepStatusText, StringComparison.Ordinal);
        Assert.True(vm.DisableUsbSleepCommand.CanExecute(null));

        await vm.DisableUsbSleepCommand.ExecuteAsync();

        Assert.EndsWith("off", vm.UsbSleepStatusText, StringComparison.Ordinal);
        Assert.False(vm.DisableUsbSleepCommand.CanExecute(null));
        Assert.StartsWith("Done.", vm.UsbSleepResult, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Declined_prompt_changes_nothing()
    {
        var vm = Create(new Usb(true, UsbPowerResult.Cancelled));
        await vm.DisableUsbSleepCommand.ExecuteAsync();
        Assert.EndsWith("on", vm.UsbSleepStatusText, StringComparison.Ordinal);
        Assert.Equal("Nothing was changed.", vm.UsbSleepResult);
    }
}
