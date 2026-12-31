using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 매물 하나를 그린 칸. 거래소 검색 창의 결과 목록과 시세 창의 매물 정보가 같이 쓴다. DataContext는 SearchWindow.ListingRow다.
/// </summary>
public partial class ListingCard : UserControl
{
    /// <summary>이보다 좁으면 가격과 사기 버튼을 옵션 아래로 내린다. 옆에 두면 옵션이 한두 글자마다 줄이 바뀐다.</summary>
    private const double NarrowWidth = 440;

    public ListingCard()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < NarrowWidth;
            Grid.SetRow(PricePanel, narrow ? 1 : 0);
            Grid.SetColumn(PricePanel, narrow ? 1 : 2);
            PricePanel.HorizontalAlignment = narrow ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        };
    }

    /// <summary>옵션을 눌렀을 때. sender는 누른 줄이고, 그 DataContext가 ModRow다.</summary>
    public event RoutedEventHandler? ModClick;

    /// <summary>"웹 거래소에서 사기"를 눌렀을 때. sender는 이 칸이다.</summary>
    public event RoutedEventHandler? BuyOnWebClick;

    /// <summary>"즐겨찾기"를 눌렀을 때. sender는 이 칸이다.</summary>
    public event RoutedEventHandler? FavoriteClick;

    private void OnModClick(object sender, RoutedEventArgs e) => ModClick?.Invoke(sender, e);

    private void OnBuyOnWebClick(object sender, RoutedEventArgs e) => BuyOnWebClick?.Invoke(this, e);

    private void OnFavoriteClick(object sender, RoutedEventArgs e) => FavoriteClick?.Invoke(this, e);

    private void OnSkillDetailClick(object sender, RoutedEventArgs e) => ((sender as FrameworkElement)?.DataContext as SearchWindow.SkillRow)?.Toggle();

    private void OnWhisperClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SearchWindow.ListingRow { Whisper: { } whisper } row)
        {
            return;
        }

        try
        {
            Clipboard.SetText(whisper);
            row.WhisperLabel = "복사했어요";
        }
        catch (ExternalException ex)
        {
            // 다른 프로그램이 클립보드를 잡고 있을 때가 있다.
            Log.Write($"[매물] 귓속말 복사 실패: {ex.Message}");
            row.WhisperLabel = "복사 실패, 다시 누르기";
        }
    }
}
