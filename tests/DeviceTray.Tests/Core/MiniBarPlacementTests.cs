using DeviceTray.Core.Layout;

namespace DeviceTray.Tests.Core;

public sealed class MiniBarPlacementTests
{
    private static readonly PixelRect WorkArea = new(0, 0, 1920, 1040);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.5, 306)]
    [InlineData(1, 612)]
    public void Bar_sits_at_the_right_edge(double position, int top) =>
        Assert.Equal(new PixelPoint(1845, top), MiniBarPlacement.Compute(WorkArea, 75, 428, position));

    [Fact]
    public void Work_area_away_from_the_origin_is_respected() =>
        Assert.Equal(new PixelPoint(1845, 40), MiniBarPlacement.Compute(new PixelRect(60, 40, 1920, 1080), 75, 428, 0));

    [Fact]
    public void Bar_higher_than_the_work_area_starts_at_its_top() =>
        Assert.Equal(0, MiniBarPlacement.Compute(new PixelRect(0, 0, 800, 300), 75, 428, 1).Y);

    [Fact]
    public void Bar_in_its_place_is_left_alone_despite_rounding()
    {
        Assert.False(MiniBarPlacement.IsMisplaced(new PixelRect(1845, 306, 1920, 734), WorkArea, 0.5));
        Assert.False(MiniBarPlacement.IsMisplaced(new PixelRect(1844, 308, 1919, 736), WorkArea, 0.5));
    }

    [Theory]
    [InlineData(2485, 306)] // placed for a wider screen: outside this one
    [InlineData(949, 306)] // placed for a narrower screen
    [InlineData(1845, 1200)] // below the screen
    public void Bar_left_behind_by_a_display_change_is_misplaced(int left, int top) =>
        Assert.True(MiniBarPlacement.IsMisplaced(new PixelRect(left, top, left + 75, top + 428), WorkArea, 0.5));
}
