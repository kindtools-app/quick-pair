namespace DeviceTray.Core.Layout;

/// <summary>
/// Turns mouse wheel movement into whole volume points. Touchpads and smooth wheels send many small movements, each
/// worth less than one point; they are added up instead of being rounded away.
/// </summary>
public sealed class WheelSteps
{
    private const double Notch = 120; // WHEEL_DELTA
    private double _rest;

    /// <param name="delta">The wheel movement (120 = one notch).</param>
    /// <param name="pointsPerNotch">Volume points for one notch.</param>
    /// <returns>Whole points to change the volume by now; often 0.</returns>
    public int Add(int delta, double pointsPerNotch)
    {
        double points = delta / Notch * pointsPerNotch;
        if (points * _rest < 0)
        {
            _rest = 0; // the other direction starts afresh
        }

        _rest += points;
        int whole = (int)Math.Truncate(_rest + (Math.Sign(_rest) * 1e-9));
        _rest -= whole;
        return whole;
    }
}
