using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeviceTray.App.Native;

namespace DeviceTray.App.Views;

/// <summary>Small non-activating notice shown after switching the output device with the hotkey.</summary>
public partial class OsdWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.6) };

    public OsdWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => FadeOut();
        SourceInitialized += (_, _) => NativeMethods.HideFromAltTab(new WindowInteropHelper(this).Handle);
    }

    public void ShowMessage(string text)
    {
        Message.Text = text;
        _timer.Stop();
        Root.BeginAnimation(OpacityProperty, null);
        Root.Opacity = 1;
        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        Place();
        _timer.Start();
    }

    private void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.GetCursorPos(out var cursor);
        var (_, work, _) = NativeMethods.GetMonitorFromPoint(cursor.X, cursor.Y);

        // Move to the monitor first so the size reflects its DPI, then center near the bottom.
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top, 0, 0, NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        UpdateLayout();
        if (!NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            return;
        }

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        int x = work.Left + ((work.Width - width) / 2);
        int y = work.Bottom - height - (work.Height / 10);
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    private void FadeOut()
    {
        _timer.Stop();
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(250));
        fade.Completed += (_, _) =>
        {
            if (!_timer.IsEnabled)
            {
                Hide();
            }
        };
        Root.BeginAnimation(OpacityProperty, fade);
    }
}
