using DeviceTray.Core.Layout;

namespace DeviceTray.Tests.Core;

public sealed class WheelStepsTests
{
    [Theory]
    [InlineData(120, 2)]
    [InlineData(-120, -2)]
    [InlineData(360, 6)]
    public void A_notched_wheel_moves_two_points_per_notch(int delta, int expected) =>
        Assert.Equal(expected, new WheelSteps().Add(delta, 2));

    [Theory]
    [InlineData(1, 120)]
    [InlineData(12, 10)]
    [InlineData(-30, 4)]
    public void Small_touchpad_movements_add_up_to_the_same(int delta, int count)
    {
        var steps = new WheelSteps();

        int total = Enumerable.Range(0, count).Sum(_ => steps.Add(delta, 2));

        Assert.Equal(Math.Sign(delta) * 2, total);
    }

    [Fact]
    public void Turning_back_reacts_at_once()
    {
        var steps = new WheelSteps();
        steps.Add(59, 2);

        Assert.Equal(-1, steps.Add(-60, 2));
    }
}
