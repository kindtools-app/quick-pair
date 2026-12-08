namespace DeviceTray.Core.Layout;

public enum TaskbarEdge
{
    Bottom,
    Top,
    Left,
    Right,
}

/// <summary>A rectangle in physical (device) pixels. Right/Bottom are exclusive, like Win32 RECT.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public bool Contains(PixelPoint p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
}

public readonly record struct PixelPoint(int X, int Y);

/// <summary>Where to put the flyout, in physical pixels, and the largest height it may use.</summary>
public readonly record struct FlyoutPosition(int X, int Y, int MaxHeight, TaskbarEdge Edge);

/// <summary>
/// Pure placement math for the tray flyout. Everything is in physical pixels of one monitor, so it works for any
/// taskbar edge, any DPI and any monitor layout (including monitors at negative coordinates).
/// </summary>
public static class FlyoutPlacement
{
    /// <summary>
    /// Finds the taskbar edge on a monitor by comparing its bounds with its work area. When the taskbar does not
    /// reserve space (auto-hide, or it lives on another monitor) <paramref name="fallback"/> is returned.
    /// </summary>
    public static TaskbarEdge DetectEdge(PixelRect monitor, PixelRect workArea, TaskbarEdge fallback = TaskbarEdge.Bottom)
    {
        int bottom = monitor.Bottom - workArea.Bottom;
        int top = workArea.Top - monitor.Top;
        int left = workArea.Left - monitor.Left;
        int right = monitor.Right - workArea.Right;
        int max = Math.Max(Math.Max(bottom, top), Math.Max(left, right));
        if (max <= 0)
        {
            return fallback;
        }

        // Prefer the fallback (the real taskbar edge from SHAppBarMessage) when it is among the reserved edges,
        // because docked toolbars can also shrink the work area.
        int fallbackSize = fallback switch
        {
            TaskbarEdge.Bottom => bottom,
            TaskbarEdge.Top => top,
            TaskbarEdge.Left => left,
            _ => right,
        };
        if (fallbackSize > 0)
        {
            return fallback;
        }

        if (max == bottom)
        {
            return TaskbarEdge.Bottom;
        }

        if (max == top)
        {
            return TaskbarEdge.Top;
        }

        return max == left ? TaskbarEdge.Left : TaskbarEdge.Right;
    }

    /// <summary>
    /// Computes the flyout's top-left corner.
    /// </summary>
    /// <param name="workArea">Work area of the monitor that should show the flyout.</param>
    /// <param name="edge">Taskbar edge on that monitor.</param>
    /// <param name="anchor">Where the user clicked (tray icon), or null to use the tray corner (hotkey).</param>
    /// <param name="width">Flyout width in pixels.</param>
    /// <param name="height">Flyout height in pixels (it is clamped to the work area).</param>
    /// <param name="margin">Gap between flyout and taskbar / screen edges, in pixels.</param>
    public static FlyoutPosition Compute(PixelRect workArea, TaskbarEdge edge, PixelPoint? anchor, int width, int height, int margin)
    {
        margin = Math.Max(0, margin);
        int maxHeight = Math.Max(1, workArea.Height - (2 * margin));
        int h = Math.Min(height, maxHeight);
        int w = Math.Min(width, Math.Max(1, workArea.Width - (2 * margin)));

        int minX = workArea.Left + margin;
        int maxX = workArea.Right - margin - w;
        int minY = workArea.Top + margin;
        int maxY = workArea.Bottom - margin - h;

        int x;
        int y;
        switch (edge)
        {
            case TaskbarEdge.Top:
                y = minY;
                x = anchor is { } at ? at.X - (w / 2) : maxX;
                break;
            case TaskbarEdge.Left:
                x = minX;
                y = anchor is { } al ? al.Y - (h / 2) : maxY;
                break;
            case TaskbarEdge.Right:
                x = maxX;
                y = anchor is { } ar ? ar.Y - (h / 2) : maxY;
                break;
            default:
                y = maxY;
                x = anchor is { } ab ? ab.X - (w / 2) : maxX;
                break;
        }

        x = Clamp(x, minX, maxX);
        y = Clamp(y, minY, maxY);
        return new FlyoutPosition(x, y, maxHeight, edge);
    }

    /// <summary>Converts a size in device-independent units (1/96 inch) to pixels for a given DPI.</summary>
    public static int ToPixels(double dips, double dpi) => (int)Math.Round(dips * dpi / 96.0, MidpointRounding.AwayFromZero);

    public static double ToDips(int pixels, double dpi) => dpi <= 0 ? pixels : pixels * 96.0 / dpi;

    private static int Clamp(int value, int min, int max) => max < min ? min : Math.Clamp(value, min, max);
}
