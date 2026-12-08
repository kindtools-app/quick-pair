using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using DeviceTray.Core.ViewModels;

namespace DeviceTray.App.Views;

/// <summary>Collapsed for null or empty strings.</summary>
public sealed class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null || (value is string s && s.Length == 0) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Inline rename box: focuses and selects all when shown, Enter commits, Esc cancels, losing focus commits.
/// </summary>
public static class RenameBehavior
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(RenameBehavior), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box || e.NewValue is not true)
        {
            return;
        }

        box.IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is true)
            {
                box.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    box.Focus();
                    Keyboard.Focus(box);
                    box.SelectAll();
                });
            }
        };
        box.PreviewKeyDown += (_, args) =>
        {
            if (box.DataContext is not DeviceItemViewModel vm)
            {
                return;
            }

            if (args.Key == Key.Enter)
            {
                vm.CommitRename();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape)
            {
                vm.CancelRename();
                args.Handled = true; // don't close the flyout
            }
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            if (box.DataContext is DeviceItemViewModel { IsRenaming: true } vm)
            {
                vm.CommitRename();
            }
        };
    }
}

/// <summary>Mouse wheel over a slider changes its value (like the Windows volume flyout).</summary>
public static class SliderBehavior
{
    public static readonly DependencyProperty WheelChangeProperty = DependencyProperty.RegisterAttached(
        "WheelChange", typeof(double), typeof(SliderBehavior), new PropertyMetadata(0.0, OnChanged));

    public static double GetWheelChange(DependencyObject d) => (double)d.GetValue(WheelChangeProperty);

    public static void SetWheelChange(DependencyObject d, double value) => d.SetValue(WheelChangeProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider)
        {
            return;
        }

        slider.PreviewMouseWheel -= OnWheel;
        if (e.NewValue is double step && step > 0)
        {
            slider.PreviewMouseWheel += OnWheel;
        }
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var slider = (Slider)sender;
        double step = GetWheelChange(slider) * (e.Delta / 120.0);
        slider.Value = Math.Clamp(slider.Value + step, slider.Minimum, slider.Maximum);
        e.Handled = true;
    }
}

/// <summary>
/// Plays the Windows "Default Beep" after the user changes the volume of the default playback device, like the
/// Windows volume slider does. It plays on the default device, so other devices stay silent.
/// Changes made outside the app (no pointer or keyboard on the slider) don't beep.
/// </summary>
public static class VolumeFeedback
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(VolumeFeedback), new PropertyMetadata(false, OnChanged));

    private static readonly DependencyProperty TimerProperty = DependencyProperty.RegisterAttached(
        "Timer", typeof(DispatcherTimer), typeof(VolumeFeedback));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider)
        {
            return;
        }

        slider.ValueChanged -= OnValueChanged;
        if (e.NewValue is true)
        {
            slider.ValueChanged += OnValueChanged;
        }
    }

    private static void OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var slider = (Slider)sender;
        if (!slider.IsMouseOver && !slider.IsKeyboardFocused)
        {
            return; // changed by Windows or another app
        }

        if (slider.GetValue(TimerProperty) is not DispatcherTimer timer)
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (_, _) => OnSettled(slider, timer);
            slider.SetValue(TimerProperty, timer);
        }

        timer.Stop();
        timer.Start();
    }

    private static void OnSettled(Slider slider, DispatcherTimer timer)
    {
        if (Mouse.LeftButton == MouseButtonState.Pressed && slider.IsMouseCaptureWithin)
        {
            return; // still dragging: wait for the next change (the timer restarts) or the release below
        }

        timer.Stop();
        if (slider.DataContext is AudioDeviceViewModel { IsOutput: true, IsDefault: true, IsMuted: false })
        {
            System.Media.SystemSounds.Beep.Play();
        }
    }
}
