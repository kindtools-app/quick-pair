using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeviceTray.App.Native;

namespace DeviceTray.App.Views;

/// <summary>Small non-activating notice shown after a hotkey switched the output device or muted the microphone.</summary>
public partial class OsdWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.6) };

    public OsdWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => FadeOut();
        SourceInitialized += (_, _) => NativeMethods.HideFromAltTab(new WindowInteropHelper(this).Handle);
    }

    /// <param name="caption">Small text above, e.g. what kind of device changed.</param>
    /// <param name="warn">Icon in the "muted" color.</param>
    /// <param name="error">The text is a sentence that explains why nothing was done: shown whole and a bit longer.</param>
    public void ShowMessage(string glyph, string caption, string text, bool warn = false, bool error = false)
    {
        Glyph.Text = glyph;
        Glyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, warn ? "Brush.Muted" : "Brush.Text");
        Caption.Text = caption;
        Message.Text = text;
        Message.TextWrapping = error ? TextWrapping.Wrap : TextWrapping.NoWrap;
        Caption.Visibility = error ? Visibility.Collapsed : Visibility.Visible;
        _timer.Interval = TimeSpan.FromSeconds(error ? 5 : 1.6);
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
