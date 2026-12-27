using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.Core.Tests;

public sealed class PriceWindowLayoutTests
{
    [Theory]
    [InlineData(0, 0, 1920, 1080)]
    [InlineData(0, 0, 2560, 1440)]
    [InlineData(0, 0, 3440, 1440)]
    [InlineData(0, 0, 1707, 960)]
    [InlineData(1920, 40, 3840, 1120)]
    public void SitsBetweenPanelsCenteredAtEightyPercentHeight(double left, double top, double right, double bottom)
    {
        var layout = PriceWindowLayout.BesideInventory(left, top, right, bottom);
        var panel = (bottom - top) * 370 / 600;

        Assert.Equal((bottom - top) * 0.8, layout.Height, 3);
        Assert.Equal((top + bottom) / 2, layout.Top + (layout.Height / 2), 3);
        Assert.Equal(right - panel, layout.Left + layout.Width, 3);
        Assert.True(layout.Left >= left + panel);
        Assert.InRange(layout.Width, 420, 560);
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1024, 768)]
    [InlineData(800, 600)]
    public void KeepsReadableWidthAndStaysInsideNarrowScreens(double width, double height)
    {
        var layout = PriceWindowLayout.BesideInventory(0, 0, width, height);

        Assert.Equal(420, layout.Width);
        Assert.True(layout.Left >= 0);
        Assert.True(layout.Top >= 0);
    }
}
