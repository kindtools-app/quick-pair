using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using DeviceTray.App.Native;
using DeviceTray.App.Services;
using DeviceTray.App.Views;
using DeviceTray.Core.Hotkeys;
using DeviceTray.Core.Layout;
using DeviceTray.Core.Localization;
using DeviceTray.Core.Services;
using DeviceTray.Core.Settings;
using DeviceTray.Core.ViewModels;
using DeviceTray.Platform;
using DeviceTray.Platform.Audio;
using DeviceTray.Platform.Bluetooth;
using DeviceTray.Platform.Leveler;
using DeviceTray.Platform.Wifi;
using Kindtools.Common;
using Kindtools.Common.Interop;
using Kindtools.Common.Storage;
using Kindtools.Common.Updates;
using Kindtools.Common.Windows;
using Kindtools.Common.Windows.Startup;

namespace DeviceTray.App;

/// <summary>Composition root: wires services, view-models, tray icon, hotkeys and windows.</summary>
public partial class App : Application
{
    /// <summary>"--background": started with Windows, stays in the tray.</summary>
    public const string BackgroundArgument = "--background";

    /// <summary>Single-instance object names used since Device Tray 1.0 (a new version must still find an old running one).</summary>
    private const string InstanceId = @"Local\DeviceTray-6F1C2A7E-3B9D-4C55-9E0A-8D7B21F4C3A1";

    /// <summary>The exe as attached to GitHub releases (self-update of the exe / portable build).</summary>
    private const string ExeAssetName = "QuickPair.exe";

    /// <summary>Registry value under HKCU\…\Run (exe build) and TaskId in the MSIX manifest (Store build).</summary>
    private const string RunValueName = "DeviceTray";
    private const string StartupTaskId = "DeviceTrayStartup";
    private SingleInstance? _singleInstance;
    private JsonSettingsStore? _store;
    private SettingsManager? _settings;
    private IBluetoothService? _bluetooth;
    private IAudioService? _audio;
    private IWifiService? _wifi;
    private IUsbPowerSettings? _usbPower;

    /// <summary>Read-only view of Volume Leveler (for the coming "Apps" section); null in demo mode.</summary>
    private LevelerLink? _leveler;
    private bool _demo;
    private bool _background;
    private string? _updatedFrom;
    private FlyoutViewModel? _flyoutViewModel;
    private SettingsViewModel? _settingsViewModel;
    private FlyoutWindow? _flyout;
    private SettingsWindow? _settingsWindow;
    private OsdWindow? _osd;
    private MiniBarWindow? _miniBar;
    private DispatcherTimer? _miniBarRefresh;
    private string _miniBarRefreshReason = string.Empty;
    private TrayIcon? _tray;
    private HotkeyRegistrar? _hotkeys;
    private ThemeManager? _theme;
    private IStartupRegistration? _startup;
    private Window? _menuHost;
    private DispatcherTimer? _tooltipTimer;
    private DataLocation? _location;
    private CultureInfo _systemUiCulture = CultureInfo.CurrentUICulture;
    private UpdateChecker? _updates;
    private UpdateCheckResult? _lastUpdate;
    private DispatcherTimer? _updateTimer;
    private HttpClient? _http;
    private AboutViewModel? _aboutViewModel;
    private AboutWindow? _aboutWindow;

    private static Version AppVersion { get; } = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);

    private AppEdition Edition => PackageInfo.EditionFor(_location?.IsPortable == true);

    internal static bool IsShuttingDown { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // --demo: made-up devices for screenshots. Runs next to a normal instance; leaves autostart and hotkeys alone.
        _demo = e.Args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));
        string instance = InstanceId + (_demo ? ".Demo" : string.Empty);

        // Started by a self-update: the old exe is still closing, wait for it instead of signalling it.
        _updatedFrom = UpdateInstaller.TryGetUpdatedFrom(e.Args, out var from) ? from : null;
        _singleInstance = new SingleInstance(instance + ".Mutex", instance + ".Show", waitForPrevious: _updatedFrom is null ? default : TimeSpan.FromSeconds(20));
        if (!_singleInstance.IsFirstInstance)
        {
            _singleInstance.SignalShow();
            _singleInstance.Dispose();
            _singleInstance = null;
            IsShuttingDown = true;
            Shutdown();
            return;
        }

        // Portable (Data next to the exe), Store or per-user folders: decided before anything is logged or loaded.
        bool packaged = PackageInfo.IsPackaged;
        _location = DataLocation.ForCurrentProcess(DataFiles.Options, packaged);
        Log.SetFile(_location.LogPath(DataFiles.Log));
        Shell.Log = message => Log.Info(message);
        bool migrated = _location.MigrateFrom(DataFiles.ProfileSettingsDirectory, DataFiles.Settings);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error("Unhandled exception", args.ExceptionObject as Exception);
        DeviceTray.Core.Mvvm.AsyncRelayCommand.UnhandledError = ex => Log.Error("Command failed", ex);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        bool background = _background = e.Args.Any(a => string.Equals(a, BackgroundArgument, StringComparison.OrdinalIgnoreCase))
            || PackageInfo.WasLaunchedByStartupTask();
        Log.Info($"Starting {AppVersion.ToString(3)} (background={background}, edition={Edition}, data={_location.SettingsDirectory}{(migrated ? ", settings copied from the old folder" : string.Empty)}{(_updatedFrom is null ? string.Empty : ", updated from " + _updatedFrom)})");
        if (!packaged && Environment.ProcessPath is { } exePath)
        {
            _ = CleanUpAfterUpdateAsync(exePath);
        }

        _store = new JsonSettingsStore(_location.SettingsPath(DataFiles.Settings));
        _settings = new SettingsManager(_store);
        Strings.Culture = Strings.Resolve(_settings.Current.Language, _systemUiCulture);
        if (_store.LastError is { } settingsError)
        {
            Log.Error(settingsError);
        }

        _settings.SaveFailed += (_, message) => Log.Error("Saving settings failed: " + message);

        _theme = new ThemeManager(this);
        _theme.Apply(_settings.Current.Theme);
        _theme.Changed += (_, _) => OnThemeChanged();

        if (_demo)
        {
            _bluetooth = new DemoBluetoothService();
            _audio = new DemoAudioService();
            _wifi = new DemoWifiService();
        }
        else
        {
            var bluetooth = new WinRtBluetoothService();
            bluetooth.Error += (_, message) => Log.Error(message);
            bluetooth.Info += (_, message) => Log.Info(message);
            var audio = new CoreAudioService();
            audio.Error += (_, message) => Log.Error(message);
            _bluetooth = bluetooth;
            _audio = audio;
            var wifi = new WinRtWifiService();
            wifi.Error += (_, message) => Log.Error(message);
            _wifi = wifi;
            var usbPower = new DeviceTray.Platform.Power.UsbPowerSettings();
            usbPower.Info += (_, message) => Log.Info(message);
            _usbPower = usbPower;
        }

        _flyoutViewModel = new FlyoutViewModel(_bluetooth, _audio, _settings, new WpfDispatcher(Dispatcher), wifi: _wifi, usbPower: _usbPower);
        _flyoutViewModel.OutputSwitched += OnOutputSwitched;
        _flyoutViewModel.PropertyChanged += (_, _) => ScheduleTooltipUpdate();
        _flyoutViewModel.BluetoothDevices.CollectionChanged += (_, _) => ScheduleTooltipUpdate();

        _flyoutViewModel.Apps = CreateAppsSection();
        _flyout = new FlyoutWindow { DataContext = _flyoutViewModel };
        _flyout.SettingsRequested += (_, _) => ShowSettings();
        _flyout.CreateHandle(); // before the tray icon and hotkeys exist, see CreateHandle

        if (packaged)
        {
            var task = new PackagedStartupRegistration(StartupTaskId, Strings.Get);
            task.Preload();
            _startup = task;
        }
        else
        {
            _startup = new RunKeyStartupRegistration(Environment.ProcessPath ?? string.Empty, RunValueName, BackgroundArgument, Strings.Get);
        }

        // A separate data folder (DEVICETRAY_DATA: tests, screenshots) is a test run: it must not move the user's
        // autostart entry to the test exe.
        if (!_demo && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DataFiles.OverrideVariable)))
        {
            TryRepairStartup();
        }

        _hotkeys = new HotkeyRegistrar();
        _hotkeys.Pressed += OnHotkeyPressed;
        var binder = new HotkeyBinder(_hotkeys);
        _settingsViewModel = new SettingsViewModel(_settings, _startup, binder.Apply)
        {
            SettingsFilePath = _store.FilePath,
            UsbPower = _usbPower,
            Displays = NativeMethods.GetDisplays,
#if SCREENSHOTS
            ShowUpdateSettings = false, // the Store version has no update check, so its screenshots must not show one
#else
            ShowUpdateSettings = !packaged,
#endif
        };
        _settingsViewModel.LanguageChanged += (_, _) => ApplyLanguage();
        _settingsViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.Theme))
            {
                _theme.Apply(_settings.Current.Theme);
            }
        };
        if (!_demo)
        {
            _settingsViewModel.ApplyStoredHotkeys();
        }

        _tray = new TrayIcon();
        _tray.LeftClick += (_, p) => ToggleFlyout(new PixelPoint(p.X, p.Y));
        _tray.RightClick += (_, p) => ShowTrayMenu();
        _tray.Show();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        try
        {
            _flyoutViewModel.Start();
            _leveler?.Start();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Error("Starting device services failed", ex);
            _flyoutViewModel.ShowNotice(Strings.Get("Notice_LoadFailed"));
        }

        Services.VolumeSound.Enabled = _settings.Current.VolumeSound;
        _settings.Changed += (_, _) =>
        {
            Services.VolumeSound.Enabled = _settings.Current.VolumeSound;
            UpdateMiniBar();
        };
        if (NoRenderArgs(e.Args))
        {
            UpdateMiniBar();
        }

        _singleInstance.Listen(() => Dispatcher.BeginInvoke(() => ShowFlyout(null)));
        ReportHotkeyProblems();

        if (_settings.Current.IsFirstRun)
        {
            _settings.Update(_ => { }); // creates the settings file
            _tray.ShowBalloon(
                Strings.Get("Balloon_RunningTitle"),
                $"{Strings.Get("Balloon_RunningText")} {(_settingsViewModel.OpenFlyoutHotkeyError is null ? DescribeHotkey(_settings.Current.OpenFlyoutHotkey) : string.Empty)}".TrimEnd()
                    + "\n" + Strings.Get("Balloon_PinHint"),
                () => _flyout?.OpenUri("ms-settings:taskbar")); // where Windows lets the user show the icon on the taskbar
        }

        if (!packaged)
        {
            StartUpdateChecks();
        }

        if (_updatedFrom is not null && !packaged)
        {
            _tray.ShowBalloon(
                Strings.Get("Balloon_UpdatedTitle"),
                Strings.Format("Balloon_UpdatedText", UpdateChecker.Format(AppVersion)));
        }

#if UPDATE_TEST
        if (_updates is not null && e.Args.Contains("--test-install-update", StringComparer.OrdinalIgnoreCase))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                // End-to-end test: the same path as clicking "Check for updates" and "Install and restart".
                ShowAbout();
                if (_aboutViewModel is not { } about) return;
                await about.CheckCommand.ExecuteAsync();
                Log.Info($"Test: check done, can install={about.CanInstall}");
                await about.InstallCommand.ExecuteAsync();
                Log.Info($"Test: install finished, failed={about.InstallFailed}, status={about.UpdateStatus}");
            });
        }

        int aboutUpdateIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--render-about-update", StringComparison.OrdinalIgnoreCase));
        if (_updates is { } updates && aboutUpdateIndex >= 0 && aboutUpdateIndex + 1 < e.Args.Length)
        {
            // Screenshot of the update notice: check first, then render the About window.
            string shot = e.Args[aboutUpdateIndex + 1];
            Dispatcher.BeginInvoke(async () =>
            {
                _lastUpdate = await updates.CheckAsync(includeSkipped: true);
                RenderWindowAndExit(() => { ShowAbout(); return _aboutWindow; }, shot);
            });
            return;
        }
#endif

#if SCREENSHOTS
        // Store screenshots (packaging\store-screenshots.ps1, build with -p:Screenshots=true); not in released builds
        int renderIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--render-flyout", StringComparison.OrdinalIgnoreCase));
        if (renderIndex >= 0 && renderIndex + 1 < e.Args.Length)
        {
            // --click-device <id>: click a Bluetooth row first (e.g. demo-bt-mouse shows the "can't disconnect" state)
            int clickIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--click-device", StringComparison.OrdinalIgnoreCase));
            if (clickIndex >= 0 && clickIndex + 1 < e.Args.Length)
            {
                string clickId = e.Args[clickIndex + 1];
                var clickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; // after the demo devices appear
                clickTimer.Tick += (_, _) =>
                {
                    clickTimer.Stop();
                    _ = _flyoutViewModel?.BluetoothDevices.FirstOrDefault(d => d.Id == clickId)?.ToggleAsync();
                };
                clickTimer.Start();
            }

            RenderFlyoutAndExit(e.Args[renderIndex + 1]);
            return;
        }

        foreach (var (option, show) in new (string, Func<Window?>)[]
        {
            ("--render-settings", () => { ShowSettings(); return _settingsWindow; }),
            ("--render-about", () => { ShowAbout(); return _aboutWindow; }),
        })
        {
            int index = Array.FindIndex(e.Args, a => string.Equals(a, option, StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && index + 1 < e.Args.Length)
            {
                RenderWindowAndExit(show, e.Args[index + 1]);
                return;
            }
        }
#endif

        if (!background)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => ShowFlyout(null));
        }

        ScheduleTooltipUpdate();
    }

    /// <summary>Docs / Store screenshots: shows the Settings or About window, saves its content as PNG and exits.</summary>
    private void RenderWindowAndExit(Func<Window?> show, string path)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var window = show();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                try
                {
                    if (window?.Content is System.Windows.FrameworkElement content)
                    {
                        // The client area: content plus its margin, drawn through a brush so the margin offset is kept.
                        var size = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
                        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(content);
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                            (int)Math.Ceiling(size.Width * dpi.DpiScaleX), (int)Math.Ceiling(size.Height * dpi.DpiScaleY),
                            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
                        var visual = new System.Windows.Media.DrawingVisual();
                        using (var dc = visual.RenderOpen())
                        {
                            dc.DrawRectangle(window.Background, null, new Rect(size));
                            var brush = new System.Windows.Media.VisualBrush(content) { Stretch = System.Windows.Media.Stretch.None };
                            dc.DrawRectangle(brush, null, new Rect(new Point(content.Margin.Left, content.Margin.Top), new Size(content.ActualWidth, content.ActualHeight)));
                        }

                        bitmap.Render(visual);
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                        using var stream = System.IO.File.Create(path);
                        encoder.Save(stream);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Rendering a window failed", ex);
                }

                ExitApp();
            });
        };
        timer.Start();
    }

    /// <summary>Diagnostics / docs: waits for devices, shows the flyout, saves it as PNG and exits. Changes nothing.</summary>
    private void RenderFlyoutAndExit(string path)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            ShowFlyout(null);
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                try
                {
                    _flyout?.SaveSnapshot(path);
                }
                catch (Exception ex)
                {
                    Log.Error("Rendering the flyout failed", ex);
                }

                ExitApp();
            });
        };
        timer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsShuttingDown = true;
        if (_singleInstance is null)
        {
            base.OnExit(e); // second instance that only signalled the first one
            return;
        }

        Log.Info("Exiting");
        _tooltipTimer?.Stop();
        _updateTimer?.Stop();
        _http?.Dispose();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _hotkeys?.Dispose();
        _tray?.Dispose();
        _flyoutViewModel?.Dispose();
        SafeDispose(_bluetooth);
        SafeDispose(_audio);
        SafeDispose(_wifi);
        try { _leveler?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException ex) { Log.Error("Closing the Volume Leveler link failed", ex); }
        _settings?.Flush();
        _theme?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// Follows Volume Leveler when it runs (same user, same session, verified VolumeLeveler.exe). Read-only; Quick Pair
    /// works the same without it.
    /// </summary>
    private AppsSectionViewModel CreateAppsSection()
    {
        if (_demo)
        {
            var demo = new AppsSectionViewModel(_settings!, new DemoLevelerActions());
            demo.ApplyStatus(DemoLevelerActions.Status);
            return demo;
        }

        var me = new HelloData("QuickPair", UpdateChecker.Format(AppVersion), PipeFraming.ProtocolVersion);
        LevelerActions? actions = null;
        _leveler = new LevelerLink(
            SecurePipes.Connector(LevelerPipe.App, LevelerLaunch.ExeName, me, path => Dispatcher.BeginInvoke(() => actions?.Remember(path))),
            TimeSpan.FromSeconds(5),
            message => Log.Info(message));
        actions = new LevelerActions(_settings!, _leveler, message => Log.Info(message));
        var section = new AppsSectionViewModel(_settings!, actions);
        _leveler.StatusChanged += status => Dispatcher.BeginInvoke(() => section.ApplyStatus(status));
        return section;
    }

    private static void SafeDispose(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Dispose failed", ex);
        }
    }

    private static string DescribeHotkey(string? hotkey) =>
        string.IsNullOrWhiteSpace(hotkey) ? string.Empty : Strings.Format("Balloon_RunningHotkey", hotkey);

    // ---- Flyout -------------------------------------------------------------------------------------------------

    private void ToggleFlyout(PixelPoint? anchor)
    {
        if (_flyout is null || _flyout.IsOpening)
        {
            return;
        }

        if (_flyout.IsVisible)
        {
            _flyout.HideFlyout();
        }
        else if (!_flyout.JustHidden)
        {
            ShowFlyout(anchor);
        }
    }

    private void ShowFlyout(PixelPoint? anchor)
    {
        if (_flyout is null || IsShuttingDown)
        {
            return;
        }

        try
        {
            _flyout.ShowAt(anchor);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Error("Showing the flyout failed", ex);
        }
    }

    private void OnHotkeyPressed(object? sender, HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.OpenFlyout:
                ToggleFlyout(null);
                break;
            case HotkeyAction.CycleOutput:
                if (_flyoutViewModel is { } vm && vm.CycleOutput() is null && vm.Notice is { } problem)
                {
                    ShowOsdError(problem); // the flyout with the message is usually closed
                }

                break;
            case HotkeyAction.MuteMicrophone:
                MuteMicrophone();
                break;
        }
    }

    private void MuteMicrophone()
    {
        if (_flyoutViewModel is not { } vm)
        {
            return;
        }

        if (vm.ToggleMicrophoneMute() is not { } name)
        {
            if (vm.Notice is { } problem)
            {
                ShowOsdError(problem, always: true); // the user must know the microphone did not change
            }
        }
        else if (_settings?.Current.ShowCycleNotification == true)
        {
            // Also over an open flyout: the recording section may be folded or out of sight.
            bool muted = vm.IsMicrophoneMuted;
            Osd.ShowMessage(muted ? DeviceGlyphs.MicOff : "\uE720", name, Strings.Get(muted ? "MiniBar_MicMuted" : "MiniBar_MicOn"), warn: muted);
        }
    }

    private OsdWindow Osd => _osd ??= new OsdWindow();

    private void OnOutputSwitched(object? sender, string name)
    {
        if (_settings?.Current.ShowCycleNotification == true && _flyout?.IsVisible != true)
        {
            Osd.ShowMessage("\uE767", Strings.Get("Osd_PlaybackDevice"), name);
        }
    }

    private void ShowOsdError(string text, bool always = false)
    {
        if ((always || _settings?.Current.ShowCycleNotification == true) && _flyout?.IsVisible != true)
        {
            Osd.ShowMessage("\uE783", string.Empty, text, error: true);
        }
    }

    // ---- Tray menu ----------------------------------------------------------------------------------------------

    private void ShowTrayMenu()
    {
        _flyout?.HideFlyout();

        // A context menu needs a foreground window of ours, otherwise it doesn't close when clicking elsewhere.
        _menuHost ??= CreateMenuHost();
        _menuHost.Show();
        NativeMethods.SetForegroundWindow(new WindowInteropHelper(_menuHost).Handle);

        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        menu.Items.Add(MenuItem(Strings.Get("Menu_Open"), () => ShowFlyout(null), bold: true));
        menu.Items.Add(MenuItem(Strings.Get("Menu_Settings"), ShowSettings));
        menu.Items.Add(new Separator());
        var startup = MenuItem(Strings.Get("Settings_StartWithWindows"), () =>
        {
            if (_settingsViewModel is not null)
            {
                _settingsViewModel.StartWithWindows = !_settingsViewModel.StartWithWindows;
            }
        });
        startup.IsChecked = _startup?.IsEnabled == true;
        menu.Items.Add(startup);
        var miniBar = MenuItem(Strings.Get("Menu_MiniBar"), () => _settings?.Update(s => s.ShowMiniBar = !s.ShowMiniBar));
        miniBar.IsChecked = _settings?.Current.ShowMiniBar == true;
        menu.Items.Add(miniBar);
        menu.Items.Add(MenuItem(Strings.Get("Menu_BluetoothSettings"), () => _flyout?.OpenUri("ms-settings:bluetooth")));
        menu.Items.Add(MenuItem(Strings.Get("Menu_SoundSettings"), () => _flyout?.OpenUri("ms-settings:sound")));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("♥ " + Strings.Get("About_SupportButton"), () => Shell.Open(DeviceTray.Core.AppLinks.Support)));
        menu.Items.Add(MenuItem(Strings.Get("Menu_About"), ShowAbout));
        menu.Items.Add(MenuItem(Strings.Get("Menu_Exit"), ExitApp));
        menu.Closed += (_, _) => _menuHost?.Hide();
        menu.IsOpen = true;
    }

    private static Window CreateMenuHost()
    {
        var host = new Window
        {
            Width = 0,
            Height = 0,
            Left = -32000,
            Top = -32000,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = true,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            Title = "Quick Pair menu",
        };
        host.SourceInitialized += (_, _) => NativeMethods.HideFromAltTab(new WindowInteropHelper(host).Handle);
        return host;
    }

    private static MenuItem MenuItem(string header, Action action, bool bold = false)
    {
        var item = new MenuItem { Header = header, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        item.Click += (_, _) => action();
        return item;
    }

    private void ExitApp()
    {
        IsShuttingDown = true;
        _aboutWindow?.Close();
        _settingsWindow?.Close();
        _flyout?.Close();
        _osd?.Close();
        _menuHost?.Close();
        _miniBar?.Close();
        Shutdown();
    }

    // ---- Settings -----------------------------------------------------------------------------------------------

    private void ShowSettings()
    {
        if (_settingsViewModel is null || _theme is null || _hotkeys is null)
        {
            return;
        }

        _settingsViewModel.RefreshUsbSleep();
        _settingsViewModel.RefreshDisplays();
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settingsViewModel, suspended =>
            {
                _hotkeys.Suspend(suspended);
            }, _theme.IsDark);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.AboutRequested += (_, _) => ShowAbout();
            _settingsWindow.Show();
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }

        _settingsWindow.Activate();
    }

    private void ShowAbout()
    {
        if (_theme is null)
        {
            return;
        }

        if (_aboutWindow is null)
        {
            _aboutViewModel = new AboutViewModel(AppVersion, Edition, _updates, _lastUpdate, PackageInfo.IsPackaged ? null : InstallUpdateAsync);
            _aboutWindow = new AboutWindow(_aboutViewModel, _theme.IsDark);
            _aboutWindow.Closed += (_, _) =>
            {
                _aboutWindow = null;
                _aboutViewModel = null;
            };
            _aboutWindow.Show();
        }

        if (_aboutWindow.WindowState == WindowState.Minimized)
        {
            _aboutWindow.WindowState = WindowState.Normal;
        }

        _aboutWindow.Activate();
    }

    // ---- Language -----------------------------------------------------------------------------------------------

    /// <summary>The user picked another language in Settings: open windows and the tray switch at once.</summary>
    private void ApplyLanguage()
    {
        if (_settings is null)
        {
            return;
        }

        Strings.Culture = Strings.Resolve(_settings.Current.Language, _systemUiCulture);
        Log.Info($"Language: {Strings.Language}");
        _flyoutViewModel?.RefreshTexts();
        _settingsViewModel?.RefreshTexts();
        _aboutViewModel?.RefreshTexts();
        _miniBar?.RefreshTexts();
        ScheduleTooltipUpdate();
    }

    /// <summary>Shows or closes the mini bar to match the setting.</summary>
    private void UpdateMiniBar()
    {
        if (_settings is null || _flyoutViewModel is null || IsShuttingDown)
        {
            return;
        }

        if (_settings.Current.ShowMiniBar && _miniBar is null)
        {
            _miniBar = new MiniBarWindow(_flyoutViewModel, _settings);
            _miniBar.OpenRequested += (_, _) => ShowFlyout(null);
            _miniBar.RefreshRequested += (_, reason) => ScheduleMiniBarRefresh(reason);
            _miniBar.Closed += (_, _) => _miniBar = null;
            _miniBar.Show();
        }
        else if (!_settings.Current.ShowMiniBar && _miniBar is not null)
        {
            _miniBar.Close();
        }
        else
        {
            _miniBar?.ApplySettings();
        }
    }

    /// <summary>
    /// Replaces the mini bar with a new window once the screen has settled (waking a monitor sends several changes in a row).
    /// Users saw the bar disappear until it was turned off and on in Settings; this does the same for them.
    /// </summary>
    private void ScheduleMiniBarRefresh(string reason)
    {
        if (_miniBarRefresh?.IsEnabled == true && reason == _miniBarRefreshReason)
        {
            return; // already waiting: a reason repeated every second must not push the timer back forever
        }

        _miniBarRefreshReason = reason;
        if (_miniBarRefresh is null)
        {
            _miniBarRefresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _miniBarRefresh.Tick += (_, _) =>
            {
                if (_miniBar?.IsMouseCaptureWithin == true)
                {
                    return; // being dragged or the knob is turned: try again on the next tick
                }

                _miniBarRefresh.Stop();
                if (_miniBar is null || IsShuttingDown)
                {
                    return;
                }

                Log.Info("Mini bar recreated: " + _miniBarRefreshReason);
                _miniBar.Close();
                UpdateMiniBar();
            };
        }

        _miniBarRefresh.Stop();
        _miniBarRefresh.Start();
    }

    private static bool NoRenderArgs(string[] args) =>
        !args.Any(a => a.StartsWith("--render-", StringComparison.OrdinalIgnoreCase));

    // ---- Updates (exe / portable build) -------------------------------------------------------------------------

    private void StartUpdateChecks()
    {
        if (_settings is null)
        {
            return;
        }

        var http = _http = UpdateChecker.CreateHttpClient("QuickPair", AppVersion);
        var source = ReleaseSource.GitHub(DeviceTray.Core.AppLinks.RepositoryName);
#if UPDATE_TEST
        // Local end-to-end tests of the self-update only (built with -p:UpdateTest=true, never released).
        if (Environment.GetEnvironmentVariable("KINDTOOLS_UPDATE_TEST_URL") is { Length: > 0 } testUrl)
        {
            source = ReleaseSource.LocalTest(DeviceTray.Core.AppLinks.RepositoryName, new Uri(testUrl));
        }
#endif
        _updates = new UpdateChecker(
            source,
            ct => UpdateChecker.FetchLatestAsync(http, source, ct),
            new SettingsUpdateState(_settings),
            AppVersion,
            ExeAssetName);

        // First look shortly after start (not during sign-in rush), then the hourly tick checks whether a day has passed.
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(1);
            await CheckForUpdatesInBackgroundAsync();
        };
        _updateTimer.Start();
    }

    private async Task CheckForUpdatesInBackgroundAsync()
    {
        if (_updates is null || !_updates.IsDue() || IsShuttingDown)
        {
            return;
        }

        var result = await _updates.CheckAsync();
        Log.Info($"Update check: {result.Status}{(result.Update is { } u ? " " + UpdateChecker.Format(u.Version) : string.Empty)}");
        if (result.Update is not { } update || IsShuttingDown)
        {
            return;
        }

        _lastUpdate = result;
        _tray?.ShowBalloon(
            Strings.Format("Balloon_UpdateTitle", UpdateChecker.Format(update.Version)),
            Strings.Get("Balloon_UpdateText"),
            ShowAbout);
    }

    /// <summary>"Install and restart" in the About window: download, verify, swap the exe, start it and exit.</summary>
    private async Task<UpdateInstallResult> InstallUpdateAsync(UpdateInfo update, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (_updates is null || Environment.ProcessPath is not { } exePath || IsShuttingDown)
        {
            return new UpdateInstallResult(UpdateInstallError.NotAvailable);
        }

        using var http = UpdateInstaller.CreateHttpClient("QuickPair", AppVersion);
        var installer = new UpdateInstaller(update, _updates.Source, exePath, AppVersion, PackageInfo.IsPackaged, http);
        Log.Info($"Downloading update {UpdateChecker.Format(update.Version)}");
        var result = await installer.DownloadAndVerifyAsync(progress, cancellationToken);
        Log.Info("Update download: " + result);
        if (!result.Succeeded || IsShuttingDown)
        {
            return result;
        }

        _settings?.Flush();
        var args = new List<string>();
        if (_background) args.Add(BackgroundArgument);
        if (_demo) args.Add("--demo");
        result = installer.ApplyAndRestart(args);
        Log.Info("Update install: " + result);
        if (result.Succeeded)
        {
            ExitApp(); // the new instance waits for this one to release the single-instance mutex
        }

        return result;
    }

    /// <summary>Removes what an earlier update left (the old exe, the download folder); retried while the old exe closes.</summary>
    private static async Task CleanUpAfterUpdateAsync(string exePath)
    {
        try
        {
            await UpdateInstaller.CleanUpAsync(exePath);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Log.Error("Cleaning up after an update failed", ex);
        }
    }

    private void ReportHotkeyProblems()
    {
        if (_settingsViewModel?.HotkeyProblems is not { Count: > 0 } problems)
        {
            return;
        }

        string text = string.Join(" ", problems) + " " + Strings.Get("Notice_ChangeInSettings");
        _flyoutViewModel?.ShowNotice(text, TimeSpan.FromSeconds(20));
        if (_settings?.Current.IsFirstRun != true) // the first start has its own notification and opens the flyout
        {
            _tray?.ShowBalloon(Strings.Get("Balloon_HotkeyTitle"), text, ShowSettings); // the flyout is usually closed
        }
    }

    private void TryRepairStartup()
    {
        try
        {
            (_startup as RunKeyStartupRegistration)?.Repair(); // the Store build's startup task needs no repair
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            Log.Error("Repairing the startup entry failed", ex);
        }
    }

    // ---- Theme / tooltip ----------------------------------------------------------------------------------------

    /// <summary>DPI or resolution changed: the tray icon bitmap must be re-rendered at the new size.</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        _tray?.Rerender();
        _settingsViewModel?.RefreshDisplays();
    });

    private void OnThemeChanged()
    {
        _settingsWindow?.ApplyTitleBar(_theme?.IsDark == true);
        _aboutWindow?.ApplyTitleBar(_theme?.IsDark == true);
        UpdateTrayIcon();
        _miniBar?.RefreshTexts();
    }

    private void ScheduleTooltipUpdate()
    {
        if (_tooltipTimer is null)
        {
            _tooltipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _tooltipTimer.Tick += (_, _) =>
            {
                _tooltipTimer.Stop();
                UpdateTrayIcon();
            };
        }

        _tooltipTimer.Stop();
        _tooltipTimer.Start();
    }

    private void UpdateTrayIcon()
    {
        if (_tray is null || _flyoutViewModel is null)
        {
            return;
        }

        _tray.SetTooltip(_flyoutViewModel.BuildTooltip());
        _tray.SetState(ThemeManager.IsTaskbarLight, _flyoutViewModel.AnyBluetoothConnected, _flyoutViewModel.IsMicrophoneMuted);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true; // a tray utility should survive a bad event rather than vanish
        _flyoutViewModel?.ShowNotice(Strings.Format("Notice_Error", e.Exception.Message));
    }
}
