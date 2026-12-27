namespace Poe2PriceChecker.Core.Pricing;

/// <summary>
/// 게임 화면에서 시세 창을 놓을 자리. 인벤토리(오른쪽 패널) 왼쪽에 붙이고, 높이는 인벤토리의 80%, 세로로는 가운데다.
/// 마우스 위치와 상관없이 늘 같은 자리여서, 여러 아이템을 잇달아 볼 때 창이 움직이지 않는다.
/// </summary>
public sealed record PriceWindowLayout(double Left, double Top, double Width, double Height)
{
    /// <summary>
    /// 게임의 옆 패널(인벤토리, 창고)은 화면 높이를 꽉 채우고, 너비는 높이에 비례한다
    /// (800x600에서 370px, Exiled Exchange 2와 같은 계산).
    /// </summary>
    private const double PanelWidthPerHeight = 370.0 / 600.0;

    private const double HeightShare = 0.8;

    /// <summary>1920x1080에서 약 500. 매물 목록과 옵션 한 줄이 접히지 않고 들어가는 너비다. 버튼 줄에 더 필요하면 더 넓게 쓴다.</summary>
    private const double WidthPerHeight = 0.46;

    private const double MinWidth = 420;
    private const double MaxWidth = 560;

    /// <summary>게임 화면 안쪽 영역으로 자리를 정한다. 들어온 값과 같은 단위(DIP)로 돌려준다.</summary>
    /// <param name="buttons">버튼 줄이 접히지 않는 창 너비. 두 패널 사이에 자리가 있으면 이만큼은 쓴다.</param>
    public static PriceWindowLayout BesideInventory(double left, double top, double right, double bottom, double buttons = 0)
    {
        var screenHeight = bottom - top;
        var panel = screenHeight * PanelWidthPerHeight;

        // 창고를 함께 열어도 가리지 않게 두 패널 사이에 맞춘다. 화면이 좁으면 읽을 수 있는 너비가 먼저다.
        var between = right - left - (2 * panel);
        var width = Math.Max(MinWidth, Math.Min(between, Math.Max(buttons, Math.Min(MaxWidth, screenHeight * WidthPerHeight))));
        var height = screenHeight * HeightShare;
        return new PriceWindowLayout(
            Math.Max(left, right - panel - width),
            top + ((screenHeight - height) / 2),
            width,
            height);
    }
}
