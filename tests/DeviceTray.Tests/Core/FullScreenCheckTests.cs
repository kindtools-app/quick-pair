using DeviceTray.Core.Layout;

namespace DeviceTray.Tests.Core;

public sealed class FullScreenCheckTests
{
    private static readonly PixelRect Monitor = new(0, 0, 1920, 1080);

    [Fact]
    public void Borderless_window_over_the_whole_monitor_is_full_screen()
    {
        Assert.True(FullScreenCheck.IsFullScreen(new PixelRect(0, 0, 1920, 1080), Monitor, maximized: false, "UnityWndClass"));
    }

    [Fact]
    public void Maximized_window_above_the_taskbar_is_not_full_screen()
    {
        // Claude desktop maximized: covers the work area, not the taskbar.
        Assert.False(FullScreenCheck.IsFullScreen(new PixelRect(0, 0, 1920, 1040), Monitor, maximized: true, "Chrome_WidgetWin_1"));
    }

    [Fact]
    public void Maximized_window_with_auto_hidden_taskbar_is_not_full_screen()
    {
        Assert.False(FullScreenCheck.IsFullScreen(new PixelRect(-8, -8, 1928, 1088), Monitor, maximized: true, "Chrome_WidgetWin_1"));
    }

    [Fact]
    public void Window_snapped_to_half_the_screen_is_not_full_screen()
    {
        Assert.False(FullScreenCheck.IsFullScreen(new PixelRect(954, 16, 1928, 1015), Monitor, maximized: false, "Chrome_WidgetWin_1"));
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    public void Desktop_is_not_full_screen(string className)
    {
        Assert.False(FullScreenCheck.IsFullScreen(Monitor, Monitor, maximized: false, className));
    }

    [Fact]
    public void Full_screen_on_another_monitor_does_not_count_here()
    {
        Assert.False(FullScreenCheck.IsFullScreen(new PixelRect(1920, 0, 3840, 1080), Monitor, maximized: false, "UnityWndClass"));
    }
}
