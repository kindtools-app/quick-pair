namespace DeviceTray.Core.Layout;

/// <summary>Decides whether the active window is a full-screen one (a game, a video), over which the mini bar hides.</summary>
public static class FullScreenCheck
{
    /// <summary>Window classes of the desktop itself, which covers the whole screen but isn't a full-screen app.</summary>
    private static readonly HashSet<string> DesktopClasses = new(StringComparer.Ordinal) { "Progman", "WorkerW" };

    /// <param name="window">The active window's rectangle, in pixels.</param>
    /// <param name="monitor">The whole monitor (taskbar included), in pixels.</param>
    /// <param name="maximized">A maximized window (Claude, a browser) is a normal window even when an auto-hidden taskbar lets it cover the whole monitor.</param>
    /// <param name="className">The window class, to leave out the desktop.</param>
    public static bool IsFullScreen(PixelRect window, PixelRect monitor, bool maximized, string className)
    {
        if (maximized || DesktopClasses.Contains(className))
        {
            return false;
        }

        return window.Left <= monitor.Left && window.Top <= monitor.Top
            && window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;
    }
}
