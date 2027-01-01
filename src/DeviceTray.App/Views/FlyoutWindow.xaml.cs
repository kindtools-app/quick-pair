using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using DeviceTray.App.Native;
using DeviceTray.App.Services;
using Kindtools.Common.Windows;
using DeviceTray.Core.Layout;
using DeviceTray.Core.ViewModels;

namespace DeviceTray.App.Views;

/// <summary>
/// The tray flyout. Positioning works in physical pixels (see <see cref="FlyoutPlacement"/>) so it is correct for any
/// taskbar edge, mixed-DPI multi-monitor setups and monitors at negative coordinates.
/// </summary>
public partial class FlyoutWindow : Window
{
    /// <summary>Visual gap between flyout and taskbar/screen edge, in DIPs (shadow margin included in the window).</summary>
    private const double GapDips = 2;

    /// <summary>Frames to wait before the window is shown: two until the new one is handed over, one to draw it, one to be sure.</summary>
    private const int FramesUntilDrawn = 4;

    private IntPtr _hwnd;
    private PixelRect _workArea;
    private TaskbarEdge _edge;
    private PixelPoint? _anchor;
    private double _dpi = 96;
    private long _hiddenAt;
    private bool _positioning;
    private bool _opening;
    private int _showCount;
    private readonly WheelGesture _wheel = new();

    public FlyoutWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.HideFromAltTab(_hwnd);
        };
        Deactivated += (_, _) => HideFlyout();
        SizeChanged += (_, _) =>
        {
            if (IsVisible && !_positioning)
            {
                // The list grew or shrank (e.g. devices arrived after the first open). WPF raises SizeChanged before
                // the window itself is resized, so place it from the new layout size, and again once the resize is done.
                Reposition();
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, Reposition);
            }
        };
        DpiChanged += (_, e) => _dpi = e.NewDpi.PixelsPerInchX;
        PreviewKeyDown += OnPreviewKeyDown;
        Scroller.PreviewMouseWheel += OnListWheel;
    }

    /// <summary>
    /// Creates the native window ahead of the first <see cref="ShowAt"/>. Call it at startup, before anything can open
    /// the flyout: a second tray click handled while WPF is still creating the window creates a second one, and a later
    /// Show() then fails with "The root Visual of a VisualTarget cannot have a parent".
    /// </summary>
    public void CreateHandle() => _hwnd = new WindowInteropHelper(this).EnsureHandle();

    /// <summary>True while <see cref="ShowAt"/> runs (another tray click may be delivered in the middle of it).</summary>
    public bool IsOpening => _opening;

    /// <summary>Raised when the gear button is clicked.</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>True for ~300 ms after the flyout hid itself (so the tray click that caused it doesn't reopen it).</summary>
    public bool JustHidden => Environment.TickCount64 - _hiddenAt < 300;

    /// <summary>Shows the flyout next to <paramref name="anchor"/> (tray click) or the tray corner of the monitor under the cursor (hotkey).</summary>
    public void ShowAt(PixelPoint? anchor)
    {
        if (_opening)
        {
            return; // e.g. the second click of a double click, delivered while the first one is still opening the flyout
        }

        _opening = true;
        try
        {
            ShowAtCore(anchor);
        }
        finally
        {
            _opening = false;
        }
    }

    private void ShowAtCore(PixelPoint? anchor)
    {
        _anchor = anchor;
        NativeMethods.GetCursorPos(out var cursor);
        var point = anchor ?? new PixelPoint(cursor.X, cursor.Y);
        var (monitor, workArea, dpi) = NativeMethods.GetMonitorFromPoint(point.X, point.Y);
        _workArea = workArea;
        _dpi = dpi;

        var fallbackEdge = TaskbarEdge.Bottom;
        if (NativeMethods.GetPrimaryTaskbar() is { } taskbar
            && monitor.Contains(new PixelPoint(taskbar.Rect.Left + (taskbar.Rect.Width / 2), taskbar.Rect.Top + (taskbar.Rect.Height / 2))))
        {
            fallbackEdge = taskbar.Edge;
        }

        _edge = FlyoutPlacement.DetectEdge(monitor, workArea, fallbackEdge);

        _positioning = true;
        bool cloaked = false;
        try
        {
            if (_hwnd == IntPtr.Zero)
            {
                CreateHandle();
            }

            // No flicker: a layered window shows its last frame (the old flyout, at the old place) for a moment
            // after Show(), before the move and the first new frame. Keep it cloaked until that frame is drawn.
            cloaked = NativeMethods.SetCloaked(_hwnd, true);
            Root.BeginAnimation(OpacityProperty, null);
            Root.Opacity = 0;
            if (!IsVisible)
            {
                Show();
            }

            // Move onto the target monitor first so WPF applies that monitor's DPI before we measure.
            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, workArea.Left, workArea.Top, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            ApplyMaxHeight();
            UpdateLayout();
            Reposition();
        }
        finally
        {
            _positioning = false;
        }

        Activate();
        NativeMethods.SetForegroundWindow(_hwnd);
        if (cloaked)
        {
            UncloakWhenDrawn();
        }
        else
        {
            AnimateIn();
        }

        if (anchor is null)
        {
            FocusFirstItem(); // opened from the keyboard: make arrow keys work right away
        }
    }

    /// <summary>
    /// Shows the window once its new (transparent) frame is on it. The render pass only hands the frame to WPF's render
    /// thread, which draws it a little later; uncloaking right after the pass now and then showed the old flyout for a moment.
    /// </summary>
    private void UncloakWhenDrawn()
    {
        int show = ++_showCount;
        int frames = 0;
        System.Windows.Media.CompositionTarget.Rendering += OnRendering;

        void OnRendering(object? sender, EventArgs e)
        {
            if (show == _showCount && IsVisible && ++frames < FramesUntilDrawn)
            {
                return;
            }

            System.Windows.Media.CompositionTarget.Rendering -= OnRendering;
            if (show == _showCount && IsVisible)
            {
                NativeMethods.SetCloaked(_hwnd, false);
                AnimateIn();
            }
        }
    }

    public void HideFlyout()
    {
        if (!IsVisible)
        {
            return;
        }

        _hiddenAt = Environment.TickCount64;
        if (DataContext is FlyoutViewModel vm)
        {
            foreach (var item in vm.BluetoothDevices.Cast<DeviceItemViewModel>().Concat(vm.OutputDevices).Concat(vm.InputDevices).ToList()) // a new name re-sorts the lists
            {
                if (item.IsRenaming)
                {
                    item.CommitRename();
                }
            }
        }

        // The frame kept for the next Show() is a transparent one (see ShowAt).
        Root.BeginAnimation(OpacityProperty, null);
        Root.Opacity = 0;
        Hide();
    }

    private void ApplyMaxHeight()
    {
        // Window = flyout + 2 * shadow margin; leave the gap on both ends.
        double maxWindowDips = FlyoutPlacement.ToDips(_workArea.Height, _dpi) - (2 * GapDips);
        MaxHeight = Math.Max(200, maxWindowDips);
    }

    private void Reposition()
    {
        if (_hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(_hwnd, out var rect))
        {
            return;
        }

        // The larger of the layout size and the window size: either may lag behind the other right after a change.
        int width = Math.Max(rect.Right - rect.Left, FlyoutPlacement.ToPixels(ActualWidth, _dpi));
        int height = Math.Max(rect.Bottom - rect.Top, FlyoutPlacement.ToPixels(ActualHeight, _dpi));
        int margin = FlyoutPlacement.ToPixels(GapDips, _dpi);
        var position = FlyoutPlacement.Compute(_workArea, _edge, _anchor, width, height, margin);
        NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, position.X, position.Y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    private void AnimateIn()
    {
        bool reduceMotion = !SystemParameters.ClientAreaAnimation;
        var duration = TimeSpan.FromMilliseconds(reduceMotion ? 0 : 160);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        double offset = _edge switch
        {
            TaskbarEdge.Top => -12,
            TaskbarEdge.Bottom => 12,
            _ => 0,
        };
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        SlideTransform.BeginAnimation(
            _edge is TaskbarEdge.Left or TaskbarEdge.Right ? System.Windows.Media.TranslateTransform.XProperty : System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(_edge == TaskbarEdge.Left ? -12 : _edge == TaskbarEdge.Right ? 12 : offset, 0, duration) { EasingFunction = ease });
    }

    /// <summary>Scrolling the list goes on when a volume slider comes under the pointer; the volume stays as it was.</summary>
    private void OnListWheel(object sender, MouseWheelEventArgs e)
    {
        bool overSlider = false;
        for (var element = e.OriginalSource as DependencyObject; element is not null && element != Scroller;
             element = element is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            overSlider |= element is System.Windows.Controls.Slider;
        }

        if (_wheel.ScrollsOverSlider(Environment.TickCount64, overSlider) && Scroller.ScrollableHeight > 0)
        {
            e.Handled = true;
            Scroller.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        }
    }

    /// <summary>The first Bluetooth device, not the first control: that one is the Wi-Fi switch, and Space would turn Wi-Fi off.</summary>
    private void FocusFirstItem()
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (!BluetoothList.IsVisible || !BluetoothList.HasItems || !BluetoothList.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))
            {
                BluetoothHeader.Focus();
            }
        });
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.FocusedElement is not System.Windows.Controls.TextBox)
        {
            HideFlyout();
            e.Handled = true;
        }
        else if (e.Key is Key.Down or Key.Up && Keyboard.FocusedElement is not System.Windows.Controls.Slider)
        {
            var direction = e.Key == Key.Down ? FocusNavigationDirection.Next : FocusNavigationDirection.Previous;
            (Keyboard.FocusedElement as UIElement ?? this).MoveFocus(new TraversalRequest(direction));
            e.Handled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Alt+F4 hides instead of destroying (the app lives in the tray).
        if (!App.IsShuttingDown)
        {
            e.Cancel = true;
            HideFlyout();
        }

        base.OnClosing(e);
    }

    private void OnOpenBluetoothSettings(object sender, RoutedEventArgs e) => OpenUri("ms-settings:bluetooth");

    private void OnOpenSoundSettings(object sender, RoutedEventArgs e) => OpenUri("ms-settings:sound");

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Renders the visible flyout to a PNG (diagnostics / documentation).</summary>
    internal void SaveSnapshot(string path)
    {
        Root.BeginAnimation(OpacityProperty, null);
        Root.Opacity = 1;
        SlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        SlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        UpdateLayout();
        var scale = _dpi / 96.0;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(ActualWidth * scale), (int)Math.Ceiling(ActualHeight * scale), _dpi, _dpi, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render((System.Windows.Media.Visual)Content);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = System.IO.File.Create(path);
        encoder.Save(stream);
    }

    internal void OpenUri(string uri)
    {
        HideFlyout();
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Error("Opening " + uri, ex);
        }
    }
}
