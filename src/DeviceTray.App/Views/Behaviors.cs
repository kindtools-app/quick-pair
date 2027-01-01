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
/// Icon of an app's exe for the "Apps" section, or null (the row then shows a letter tile). The path comes from
/// Volume Leveler, so only absolute paths on a local drive to an existing .exe are read, never a network path.
/// </summary>
public sealed class ExeIconConverter : IValueConverter
{
    private static readonly Dictionary<string, System.Windows.Media.ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path) return null;
        if (Cache.TryGetValue(path, out var cached)) return cached;
        var icon = Load(path);
        if (Cache.Count > 200) Cache.Clear();
        Cache[path] = icon;
        return icon;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static System.Windows.Media.Imaging.BitmapSource? Load(string path)
    {
        if (path.Length is < 4 or > 1024 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            if (!System.IO.File.Exists(path) || new System.IO.DriveInfo(path[..3]).DriveType == System.IO.DriveType.Network) return null;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(32, 32));
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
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

    private static readonly DependencyProperty StepsProperty = DependencyProperty.RegisterAttached(
        "Steps", typeof(DeviceTray.Core.Layout.WheelSteps), typeof(SliderBehavior));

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
        if (slider.GetValue(StepsProperty) is not DeviceTray.Core.Layout.WheelSteps steps)
        {
            steps = new DeviceTray.Core.Layout.WheelSteps();
            slider.SetValue(StepsProperty, steps);
        }

        int step = steps.Add(e.Delta, GetWheelChange(slider));
        if (step != 0)
        {
            slider.Value = Math.Clamp(slider.Value + step, slider.Minimum, slider.Maximum);
        }

        e.Handled = true;
    }
}

/// <summary>
/// Plays the soft Kindtools volume sound (<see cref="Services.VolumeSound"/>) after the user changes the volume of the
/// default playback device, like the Windows volume slider does. It plays on the default device, so other devices stay silent.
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
            Services.VolumeSound.Play();
        }
    }
}
