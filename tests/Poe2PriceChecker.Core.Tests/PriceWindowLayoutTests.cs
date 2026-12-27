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

    [Theory]
    [InlineData(1920, 1080, 570, 570)] // 두 패널 사이가 588이라 버튼 줄이 다 들어간다.
    [InlineData(1920, 1080, 700, 588)] // 버튼 줄이 더 길어도 창고를 가리지 않는다.
    [InlineData(2560, 1440, 400, 560)] // 원래 너비로 충분하면 그대로 둔다.
    [InlineData(1280, 720, 570, 420)] // 자리가 없으면 읽을 수 있는 너비만 쓰고 버튼은 두 줄로 접힌다.
    public void WidensForButtonsOnlyBetweenThePanels(double width, double height, double buttons, double expected)
    {
        Assert.Equal(expected, PriceWindowLayout.BesideInventory(0, 0, width, height, buttons).Width, 3);
    }
}
