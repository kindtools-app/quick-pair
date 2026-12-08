using System.Drawing;
using System.Drawing.Drawing2D;

namespace DeviceTray.App.Services;

/// <summary>
/// The Quick Pair mark: an open ring with a tail ending in a dot (a "Q"). Drawn in a 0..1 box.
/// The same shape is drawn by tools\make-icon.ps1 (app icon) and packaging\build-msix.ps1 (Store logos).
/// </summary>
internal static class QuickPairGlyph
{
    private const float Stroke = 0.115f;

    /// <summary>
    /// Draws the mark at <paramref name="size"/> pixels. Small sizes are drawn large and scaled down, which keeps
    /// the ring round and the stroke even at 16 px.
    /// </summary>
    public static Bitmap Render(int size, Color color, Color? dot = null)
    {
        const int Large = 256;
        using var large = new Bitmap(Large, Large);
        using (var g = Graphics.FromImage(large))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Draw(g, Large, color, dot);
        }

        var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(large, 0, 0, size, size);
        }

        return bitmap;
    }

    private static void Draw(Graphics g, float u, Color color, Color? dot)
    {
        using var pen = new Pen(color, Stroke * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        g.DrawArc(pen, 0.13f * u, 0.13f * u, 0.66f * u, 0.66f * u, 60, 300);
        g.DrawLine(pen, 0.60f * u, 0.60f * u, 0.74f * u, 0.74f * u);
        g.FillEllipse(brush, 0.70f * u, 0.70f * u, 0.22f * u, 0.22f * u);
        if (dot is { } accent)
        {
            using var accentBrush = new SolidBrush(accent);
            g.FillEllipse(accentBrush, 0.68f * u, 0.68f * u, 0.32f * u, 0.32f * u);
        }
    }
}
