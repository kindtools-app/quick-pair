using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeviceTray.App.Native;
using DeviceTray.Core.Layout;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;

namespace DeviceTray.App.Views;

/// <summary>
/// The mini bar at the right edge of the primary screen: Bluetooth switch, paired devices (lit when connected) and a
/// volume knob for the default output. It folds into a thin tab when the mouse leaves, unless pinned. The grip opens
/// the flyout on click and moves the bar up or down when dragged; the position is kept in the settings.
/// The window never takes focus, so using it doesn't pull focus from the app you are working in.
/// </summary>
public partial class MiniBarWindow : Window
{
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private static readonly TimeSpan FoldDelay = TimeSpan.FromMilliseconds(900);
    private static readonly Duration SlideDuration = new(TimeSpan.FromMilliseconds(160));

    private readonly SettingsManager _settings;
    private readonly DispatcherTimer _foldTimer;
    private readonly DispatcherTimer _beepTimer;
    private bool _expanded = true;
    private Point? _gripStart;
    private double _gripStartTop;
    private bool _gripDragged;
    private static readonly TimeSpan FullScreenPoll = TimeSpan.FromSeconds(1);
    private readonly NativeMethods.WinEventProc _onForeground; // kept in a field so the GC doesn't collect the callback
    private readonly DispatcherTimer _fullScreenTimer;
    private IntPtr _foregroundHook;
    private IntPtr _lastForeground;
    private bool _hiddenForFullScreen;

    public MiniBarWindow(FlyoutViewModel viewModel, SettingsManager settings)
    {
        InitializeComponent();
        DataContext = viewModel;
        _settings = settings;
        _foldTimer = new DispatcherTimer { Interval = FoldDelay };
        _foldTimer.Tick += (_, _) =>
        {
            _foldTimer.Stop();
            if (!IsMouseOver && !Pinned && !Knob.IsMouseCaptured && !Grip.IsMouseCaptured)
            {
                Fold(animate: true);
            }
        };
        _beepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _beepTimer.Tick += (_, _) => PlayVolumeFeedback();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.HideFromAltTab(hwnd);
            long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE));
        };
        SizeChanged += (_, _) => PlaceVertically();
        MouseEnter += (_, _) => _foldTimer.Stop();
        MouseLeave += (_, _) =>
        {
            if (!Pinned)
            {
                _foldTimer.Start();
            }
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;

        // Windows can push a topmost window below normal ones (it happened under Claude desktop), so the bar takes its
        // place on top back whenever another app becomes active, and steps aside while that app is full screen.
        _onForeground = (_, _, _, _, _, _, _) => Dispatcher.BeginInvoke(CheckForeground);
        _fullScreenTimer = new DispatcherTimer { Interval = FullScreenPoll };
        _fullScreenTimer.Tick += (_, _) => CheckForeground(); // a video or game can go full screen without a focus change
        Loaded += (_, _) =>
        {
            _foregroundHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _onForeground,
                0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
            _fullScreenTimer.Start();
        };
        Closed += (_, _) =>
        {
            _fullScreenTimer.Stop();
            if (_foregroundHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }
        };

        UpdatePinButton();
        if (!Pinned)
        {
            Fold(animate: false);
        }
    }

    /// <summary>Raised when the grip is clicked (not dragged): open the full flyout.</summary>
    public event EventHandler? OpenRequested;

    private bool Pinned => _settings.Current.MiniBarPinned;

    /// <summary>Re-reads texts after the UI language changed.</summary>
    public void RefreshTexts() => UpdatePinButton();

    private static Rect WorkArea => SystemParameters.WorkArea;

    private void PlaceVertically()
    {
        var area = WorkArea;
        double height = ActualHeight > 0 ? ActualHeight : 200;
        Left = area.Right - Width;
        Top = area.Top + ((area.Height - height) * _settings.Current.MiniBarPosition);
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(PlaceVertically);

    // ---- Staying on top / stepping aside for full screen ----------------------------------------------------------

    /// <summary>
    /// Hides the bar while the active app is full screen on the bar's monitor; otherwise shows it and, when another app
    /// has just become active, puts it back on top of the normal windows (without taking focus).
    /// </summary>
    private void CheckForeground()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var foreground = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || foreground == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.GetWindowThreadProcessId(foreground, out uint processId);
        if (processId == (uint)Environment.ProcessId)
        {
            return; // our own flyout or settings: leave the bar as it is
        }

        bool fullScreen = NativeMethods.GetWindowRect(foreground, out var rect)
            && FullScreenCheck.IsFullScreen(
                rect.ToPixelRect(), NativeMethods.GetMonitorOfWindow(hwnd), NativeMethods.IsZoomed(foreground), NativeMethods.GetClassName(foreground));

        if (fullScreen)
        {
            if (!_hiddenForFullScreen)
            {
                _hiddenForFullScreen = true;
                Hide();
            }

            _lastForeground = foreground;
            return;
        }

        bool reassert = foreground != _lastForeground;
        _lastForeground = foreground;
        if (_hiddenForFullScreen)
        {
            _hiddenForFullScreen = false;
            Show();
            reassert = true;
        }

        if (reassert)
        {
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private void Expand()
    {
        _foldTimer.Stop();
        if (_expanded)
        {
            return;
        }

        _expanded = true;
        Bar.Visibility = Visibility.Visible;
        Slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, new DoubleAnimation(0, SlideDuration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        Tab.BeginAnimation(OpacityProperty, new DoubleAnimation(0, SlideDuration));
        Tab.IsHitTestVisible = false;
    }

    private void Fold(bool animate)
    {
        if (!_expanded)
        {
            return;
        }

        _expanded = false;
        Tab.IsHitTestVisible = true;
        double offset = Bar.Width + 2;
        if (!animate)
        {
            Slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
            Slide.X = offset;
            Tab.BeginAnimation(OpacityProperty, null);
            Tab.Opacity = 0.85;
            Bar.Visibility = Visibility.Hidden;
            return;
        }

        var slide = new DoubleAnimation(offset, SlideDuration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        slide.Completed += (_, _) =>
        {
            if (!_expanded)
            {
                Bar.Visibility = Visibility.Hidden; // a hidden bar can't catch the mouse over the tab
            }
        };
        Slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, slide);
        Tab.BeginAnimation(OpacityProperty, new DoubleAnimation(0.85, SlideDuration));
    }

    private void OnTabEnter(object sender, MouseEventArgs e) => Expand();

    private void OnTabClick(object sender, MouseButtonEventArgs e)
    {
        Expand();
        e.Handled = true;
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _settings.Update(s => s.MiniBarPinned = !s.MiniBarPinned);
        UpdatePinButton();
        if (!Pinned && !IsMouseOver)
        {
            _foldTimer.Start();
        }
    }

    private void UpdatePinButton()
    {
        PinButton.Content = Pinned ? "" : ""; // Unpin / Pin
        string tip = Strings.Get(Pinned ? "MiniBar_Unpin" : "MiniBar_Pin");
        PinButton.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(PinButton, tip);
        PinButton.Foreground = Pinned
            ? (System.Windows.Media.Brush)FindResource("Brush.Accent")
            : (System.Windows.Media.Brush)FindResource("Brush.TextSecondary");
    }

    // ---- Grip: click = open flyout, drag = move -------------------------------------------------------------------

    private void OnGripDown(object sender, MouseButtonEventArgs e)
    {
        _gripStart = PointToScreenDips(e.GetPosition(this));
        _gripStartTop = Top;
        _gripDragged = false;
        Grip.CaptureMouse();
        e.Handled = true;
    }

    private void OnGripMove(object sender, MouseEventArgs e)
    {
        if (_gripStart is not { } start || !Grip.IsMouseCaptured)
        {
            return;
        }

        double dy = PointToScreenDips(e.GetPosition(this)).Y - start.Y;
        if (!_gripDragged && Math.Abs(dy) < 4)
        {
            return;
        }

        _gripDragged = true;
        var area = WorkArea;
        Top = Math.Clamp(_gripStartTop + dy, area.Top, Math.Max(area.Top, area.Bottom - ActualHeight));
    }

    private void OnGripUp(object sender, MouseButtonEventArgs e)
    {
        bool click = _gripStart is not null && !_gripDragged;
        _gripStart = null;
        Grip.ReleaseMouseCapture();
        e.Handled = true;
        if (click)
        {
            OpenRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        var area = WorkArea;
        double range = area.Height - ActualHeight;
        double position = range > 0 ? (Top - area.Top) / range : 0.5;
        _settings.Update(s => s.MiniBarPosition = position);
    }

    private Point PointToScreenDips(Point local)
    {
        var screen = PointToScreen(local);
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget is { } target ? target.TransformFromDevice.Transform(screen) : screen;
    }

    // ---- Volume knob ----------------------------------------------------------------------------------------------

    private void OnKnobToolTip(object sender, System.Windows.Controls.ToolTipEventArgs e)
    {
        if (Knob.DataContext is AudioDeviceViewModel device)
        {
            Knob.ToolTip = Strings.Format("MiniBar_Volume", device.DisplayName, (int)device.Volume);
        }
        else
        {
            e.Handled = true;
        }
    }

    private void OnKnobChanged(object? sender, EventArgs e)
    {
        if (Knob.DataContext is AudioDeviceViewModel device)
        {
            Knob.ToolTip = Strings.Format("MiniBar_Volume", device.DisplayName, (int)device.Volume);
        }

        _beepTimer.Stop();
        _beepTimer.Start();
    }

    /// <summary>The soft volume sound once the knob stops turning, like the Windows volume slider (default output only).</summary>
    private void PlayVolumeFeedback()
    {
        if (Knob.IsMouseCaptured)
        {
            return; // still dragging; the next change restarts the timer
        }

        _beepTimer.Stop();
        if (Knob.DataContext is AudioDeviceViewModel { IsOutput: true, IsDefault: true, IsMuted: false })
        {
            Services.VolumeSound.Play();
        }
    }
}
