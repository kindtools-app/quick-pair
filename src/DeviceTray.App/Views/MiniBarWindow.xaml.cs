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
/// The mini bar at the right or left edge of the main screen or another chosen one: Bluetooth switch, paired devices (lit when connected) and a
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
    private bool _refreshAfterFullScreen;
    private IntPtr _powerNotification;
    private bool _displayOff;
    private PixelRect _loggedPlace;
    private ScreenEdge _edge = ScreenEdge.Right;
    private bool _pinned;
    private string _monitorId = string.Empty;
    private PixelPoint? _monitorPoint;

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
            HwndSource.FromHwnd(hwnd)?.AddHook(OnWindowMessage);
            _powerNotification = NativeMethods.RegisterDisplayStateNotification(hwnd);
        };
        SizeChanged += (_, _) => Place();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place); // moved to a monitor with another scale
        MouseEnter += (_, _) => _foldTimer.Stop();
        MouseLeave += (_, _) =>
        {
            if (!Pinned)
            {
                _foldTimer.Start();
            }
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Closed += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            if (_powerNotification != IntPtr.Zero)
            {
                NativeMethods.UnregisterPowerSettingNotification(_powerNotification);
                _powerNotification = IntPtr.Zero;
            }
        };

        // Windows can push a topmost window below normal ones (it happened under Claude desktop), so the bar takes its
        // place on top back whenever another app becomes active, and steps aside while that app is full screen.
        _onForeground = (_, _, _, _, _, _, _) => Dispatcher.BeginInvoke(CheckForeground);
        _fullScreenTimer = new DispatcherTimer { Interval = FullScreenPoll };
        _fullScreenTimer.Tick += (_, _) =>
        {
            CheckForeground(); // a video or game can go full screen without a focus change
            CheckPlace();
        };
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

        _pinned = Pinned;
        ShowEdge();
        UpdatePinButton();
        if (!Pinned)
        {
            Fold(animate: false);
        }
    }

    /// <summary>Raised when the grip is clicked (not dragged): open the full flyout.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>Raised (with the reason) when the screen came back or changed: the owner replaces the window with a new one.</summary>
    public event EventHandler<string>? RefreshRequested;

    private bool Pinned => _settings.Current.MiniBarPinned;

    /// <summary>Re-reads texts after the UI language changed.</summary>
    public void RefreshTexts() => UpdatePinButton();

    private bool LeftEdge => _settings.Current.MiniBarEdge == ScreenEdge.Left;

    /// <summary>Follows changes made in the Settings window: edge, monitor, folding.</summary>
    public void ApplySettings()
    {
        if (_pinned != Pinned)
        {
            _pinned = Pinned;
            UpdatePinButton();
            if (Pinned)
            {
                Expand();
            }
            else if (!IsMouseOver)
            {
                _foldTimer.Start();
            }
        }

        if (_edge != _settings.Current.MiniBarEdge || _monitorId != _settings.Current.MiniBarMonitor)
        {
            ShowEdge();
            Place();
        }
    }

    /// <summary>Turns the bar towards the middle of the screen: round corners, tab, sliding direction, tooltips.</summary>
    private void ShowEdge()
    {
        _edge = _settings.Current.MiniBarEdge;
        var side = LeftEdge ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Host.HorizontalAlignment = Bar.HorizontalAlignment = Tab.HorizontalAlignment = side;
        Bar.CornerRadius = LeftEdge ? new CornerRadius(0, 12, 12, 0) : new CornerRadius(12, 0, 0, 12);
        Bar.BorderThickness = LeftEdge ? new Thickness(0, 1, 1, 1) : new Thickness(1, 1, 0, 1);
        Tab.CornerRadius = LeftEdge ? new CornerRadius(0, 4, 4, 0) : new CornerRadius(4, 0, 0, 4);
        Resources["TipPlacement"] = LeftEdge ? System.Windows.Controls.Primitives.PlacementMode.Right : System.Windows.Controls.Primitives.PlacementMode.Left;
        if (!_expanded)
        {
            Slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
            Slide.X = FoldedOffset;
        }
    }

    private double FoldedOffset => (Bar.Width + 2) * (LeftEdge ? -1 : 1);

    /// <summary>The chosen monitor, or the main one while it is disconnected.</summary>
    private (PixelRect Monitor, PixelRect WorkArea, double Dpi) BarMonitor
    {
        get
        {
            // Looked up once and again after a display change: this runs every second.
            if (_monitorPoint is null || _monitorId != _settings.Current.MiniBarMonitor)
            {
                _monitorId = _settings.Current.MiniBarMonitor;
                _monitorPoint = _monitorId.Length > 0 && DisplayPicker.Find(NativeMethods.GetDisplays(), _monitorId) is { Bounds: var b }
                    ? new PixelPoint(b.Left + (b.Width / 2), b.Top + (b.Height / 2))
                    : new PixelPoint(0, 0);
            }

            return NativeMethods.GetMonitorFromPoint(_monitorPoint.Value.X, _monitorPoint.Value.Y);
        }
    }

    /// <summary>
    /// The bar's monitor's work area in this window's DIPs, asked from Windows every time. SystemParameters.WorkArea is
    /// cached and uses the DPI the app started with, which is wrong after a monitor was switched off, replaced or rescaled.
    /// </summary>
    private Rect WorkArea
    {
        get
        {
            var (_, area, monitorDpi) = BarMonitor;
            double scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? (monitorDpi / 96.0);
            return new Rect(area.Left / scale, area.Top / scale, area.Width / scale, area.Height / scale);
        }
    }

    private void Place()
    {
        var area = WorkArea;
        FitDeviceList(area.Height);
        double height = ActualHeight > 0 ? ActualHeight : 200;
        Left = LeftEdge ? area.Left : area.Right - Width;
        Top = area.Top + (Math.Max(0, area.Height - height) * _settings.Current.MiniBarPosition);
    }

    /// <summary>With more devices than fit on the screen the list scrolls (mouse wheel), so the knob and the pin stay reachable.</summary>
    private void FitDeviceList(double workHeight)
    {
        if (ActualHeight <= 0)
        {
            return;
        }

        const double rowHeight = 44; // Button.Round with its margin
        // From the parts, not from the window: Windows itself cuts a window that is higher than the screen.
        double rest = Bar.Margin.Top + Bar.Margin.Bottom + Bar.Padding.Top + Bar.Padding.Bottom + Bar.BorderThickness.Top + Bar.BorderThickness.Bottom
            + BarPanel.Children.Cast<UIElement>().Where(c => c != DeviceScroller).Sum(c => c.DesiredSize.Height);
        double max = rest + DeviceScroller.ExtentHeight <= workHeight
            ? double.PositiveInfinity
            : MiniBarList.MaxHeight(workHeight, rest, rowHeight);
        if (!DeviceScroller.MaxHeight.Equals(max))
        {
            DeviceScroller.MaxHeight = max;
        }
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        _monitorPoint = null;
        Place();
        RequestRefresh("display settings changed");
    });

    // ---- Coming back after the screen was off or changed -----------------------------------------------------------

    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock or Microsoft.Win32.SessionSwitchReason.ConsoleConnect
            or Microsoft.Win32.SessionSwitchReason.RemoteConnect)
        {
            Dispatcher.BeginInvoke(() => RequestRefresh("session " + e.Reason));
        }
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            Dispatcher.BeginInvoke(() => RequestRefresh("resumed from sleep"));
        }
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (NativeMethods.TryGetDisplayState(message, wParam, lParam, out bool off))
        {
            bool cameBack = _displayOff && !off;
            _displayOff = off;
            if (cameBack)
            {
                RequestRefresh("screen turned back on");
            }
        }

        return IntPtr.Zero;
    }

    private void RequestRefresh(string reason)
    {
        if (_hiddenForFullScreen)
        {
            _refreshAfterFullScreen = true; // don't put a new bar over the game
            return;
        }

        RefreshRequested?.Invoke(this, reason);
    }

    /// <summary>Puts the bar back when it isn't visible at its place although it should be (logged, to learn why it happens).</summary>
    private void CheckPlace()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || _hiddenForFullScreen || _displayOff || Grip.IsMouseCaptured || !NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            return;
        }

        if (!NativeMethods.IsWindowVisible(hwnd))
        {
            RequestRefresh("the window was hidden");
            return;
        }

        var (_, area, _) = BarMonitor;
        var bar = rect.ToPixelRect();
        if (MiniBarPlacement.IsMisplaced(bar, area, _settings.Current.MiniBarPosition, LeftEdge))
        {
            var place = MiniBarPlacement.Compute(area, bar.Width, bar.Height, _settings.Current.MiniBarPosition, LeftEdge);
            if (bar != _loggedPlace)
            {
                _loggedPlace = bar;
                Services.Log.Info($"Mini bar was at {bar}, work area {area}: moved back to {place}");
            }

            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, place.X, place.Y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }
    }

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
            if (_refreshAfterFullScreen)
            {
                _refreshAfterFullScreen = false;
                RequestRefresh("screen changed during a full-screen app");
            }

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
        double offset = FoldedOffset;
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
        ApplySettings();
    }

    private void UpdatePinButton()
    {
        PinButton.Content = Pinned ? "" : ""; // Unpin / Pin
        string tip = Strings.Get(Pinned ? "MiniBar_Unpin" : "MiniBar_Pin");
        PinButton.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(PinButton, tip);
        PinButton.SetResourceReference(ForegroundProperty, Pinned ? "Brush.Accent" : "Brush.TextSecondary"); // follows a theme change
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
