using System.Runtime.InteropServices;
using System.Windows;
using DeviceTray.App.Views;
using DeviceTray.Core.Layout;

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
        Exception? failure = null;
        bool nested = false;
        bool reopened = false;
        var thread = new Thread(() =>
        {
            try
            {
                // Not DeviceTray.App.App: that one would start the whole app (tray icon, hotkeys, services).
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/QuickPair;component/Themes/Controls.xaml"),
                });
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
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "timed out");

        Assert.Null(failure);
        Assert.True(nested, "the hook did not run");
        Assert.True(reopened);
    }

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
