using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using DeviceTray.App.Native;
using DeviceTray.App.Services;
using Kindtools.Common.Windows;
using DeviceTray.Core;
using DeviceTray.Core.Hotkeys;
using DeviceTray.Core.Layout;
using DeviceTray.Core.ViewModels;

namespace DeviceTray.App.Views;

public partial class SettingsWindow : Window
{
    private const double PreferredMaxHeight = 900;

    private readonly SettingsViewModel _viewModel;
    private readonly Action<bool> _suspendHotkeys;

    internal SettingsWindow(SettingsViewModel viewModel, Action<bool> suspendHotkeys, bool dark)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _suspendHotkeys = suspendHotkeys;
        DataContext = viewModel;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/DeviceTray.ico"));
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Kindtools Quick Pair {version?.ToString(3)}";

        OpenFlyoutBox.HotkeyRecorded += (_, text) => _viewModel.SetHotkey(HotkeyAction.OpenFlyout, text);
        CycleOutputBox.HotkeyRecorded += (_, text) => _viewModel.SetHotkey(HotkeyAction.CycleOutput, text);
        MuteMicrophoneBox.HotkeyRecorded += (_, text) => _viewModel.SetHotkey(HotkeyAction.MuteMicrophone, text);
        OpenFlyoutBox.RecordingChanged += (_, recording) => _suspendHotkeys(recording);
        CycleOutputBox.RecordingChanged += (_, recording) => _suspendHotkeys(recording);
        MuteMicrophoneBox.RecordingChanged += (_, recording) => _suspendHotkeys(recording);
        SourceInitialized += (_, _) =>
        {
            ApplyTitleBar(dark);
            FitHeight();
        };
        ContentRendered += (_, _) => KeepInside();
        SizeChanged += (_, _) => KeepInside(); // another language or an error message can make the window grow
        LocationChanged += (_, _) => FitHeight(); // moved to a lower screen
        DpiChanged += (_, _) => FitHeight();
    }

    /// <summary>The work area of the window's monitor, in this window's DIPs.</summary>
    private Rect WorkArea()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.GetWindowRect(hwnd, out var rect);
        var (_, area, _) = NativeMethods.GetMonitorFromPoint((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleY;
        return new Rect(area.Left / scale, area.Top / scale, area.Width / scale, area.Height / scale);
    }

    private void FitHeight()
    {
        double max = WindowFit.MaxHeight(WorkArea().Height, PreferredMaxHeight);
        if (Math.Abs(max - MaxHeight) > 0.5)
        {
            MaxHeight = max;
        }
    }

    private void KeepInside()
    {
        if (!IsLoaded || WindowState != WindowState.Normal || System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
        {
            return; // never pull the window out of the user's hand
        }

        var area = WorkArea();
        double top = WindowFit.KeepInside(area.Top, area.Bottom, Top, ActualHeight);
        if (Math.Abs(top - Top) > 0.5)
        {
            Top = top;
        }
    }

    public void ApplyTitleBar(bool dark)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetDarkTitleBar(hwnd, dark);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _suspendHotkeys(false);
        base.OnClosing(e);
    }

    /// <summary>The "About Quick Pair" link: the app owns the About window.</summary>
    public event EventHandler? AboutRequested;

    private void OnOpenAbout(object sender, RoutedEventArgs e) => AboutRequested?.Invoke(this, EventArgs.Empty);

    private void OnSupport(object sender, RoutedEventArgs e) => Shell.Open(AppLinks.Support);

    private void OnOpenSettingsFolder(object sender, RoutedEventArgs e) =>
        Open(Path.GetDirectoryName(_viewModel.SettingsFilePath) ?? string.Empty);

    private void OnOpenLog(object sender, RoutedEventArgs e) => Open(Log.FilePath);

    private static void Open(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Error("Opening " + path, ex);
        }
    }
}
