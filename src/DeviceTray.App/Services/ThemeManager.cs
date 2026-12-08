using System.Windows;
using System.Windows.Media;
using DeviceTray.Core.Settings;
using ThemeMode = DeviceTray.Core.Settings.ThemeMode;
using Microsoft.Win32;
using Windows.UI.ViewManagement;
using WinColor = Windows.UI.Color;

namespace DeviceTray.App.Services;

/// <summary>
/// Light/dark palette + Windows accent color as application resources (DynamicResource "Brush.*").
/// Follows the *system* theme (taskbar/flyouts) like the Windows quick flyouts do, unless the user forces one.
/// </summary>
internal sealed class ThemeManager : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private readonly UISettings _uiSettings = new();
    private readonly Application _app;
    private ThemeMode _mode;

    public ThemeManager(Application app)
    {
        _app = app;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _uiSettings.ColorValuesChanged += OnColorValuesChanged;
    }

    /// <summary>Raised on the UI thread after the palette changed.</summary>
    public event EventHandler? Changed;

    public bool IsDark { get; private set; }

    /// <summary>Taskbar theme, which decides the tray icon color (independent of the app theme).</summary>
    public static bool IsTaskbarLight => ReadDword("SystemUsesLightTheme") == 1;

    public void Apply(ThemeMode mode)
    {
        _mode = mode;
        IsDark = mode switch
        {
            ThemeMode.Light => false,
            ThemeMode.Dark => true,
            _ => ReadDword("SystemUsesLightTheme") != 1,
        };

        bool highContrast = SystemParameters.HighContrast;
        var r = _app.Resources;
        if (highContrast)
        {
            Set(r, "Brush.Background", SystemColors.WindowColor);
            Set(r, "Brush.Surface", SystemColors.WindowColor);
            Set(r, "Brush.Hover", SystemColors.HighlightColor);
            Set(r, "Brush.Pressed", SystemColors.HighlightColor);
            Set(r, "Brush.Border", SystemColors.WindowTextColor);
            Set(r, "Brush.Text", SystemColors.WindowTextColor);
            Set(r, "Brush.TextSecondary", SystemColors.GrayTextColor);
            Set(r, "Brush.Accent", SystemColors.HighlightColor);
            Set(r, "Brush.AccentText", SystemColors.HighlightTextColor);
            Set(r, "Brush.Separator", SystemColors.WindowTextColor);
            Set(r, "Brush.Track", SystemColors.GrayTextColor);
            Set(r, "Brush.Error", SystemColors.WindowTextColor);
            Set(r, "Brush.Muted", SystemColors.HighlightColor);
            Set(r, "Brush.Notice", SystemColors.InfoColor);
            Set(r, "Brush.NoticeText", SystemColors.InfoTextColor);
        }
        else if (IsDark)
        {
            Set(r, "Brush.Background", Color.FromRgb(0x24, 0x24, 0x24));
            Set(r, "Brush.Surface", Color.FromRgb(0x2E, 0x2E, 0x2E));
            Set(r, "Brush.Hover", Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
            Set(r, "Brush.Pressed", Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF));
            Set(r, "Brush.Border", Color.FromRgb(0x3C, 0x3C, 0x3C));
            Set(r, "Brush.Text", Colors.White);
            Set(r, "Brush.TextSecondary", Color.FromRgb(0xC5, 0xC5, 0xC5));
            Set(r, "Brush.Separator", Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            Set(r, "Brush.Track", Color.FromArgb(0x8B, 0xFF, 0xFF, 0xFF));
            Set(r, "Brush.Error", Color.FromRgb(0xFF, 0x99, 0xA4));
            Set(r, "Brush.Muted", Color.FromRgb(0xFF, 0x5F, 0x5F));
            Set(r, "Brush.Notice", Color.FromRgb(0x3A, 0x3A, 0x3A));
            Set(r, "Brush.NoticeText", Colors.White);
            Set(r, "Brush.Accent", Accent(UIColorType.AccentLight2, Color.FromRgb(0x60, 0xCD, 0xFF)));
            Set(r, "Brush.AccentText", Colors.Black);
        }
        else
        {
            Set(r, "Brush.Background", Color.FromRgb(0xF3, 0xF3, 0xF3));
            Set(r, "Brush.Surface", Colors.White);
            Set(r, "Brush.Hover", Color.FromArgb(0x0F, 0x00, 0x00, 0x00));
            Set(r, "Brush.Pressed", Color.FromArgb(0x08, 0x00, 0x00, 0x00));
            Set(r, "Brush.Border", Color.FromRgb(0xD5, 0xD5, 0xD5));
            Set(r, "Brush.Text", Color.FromRgb(0x1A, 0x1A, 0x1A));
            Set(r, "Brush.TextSecondary", Color.FromRgb(0x5C, 0x5C, 0x5C));
            Set(r, "Brush.Separator", Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            Set(r, "Brush.Track", Color.FromArgb(0x72, 0x00, 0x00, 0x00));
            Set(r, "Brush.Error", Color.FromRgb(0xC4, 0x2B, 0x1C));
            Set(r, "Brush.Muted", Color.FromRgb(0xD1, 0x34, 0x38));
            Set(r, "Brush.Notice", Color.FromRgb(0xE6, 0xE6, 0xE6));
            Set(r, "Brush.NoticeText", Color.FromRgb(0x1A, 0x1A, 0x1A));
            Set(r, "Brush.Accent", Accent(UIColorType.AccentDark1, Color.FromRgb(0x00, 0x5F, 0xB8)));
            Set(r, "Brush.AccentText", Colors.White);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _uiSettings.ColorValuesChanged -= OnColorValuesChanged;
    }

    private static void Set(ResourceDictionary resources, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }

    private Color Accent(UIColorType type, Color fallback)
    {
        try
        {
            WinColor c = _uiSettings.GetColorValue(type);
            return Color.FromArgb(c.A, c.R, c.G, c.B);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return fallback;
        }
    }

    private static int? ReadDword(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return key?.GetValue(name) is int value ? value : null;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            _app.Dispatcher.BeginInvoke(() => Apply(_mode));
        }
    }

    private void OnColorValuesChanged(UISettings sender, object args) => _app.Dispatcher.BeginInvoke(() => Apply(_mode));
}
