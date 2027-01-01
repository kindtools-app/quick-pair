using System.Runtime.InteropServices;
using System.Windows;
using DeviceTray.App.Views;
using DeviceTray.Core.Layout;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeviceTray.Tests.Platform;

public sealed class FlyoutWindowTests
{
    private const int WhCbt = 5;
    private const int HcbtCreateWnd = 3;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// The second click of a double click on the tray icon can be handled while WPF is still creating the flyout's native
    /// window. That used to create two of them, and opening the flyout again later threw "The root Visual of a
    /// VisualTarget cannot have a parent" (reported with 1.6.8). A CBT hook puts the second click at that exact moment.
    /// </summary>
    [Fact]
    public void Second_click_while_the_window_is_being_created_leaves_a_flyout_that_opens_again()
    {
        bool nested = false;
        bool reopened = false;
        OnUiThread(() =>
        {
            var flyout = new FlyoutWindow { ShowActivated = false };
            var anchor = new PixelPoint(0, 0);

            HookProc hook = (code, w, l) =>
            {
                if (code == HcbtCreateWnd && !nested)
                {
                    nested = true;
                    flyout.ShowAt(anchor);
                }

                return CallNextHookEx(IntPtr.Zero, code, w, l);
            };
            IntPtr handle = SetWindowsHookEx(WhCbt, hook, IntPtr.Zero, GetCurrentThreadId());
            flyout.ShowAt(anchor);
            UnhookWindowsHookEx(handle);
            GC.KeepAlive(hook);

            flyout.HideFlyout();
            flyout.ShowAt(anchor);
            reopened = flyout.IsVisible;
            flyout.HideFlyout();
        });

        Assert.True(nested, "the hook did not run");
        Assert.True(reopened);
    }

    /// <summary>A new name can move the device to another place in the list while the flyout walks through that list.</summary>
    [Fact]
    public void Hiding_the_flyout_keeps_a_name_typed_so_far_even_when_it_reorders_the_list()
    {
        bool visible = true;
        List<string> names = [];
        OnUiThread(() =>
        {
            var audio = new FakeAudioService { Endpoints = [Devices.Out("a", "Alpha", isDefault: true), Devices.Out("b", "Beta"), Devices.Out("c", "Gamma")] };
            using var vm = new FlyoutViewModel(new FakeBluetoothService(), audio, new SettingsManager(new MemorySettingsStore(), new FakeTimeProvider()),
                new QueueDispatcher(), new FakeTimeProvider());
            vm.Start();
            var flyout = new FlyoutWindow { ShowActivated = false, DataContext = vm };
            flyout.ShowAt(new PixelPoint(0, 0));
            var first = vm.OutputDevices[0];
            first.BeginRenameCommand.Execute(null);
            first.EditName = "Zeta";

            flyout.HideFlyout();

            visible = flyout.IsVisible;
            names = [.. vm.OutputDevices.Select(d => d.DisplayName)];
        });

        Assert.False(visible);
        Assert.Equal(["Beta", "Gamma", "Zeta"], names);
    }

    [Fact]
    public void Touchpad_scrolling_over_a_volume_slider_changes_the_volume()
    {
        double volume = 0;
        OnUiThread(() =>
        {
            var device = new AudioDeviceViewModel(Devices.Out("a", "A", volume: 0.5f), new FakeAudioService(),
                new SettingsManager(new MemorySettingsStore(), new FakeTimeProvider()));
            var slider = new System.Windows.Controls.Slider { Maximum = 100 };
            SliderBehavior.SetWheelChange(slider, 2);
            slider.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                new System.Windows.Data.Binding(nameof(device.Volume)) { Source = device, Mode = System.Windows.Data.BindingMode.TwoWay });
            for (int i = 0; i < 24; i++)
            {
                slider.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.InputManager.Current.PrimaryMouseDevice, 0, 10)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent,
                });
            }

            volume = device.Volume;
        });

        Assert.Equal(54, volume); // 24 x 10 = two notches
    }

    /// <summary>Opened with the keyboard, the Wi-Fi switch had the focus and Space turned Wi-Fi off.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Keyboard_focus_starts_at_the_bluetooth_devices(bool folded)
    {
        object? focused = null;
        OnUiThread(() =>
        {
            var settings = new SettingsManager(new MemorySettingsStore(), new FakeTimeProvider());
            using var vm = new FlyoutViewModel(new FakeBluetoothService { Devices = [Devices.Bt("a", "Alpha")], RadioState = DeviceTray.Core.Models.RadioState.On },
                new FakeAudioService(), settings, new QueueDispatcher(), new FakeTimeProvider(), wifi: new FakeWifiService());
            vm.Start();
            vm.BluetoothSection.IsExpanded = !folded;
            Assert.True(vm.ShowWifi);
            var flyout = new FlyoutWindow { DataContext = vm };
            flyout.ShowAt(null);
            flyout.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            focused = (System.Windows.Input.FocusManager.GetFocusedElement(flyout) as FrameworkElement)?.DataContext;
            flyout.HideFlyout();
        });

        Assert.IsType(folded ? typeof(SectionViewModel) : typeof(BluetoothDeviceViewModel), focused);
    }

    /// <summary>Uncloaked before WPF's render thread had drawn the new frame, the old flyout flashed up now and then (1.7.0 test).</summary>
    [Fact]
    public void Flyout_stays_invisible_until_its_new_frame_is_drawn()
    {
        List<bool> cloaked = [];
        OnUiThread(() =>
        {
            var flyout = new FlyoutWindow { ShowActivated = false };
            flyout.CreateHandle();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(flyout).Handle;
            var frame = new System.Windows.Threading.DispatcherFrame();
            flyout.ShowAt(new PixelPoint(0, 0));
            System.Windows.Media.CompositionTarget.Rendering += OnRendering;
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            flyout.HideFlyout();

            void OnRendering(object? sender, EventArgs e)
            {
                _ = DwmGetWindowAttribute(hwnd, 14, out int value, sizeof(int)); // DWMWA_CLOAKED
                cloaked.Add(value != 0);
                if (cloaked.Count == 10)
                {
                    System.Windows.Media.CompositionTarget.Rendering -= OnRendering;
                    frame.Continue = false;
                }
            }
        });

        Assert.Equal([true, true, true], cloaked.Take(3)); // it used to show after the second one
        Assert.False(cloaked[^1]);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private static readonly Lazy<System.Windows.Threading.Dispatcher> UiThread = new(() =>
    {
        var ready = new TaskCompletionSource<System.Windows.Threading.Dispatcher>();
        var thread = new Thread(() =>
        {
            // Not DeviceTray.App.App: that one would start the whole app (tray icon, hotkeys, services). One per process.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/QuickPair;component/Themes/Controls.xaml"),
            });
            ready.SetResult(app.Dispatcher);
            System.Windows.Threading.Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });

    private static void OnUiThread(Action action) =>
        UiThread.Value.Invoke(action, System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(30));

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
