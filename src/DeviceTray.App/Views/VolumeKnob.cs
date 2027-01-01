using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;

namespace DeviceTray.App.Views;

/// <summary>
/// A round volume knob: a 270° arc with the value in the middle. Turn it with the mouse wheel (or drag up/down,
/// or the arrow keys); a click toggles mute through <see cref="MuteCommand"/>.
/// </summary>
public sealed class VolumeKnob : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(VolumeKnob),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender, null, (_, value) => Math.Clamp((double)value, 0, 100)));

    public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(
        nameof(IsMuted), typeof(bool), typeof(VolumeKnob), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WheelStepProperty = DependencyProperty.Register(
        nameof(WheelStep), typeof(double), typeof(VolumeKnob), new PropertyMetadata(2.0));

    public static readonly DependencyProperty MuteCommandProperty = DependencyProperty.Register(
        nameof(MuteCommand), typeof(ICommand), typeof(VolumeKnob));

    public static readonly DependencyProperty TrackBrushProperty = RegisterBrush(nameof(TrackBrush));

    public static readonly DependencyProperty ValueBrushProperty = RegisterBrush(nameof(ValueBrush));

    public static readonly DependencyProperty MutedBrushProperty = RegisterBrush(nameof(MutedBrush));

    public static readonly DependencyProperty ForegroundProperty = RegisterBrush(nameof(Foreground));

    private const double StartAngle = 135; // degrees, clockwise from +x (screen coordinates)
    private const double SweepAngle = 270;
    private const double DragPixelsPerPoint = 2;

    private readonly DeviceTray.Core.Layout.WheelSteps _wheel = new();
    private Point? _dragStart;
    private double _dragStartValue;
    private bool _dragged;

    public VolumeKnob()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        FocusVisualStyle = null;
    }

    /// <summary>Raised after the user changed the value (wheel, drag or keys), not for changes coming from a binding.</summary>
    public event EventHandler? UserChanged;

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public bool IsMuted
    {
        get => (bool)GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    public double WheelStep
    {
        get => (double)GetValue(WheelStepProperty);
        set => SetValue(WheelStepProperty, value);
    }

    public ICommand? MuteCommand
    {
        get => (ICommand?)GetValue(MuteCommandProperty);
        set => SetValue(MuteCommandProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? ValueBrush
    {
        get => (Brush?)GetValue(ValueBrushProperty);
        set => SetValue(ValueBrushProperty, value);
    }

    public Brush? MutedBrush
    {
        get => (Brush?)GetValue(MutedBrushProperty);
        set => SetValue(MutedBrushProperty, value);
    }

    public Brush? Foreground
    {
        get => (Brush?)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new KnobPeer(this);

    protected override void OnRender(DrawingContext drawingContext)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0)
        {
            return;
        }

        // Hit-testable background so the wheel works anywhere on the knob.
        drawingContext.DrawEllipse(Brushes.Transparent, null, new Point(ActualWidth / 2, ActualHeight / 2), size / 2, size / 2);

        double thickness = Math.Max(3, size * 0.1);
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double radius = (size - thickness) / 2;
        var track = new Pen(TrackBrush ?? Brushes.Gray, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        drawingContext.DrawGeometry(null, track, Arc(center, radius, StartAngle, SweepAngle));

        double fraction = Math.Clamp(Value / 100.0, 0, 1);
        if (fraction > 0.004)
        {
            var brush = IsMuted ? MutedBrush ?? Brushes.IndianRed : ValueBrush ?? Brushes.DodgerBlue;
            var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            drawingContext.DrawGeometry(null, pen, Arc(center, radius, StartAngle, SweepAngle * fraction));
        }

        string label = IsMuted ? "" : ((int)Math.Round(Value)).ToString(CultureInfo.CurrentCulture);
        var typeface = IsMuted
            ? new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
            : new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var text = new FormattedText(
            label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size * 0.28,
            IsMuted ? MutedBrush ?? Brushes.IndianRed : Foreground ?? Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        drawingContext.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        ChangeBy(_wheel.Add(e.Delta, WheelStep));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _dragStart = e.GetPosition(this);
        _dragStartValue = Value;
        _dragged = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragStart is not { } start || !IsMouseCaptured)
        {
            return;
        }

        double dy = start.Y - e.GetPosition(this).Y;
        if (!_dragged && Math.Abs(dy) < 4)
        {
            return;
        }

        _dragged = true;
        SetByUser(_dragStartValue + (dy / DragPixelsPerPoint));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        bool wasClick = _dragStart is not null && !_dragged;
        _dragStart = null;
        ReleaseMouseCapture();
        if (wasClick && MuteCommand is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }

        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double? step = e.Key switch
        {
            Key.Up or Key.Right => 2,
            Key.Down or Key.Left => -2,
            Key.PageUp => 10,
            Key.PageDown => -10,
            _ => null,
        };
        if (step is { } s)
        {
            ChangeBy(s);
            e.Handled = true;
        }
        else if (e.Key is Key.Space or Key.Enter && MuteCommand is { } command && command.CanExecute(null))
        {
            command.Execute(null);
            e.Handled = true;
        }
    }

    private static DependencyProperty RegisterBrush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(VolumeKnob), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static PathGeometry Arc(Point center, double radius, double startDeg, double sweepDeg)
    {
        Point At(double deg)
        {
            double rad = deg * Math.PI / 180;
            return new Point(center.X + (radius * Math.Cos(rad)), center.Y + (radius * Math.Sin(rad)));
        }

        var figure = new PathFigure { StartPoint = At(startDeg), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment(At(startDeg + sweepDeg), new Size(radius, radius), 0, sweepDeg > 180, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    private void ChangeBy(double delta) => SetByUser(Value + delta);

    private void SetByUser(double value)
    {
        double rounded = Math.Clamp(Math.Round(value), 0, 100);
        if (Math.Abs(rounded - Value) < 0.5)
        {
            return;
        }

        SetCurrentValue(ValueProperty, rounded);
        UserChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Screen readers see the knob as a 0-100 range.</summary>
    private sealed class KnobPeer(VolumeKnob owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider
    {
        public bool IsReadOnly => false;

        public double LargeChange => 10;

        public double Maximum => 100;

        public double Minimum => 0;

        public double SmallChange => 2;

        double IRangeValueProvider.Value => owner.Value;

        public void SetValue(double value) => owner.SetByUser(value);

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.RangeValue ? this : base.GetPattern(patternInterface);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

        protected override string GetClassNameCore() => nameof(VolumeKnob);
    }
}
