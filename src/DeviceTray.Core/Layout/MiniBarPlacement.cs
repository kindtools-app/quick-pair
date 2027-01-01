namespace DeviceTray.Core.Layout;

/// <summary>Where the mini bar belongs (right or left edge of the work area), in physical pixels.</summary>
public static class MiniBarPlacement
{
    /// <summary>Rounding between DIPs and pixels; a difference up to this many pixels is not a misplaced bar.</summary>
    private const int Tolerance = 3;

    /// <param name="position">0 = top of the work area, 1 = bottom.</param>
    public static PixelPoint Compute(PixelRect workArea, int width, int height, double position, bool leftEdge = false) =>
        new(leftEdge ? workArea.Left : workArea.Right - width, workArea.Top + (int)Math.Round(Math.Max(0, workArea.Height - height) * position));

    /// <summary>True when the bar isn't where it belongs, e.g. outside the screen after a monitor was switched off or replaced.</summary>
    public static bool IsMisplaced(PixelRect bar, PixelRect workArea, double position, bool leftEdge = false)
    {
        var expected = Compute(workArea, bar.Width, bar.Height, position, leftEdge);
        return Math.Abs(bar.Left - expected.X) > Tolerance || Math.Abs(bar.Top - expected.Y) > Tolerance;
    }
}
