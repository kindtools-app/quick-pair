namespace DeviceTray.Core.Layout;

/// <summary>
/// Keeps one wheel movement doing one thing: scrolling a list that brings a volume slider under the pointer goes on
/// scrolling instead of changing the volume. A pause starts a new movement.
/// </summary>
public sealed class WheelGesture
{
    /// <summary>Longest pause between two wheel notches of one movement, in milliseconds.</summary>
    public const long Pause = 500;

    private long _last = long.MinValue / 2;
    private bool _onSlider;

    /// <param name="now">Time of the wheel event in milliseconds.</param>
    /// <returns>True when the list should scroll although the pointer is over a slider.</returns>
    public bool ScrollsOverSlider(long now, bool overSlider)
    {
        if (now - _last > Pause || !overSlider)
        {
            _onSlider = overSlider;
        }

        _last = now;
        return overSlider && !_onSlider;
    }
}
