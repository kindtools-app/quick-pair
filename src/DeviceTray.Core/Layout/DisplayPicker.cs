namespace DeviceTray.Core.Layout;

/// <summary>A connected monitor.</summary>
/// <param name="Id">Windows' interface path of the monitor. Unlike \\.\DISPLAY1 it stays the same when cables are switched. Empty when unknown.</param>
/// <param name="Number">Number shown to the user (from \\.\DISPLAYn).</param>
public sealed record DisplayInfo(string Id, int Number, PixelRect Bounds, bool IsPrimary);

public static class DisplayPicker
{
    /// <summary>The chosen monitor; null (= use the main one) when none is chosen or it is disconnected.</summary>
    public static DisplayInfo? Find(IEnumerable<DisplayInfo> displays, string? id) =>
        string.IsNullOrEmpty(id) ? null : displays.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
}
