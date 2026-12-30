using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.App.Views;

/// <summary>거래소 검색 결과에서 살 만한 매물 1~3위를 결과 위에 겹쳐 보여 준다.</summary>
public partial class BuyPickPanel : UserControl
{
    /// <summary>이보다 적은 매물끼리 견줬으면 참고만 하라고 알린다.</summary>
    private const int FewListings = 5;

    public BuyPickPanel() => InitializeComponent();

    /// <summary>"목록에서 보기"를 눌렀다.</summary>
    public event Action<MarketListing>? ShowInList;

    /// <summary>"웹 거래소에서 사기"를 눌렀다.</summary>
    public event Action<MarketListing>? BuyOnWeb;
    public event Action? CloseRequested;

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>추천 대신 안내만 보여 준다. 매물을 더 받는 동안이나 고를 매물이 없을 때 쓴다.</summary>
    public void ShowMessage(string message)
    {
        SummaryText.Visibility = WarningText.Visibility = PickScroll.Visibility = Footer.Visibility = Visibility.Collapsed;
        MessageText.Text = message;
        MessageText.Visibility = Visibility.Visible;
        Visibility = Visibility.Visible;
    }

    /// <param name="problem">매물을 다 받지 못했을 때의 안내. 다 받았으면 null.</param>
    /// <param name="gone">그 사이 팔렸거나 내려가서 뺀 매물 수.</param>
    public void ShowPicks(BuyPicks found, string? problem, int gone = 0)
    {
        if (found.Picks.Count == 0)
        {
            ShowMessage(found.Seen == 0 && gone > 0 ? "받아 둔 매물이 모두 팔렸거나 내려갔습니다.\n'새로 찾기'를 눌러 주세요." : EmptyText(found) + (problem is null ? string.Empty : $"\n\n{problem}"));
            return;
        }

        SummaryText.Text = Summary(found);
        var warnings = new List<string>();
        if (problem is not null)
        {
            warnings.Add($"매물을 다 받지 못해 받은 것만 비교했습니다. {problem}");
        }

        if (gone > 0)
        {
            warnings.Add($"그 사이 팔렸거나 내려간 매물 {gone}개는 뺐습니다.");
        }

        if (found.Compared < FewListings)
        {
            warnings.Add($"비교한 매물이 {found.Compared}개뿐이라 참고만 하세요.");
        }

        if (found.NotInstant > found.Compared)
        {
            warnings.Add("'사는 방법'을 '즉시 구입만'으로 바꿔 찾으면 더 많은 매물을 비교할 수 있습니다.");
        }

        WarningText.Text = string.Join("\n", warnings);
        WarningText.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PickList.ItemsSource = found.Picks.Select((pick, index) => new PickRow(pick, index + 1)).ToList();
        PickScroll.ScrollToTop();
        MessageText.Visibility = Visibility.Collapsed;
        SummaryText.Visibility = PickScroll.Visibility = Footer.Visibility = Visibility.Visible;
        Visibility = Visibility.Visible;
    }

    private static string Summary(BuyPicks found)
    {
        var left = new[]
        {
            found.NotInstant > 0 ? $"직접 거래 {found.NotInstant}개" : null,
            found.Unclear > 0 ? $"미확인이거나 가격을 비교할 수 없는 매물 {found.Unclear}개" : null,
        }.Where(part => part is not null).ToList();
        return $"앞쪽 매물 {found.Seen}개 가운데 즉시 구입 {found.Compared}개를 가격과 옵션으로 비교했습니다."
            + (left.Count > 0 ? $" {string.Join(", ", left)}는 뺐습니다." : string.Empty);
    }

    private static string EmptyText(BuyPicks found) =>
        found.Seen > found.NotInstant
            ? "즉시 구입 매물이 모두 미확인이거나 가격을 비교할 수 없어 추천할 수 없습니다."
            : $"받은 매물 {found.Seen}개 가운데 즉시 구입 매물이 없습니다.\n'사는 방법'을 '즉시 구입만'으로 바꿔 찾은 뒤 다시 눌러 주세요.";

    private void OnShowClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is PickRow row)
        {
            ShowInList?.Invoke(row.Row.Listing);
        }
    }

    private void OnWebClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is PickRow row)
        {
            BuyOnWeb?.Invoke(row.Row.Listing);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e) => CloseRequested?.Invoke();

    /// <summary>옵션 한 줄. 추천에 보탬이 된 옵션은 밝게 보인다.</summary>
    public sealed record ModRow(string Text, string Tier, Brush Brush);

    /// <summary>추천 한 자리.</summary>
    public sealed class PickRow
    {
        private static readonly Brush GoldBrush = Resource("Gold");
        private static readonly Brush TextBrush = Resource("Text");
        private static readonly Brush MutedBrush = Resource("Muted");
        private static readonly Brush LineBrush = Resource("Line");

        public PickRow(BuyPick pick, int rank)
        {
            var listing = pick.Listing;
            Row = new SearchWindow.ListingRow(listing);
            Rank = $"{rank}위";
            RankBrush = rank == 1 ? GoldBrush : TextBrush;
            Edge = rank == 1 ? GoldBrush : LineBrush;
            Reason = ReasonOf(pick);
            Converted = listing.CurrencyId != "exalted" && listing.ExaltedValue is { } exalted ? $"약 {PriceWindow.FormatNumber(exalted)} 엑잘티드" : string.Empty;
            Caution = listing.Corrupted ? "타락한 아이템이라 더 고칠 수 없습니다."
                : listing.Mirrored ? "복제된 아이템이라 더 고칠 수 없습니다."
                : listing.Sanctified ? "축성된 아이템이라 거의 고칠 수 없습니다."
                : string.Empty;
            Where = $"목록 위에서 {pick.Position}번째" + (listing.Seller is { } seller ? $" · 판매자 {seller}" : string.Empty)
                + (listing.Indexed is { } at ? $" · {PriceWindow.FormatAgo(at)} 올림" : string.Empty);

            // 옵션으로 고르지 않았으면 모두 똑같이 보여 준다.
            var graded = pick.GoodMods.Count > 0;
            Mods = [.. listing.Mods.Select(mod => new ModRow(
                SearchWindow.ModRow.LabelOf(mod),
                SearchWindow.ModRow.RangeOf(mod),
                !graded || pick.GoodMods.Contains(mod) ? TextBrush : MutedBrush))];
        }

        public SearchWindow.ListingRow Row { get; }
        public string Rank { get; }
        public Brush RankBrush { get; }
        public Brush Edge { get; }
        public string Reason { get; }
        public string Converted { get; }
        public bool HasConverted => Converted.Length > 0;
        public string Caution { get; }
        public bool HasCaution => Caution.Length > 0;
        public string Where { get; }
        public IReadOnlyList<ModRow> Mods { get; }

        private static string ReasonOf(BuyPick pick)
        {
            var result = pick switch
            {
                { Compared: 0 } => "같은 종류의 매물이 이것뿐입니다.",
                { Losses: 0 } => $"같은 종류의 다른 매물 {pick.Compared}개 중 {pick.Wins}개보다 낫고, 더 나은 매물은 없습니다.",
                _ => $"같은 종류의 다른 매물 {pick.Compared}개 중 {pick.Wins}개보다 낫고, 더 나은 매물은 {pick.Losses}개입니다.",
            };
            var basis = pick.Basis switch
            {
                PickBasis.ModsAndDamage => "가격, 옵션, 초당 피해를 봤습니다.",
                PickBasis.ModsAndDefence => "가격, 옵션, 방어 수치를 봤습니다.",
                PickBasis.Rolls => RollText(pick),
                PickBasis.RollsAndDamage => $"가격, 옵션, 초당 피해를 봤습니다. {RollText(pick)}".TrimEnd(),
                PickBasis.RollsAndDefence => $"가격, 옵션, 방어 수치를 봤습니다. {RollText(pick)}".TrimEnd(),
                PickBasis.WantedStats => "가격과 검색 조건에 넣은 옵션의 수치만 봤습니다.",
                PickBasis.Gem => "가격과 젬 레벨, 퀄리티, 홈을 봤습니다.",
                PickBasis.Base => "가격과 아이템 레벨, 퀄리티, 홈을 봤습니다.",
                PickBasis.PriceOnly => "옵션을 비교할 기준이 없어 가격만 봤습니다.",
                _ => null,
            };
            return basis is null ? result : $"{result} {basis}";
        }

        private static string? RollText(BuyPick pick) => pick.Roll switch
        {
            null => null,
            > 1 => "옵션 수치는 평균이 원래 범위의 최고치를 넘습니다.",
            < 0 => "옵션 수치는 평균이 원래 범위의 최저치보다 낮습니다.",
            { } roll => $"옵션 수치는 평균이 범위의 {roll * 100:0}% 지점입니다.",
        };

        private static Brush Resource(string key) => (Brush)Application.Current.FindResource(key);
    }
}
