using DeviceTray.Core.Layout;

namespace DeviceTray.Tests.Core;

public sealed class WindowFitTests
{
    [Theory]
    [InlineData(1392, 900)] // 2560x1440 at 100%
    [InlineData(693, 693)] // 1920x1080 at 150%
    [InlineData(728, 728)] // 1366x768
    public void Settings_are_never_higher_than_the_work_area(double work, double expected) =>
        Assert.Equal(expected, WindowFit.MaxHeight(work, 900));

    [Theory]
    [InlineData(100, 500, 100)] // fits: stays
    [InlineData(400, 500, 228)] // grew past the taskbar: moves up
    [InlineData(-20, 500, 0)] // title bar above the screen: comes down
    [InlineData(50, 900, 0)] // higher than the screen: the title bar wins
    public void The_window_stays_reachable(double top, double height, double expected) =>
        Assert.Equal(expected, WindowFit.KeepInside(0, 728, top, height));

    [Fact]
    public void The_mini_bar_list_ends_in_the_middle_of_a_device_and_fits()
    {
        double max = MiniBarList.MaxHeight(workHeight: 693, rest: 280, row: 44);

        Assert.True(max + 280 <= 693);
        Assert.Equal(0.6, (max / 44) % 1, 3);
        Assert.Equal(8.6, max / 44, 3);
    }

    [Fact]
    public void At_least_one_device_stays_visible() => Assert.Equal(1.6 * 44, MiniBarList.MaxHeight(300, 280, 44), 3);
}
