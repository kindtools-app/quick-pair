using DeviceTray.Core.Layout;
using DeviceTray.Core.Models;
using DeviceTray.Core.ViewModels;

namespace DeviceTray.Tests.Core;

public sealed class FlyoutPlacementTests
{
    private static readonly PixelRect Monitor = new(0, 0, 1920, 1080);

    [Theory]
    [InlineData(0, 0, 1920, 1040, TaskbarEdge.Bottom)]
    [InlineData(0, 40, 1920, 1080, TaskbarEdge.Top)]
    [InlineData(62, 0, 1920, 1080, TaskbarEdge.Left)]
    [InlineData(0, 0, 1858, 1080, TaskbarEdge.Right)]
    public void Detects_taskbar_edge_from_work_area(int l, int t, int r, int b, TaskbarEdge expected)
    {
        Assert.Equal(expected, FlyoutPlacement.DetectEdge(Monitor, new PixelRect(l, t, r, b), TaskbarEdge.Bottom));
    }

    [Fact]
    public void Auto_hide_taskbar_uses_fallback_edge()
    {
        Assert.Equal(TaskbarEdge.Left, FlyoutPlacement.DetectEdge(Monitor, Monitor, TaskbarEdge.Left));
    }

    [Fact]
    public void Fallback_wins_when_it_also_reserves_space()
    {
        // Taskbar at top (40px) plus a docked toolbar at the bottom (80px).
        var work = new PixelRect(0, 40, 1920, 1000);
        Assert.Equal(TaskbarEdge.Top, FlyoutPlacement.DetectEdge(Monitor, work, TaskbarEdge.Top));
        Assert.Equal(TaskbarEdge.Bottom, FlyoutPlacement.DetectEdge(Monitor, work, TaskbarEdge.Right));
    }

    [Fact]
    public void Bottom_taskbar_hotkey_opens_in_the_bottom_right_corner()
    {
        var work = new PixelRect(0, 0, 1920, 1040);
        var p = FlyoutPlacement.Compute(work, TaskbarEdge.Bottom, null, 400, 600, 12);

        Assert.Equal(1920 - 12 - 400, p.X);
        Assert.Equal(1040 - 12 - 600, p.Y);
    }

    [Fact]
    public void Bottom_taskbar_click_centers_on_the_icon_and_clamps_to_the_screen()
    {
        var work = new PixelRect(0, 0, 1920, 1040);

        Assert.Equal(1000 - 200, FlyoutPlacement.Compute(work, TaskbarEdge.Bottom, new PixelPoint(1000, 1060), 400, 600, 12).X);
        Assert.Equal(1920 - 12 - 400, FlyoutPlacement.Compute(work, TaskbarEdge.Bottom, new PixelPoint(1900, 1060), 400, 600, 12).X);
        Assert.Equal(12, FlyoutPlacement.Compute(work, TaskbarEdge.Bottom, new PixelPoint(5, 1060), 400, 600, 12).X);
    }

    [Fact]
    public void Top_taskbar_opens_below_it()
    {
        var work = new PixelRect(0, 40, 1920, 1080);
        var p = FlyoutPlacement.Compute(work, TaskbarEdge.Top, new PixelPoint(1800, 20), 400, 600, 12);

        Assert.Equal(52, p.Y);
        Assert.Equal(1920 - 12 - 400, p.X);
    }

    [Fact]
    public void Left_taskbar_opens_to_its_right_centered_on_the_icon()
    {
        var work = new PixelRect(62, 0, 1920, 1080);
        var p = FlyoutPlacement.Compute(work, TaskbarEdge.Left, new PixelPoint(30, 900), 400, 300, 12);

        Assert.Equal(74, p.X);
        Assert.Equal(750, p.Y);
    }

    [Fact]
    public void Right_taskbar_hotkey_opens_bottom_right_next_to_it()
    {
        var work = new PixelRect(0, 0, 1858, 1080);
        var p = FlyoutPlacement.Compute(work, TaskbarEdge.Right, null, 400, 300, 12);

        Assert.Equal(1858 - 12 - 400, p.X);
        Assert.Equal(1080 - 12 - 300, p.Y);
    }

    [Fact]
    public void Works_on_a_secondary_monitor_at_negative_coordinates()
    {
        // 4K monitor at 150% to the left of the primary.
        var work = new PixelRect(-3840, -200, 0, 1880);
        var p = FlyoutPlacement.Compute(work, TaskbarEdge.Bottom, new PixelPoint(-100, 1900), 600, 900, 18);

        Assert.Equal(-18 - 600, p.X);
        Assert.Equal(1880 - 18 - 900, p.Y);
    }

    [Fact]
    public void Too_tall_flyout_is_limited_to_the_work_area()
    {
        var work = new PixelRect(0, 0, 1280, 680);
        var p = FlyoutPlacement.Compute(work, TaskbarEdge.Bottom, null, 400, 5000, 10);

        Assert.Equal(660, p.MaxHeight);
        Assert.Equal(10, p.Y);
    }

    [Fact]
    public void Tiny_work_area_never_produces_positions_outside_it()
    {
        var work = new PixelRect(100, 100, 300, 200);
        var p = FlyoutPlacement.Compute(work, TaskbarEdge.Right, new PixelPoint(0, 0), 400, 400, 12);

        Assert.InRange(p.X, work.Left, work.Right);
        Assert.InRange(p.Y, work.Top, work.Bottom);
    }

    [Theory]
    [InlineData(380, 96, 380)]
    [InlineData(380, 120, 475)]
    [InlineData(380, 144, 570)]
    [InlineData(380, 192, 760)]
    [InlineData(1, 168, 2)] // 175% rounds half away from zero
    public void Converts_dips_to_pixels(double dips, double dpi, int expected)
    {
        Assert.Equal(expected, FlyoutPlacement.ToPixels(dips, dpi));
    }

    [Fact]
    public void Converts_pixels_to_dips()
    {
        Assert.Equal(400, FlyoutPlacement.ToDips(600, 144));
        Assert.Equal(600, FlyoutPlacement.ToDips(600, 0)); // guard against a bogus DPI
    }
}

public sealed class DeviceClassifierTests
{
    [Theory]
    [InlineData(4, 1, DeviceKind.Headset)] // EDIFIER W820NB reports this
    [InlineData(4, 2, DeviceKind.Headset)]
    [InlineData(4, 6, DeviceKind.Headphones)]
    [InlineData(4, 5, DeviceKind.Speaker)]
    [InlineData(4, 7, DeviceKind.Speaker)]
    [InlineData(4, 8, DeviceKind.Car)]
    [InlineData(4, 4, DeviceKind.Microphone)]
    [InlineData(4, 12, DeviceKind.Display)]
    [InlineData(5, 0x10, DeviceKind.Keyboard)]
    [InlineData(5, 0x20, DeviceKind.Mouse)]
    [InlineData(5, 0x30, DeviceKind.Keyboard)]
    [InlineData(5, 0x02, DeviceKind.Gamepad)]
    [InlineData(5, 0x05, DeviceKind.Pen)]
    [InlineData(2, 3, DeviceKind.Phone)]
    [InlineData(1, 3, DeviceKind.Computer)]
    [InlineData(7, 1, DeviceKind.Watch)]
    [InlineData(9, 1, DeviceKind.Unknown)]
    public void Classifies_class_of_device(int major, int minor, DeviceKind expected)
    {
        Assert.Equal(expected, DeviceClassifier.FromClassOfDevice(major, minor));
    }

    [Fact]
    public void Missing_class_of_device_is_unknown() => Assert.Equal(DeviceKind.Unknown, DeviceClassifier.FromClassOfDevice(null, 3));

    [Theory]
    [InlineData(15, 2, DeviceKind.Mouse)] // Logitech LIFT reports this
    [InlineData(15, 1, DeviceKind.Keyboard)]
    [InlineData(15, 4, DeviceKind.Gamepad)]
    [InlineData(1, 0, DeviceKind.Phone)]
    [InlineData(3, 1, DeviceKind.Watch)]
    [InlineData(37, 1, DeviceKind.Headphones)]
    [InlineData(37, 2, DeviceKind.Headset)]
    [InlineData(33, 0, DeviceKind.Speaker)]
    [InlineData(99, 0, DeviceKind.Unknown)]
    public void Classifies_le_appearance(int category, int sub, DeviceKind expected)
    {
        Assert.Equal(expected, DeviceClassifier.FromLeAppearance(category, sub));
    }

    [Theory]
    [InlineData(1, AudioFlow.Render, DeviceKind.Speaker)]
    [InlineData(3, AudioFlow.Render, DeviceKind.Headphones)]
    [InlineData(5, AudioFlow.Capture, DeviceKind.Headset)]
    [InlineData(9, AudioFlow.Render, DeviceKind.Display)]
    [InlineData(null, AudioFlow.Capture, DeviceKind.Microphone)]
    [InlineData(7, AudioFlow.Render, DeviceKind.Speaker)]
    public void Classifies_audio_form_factor(int? formFactor, AudioFlow flow, DeviceKind expected)
    {
        Assert.Equal(expected, DeviceClassifier.FromAudioFormFactor(formFactor, flow));
    }

    [Fact]
    public void Every_kind_has_a_glyph_in_the_private_use_area()
    {
        foreach (var kind in Enum.GetValues<DeviceKind>())
        {
            var glyph = DeviceGlyphs.For(kind);
            Assert.Single(glyph);
            Assert.InRange(glyph[0], '', '');
        }
    }

    [Theory]
    [InlineData(0, '')]
    [InlineData(4, '')]
    [InlineData(50, '')]
    [InlineData(94, '')]
    [InlineData(95, '')]
    [InlineData(100, '')]
    [InlineData(150, '')]
    [InlineData(-5, '')]
    public void Battery_glyph_tracks_level(int percent, char expected)
    {
        Assert.Equal(expected, DeviceGlyphs.Battery(percent)[0]);
    }
}
