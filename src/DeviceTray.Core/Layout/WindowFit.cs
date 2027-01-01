namespace DeviceTray.Core.Layout;

/// <summary>Keeps an ordinary window (Settings) inside the work area, so its title bar and lower edge can always be reached.</summary>
public static class WindowFit
{
    /// <summary>The preferred height, or the whole work area when that is lower (small or strongly scaled screens).</summary>
    public static double MaxHeight(double workHeight, double preferred) => Math.Max(1, Math.Min(workHeight, preferred));

    /// <summary>Moves the window up when its lower edge is below the work area, but never above the top edge.</summary>
    public static double KeepInside(double workTop, double workBottom, double top, double height) =>
        Math.Max(workTop, Math.Min(top, workBottom - height));
}

/// <summary>The mini bar's device list on a screen too low for all devices: it scrolls instead of leaving the screen.</summary>
public static class MiniBarList
{
    /// <param name="workHeight">Height of the work area.</param>
    /// <param name="rest">Everything in the bar except the device list.</param>
    /// <param name="row">Height of one device.</param>
    /// <returns>The height limit; it ends in the middle of a device, so one can see that the list goes on.</returns>
    public static double MaxHeight(double workHeight, double rest, double row)
    {
        double free = workHeight - rest;
        double rows = Math.Floor((free - (row * 0.6)) / row);
        return (Math.Max(1, rows) + 0.6) * row;
    }
}
