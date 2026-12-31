using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.App.Views;

/// <summary>즐겨찾기한 매물을 검색 결과 위에 겹쳐 보여 준다. 거래소에 아직 있는지와 가격이 바뀌었는지도 적는다.</summary>
public partial class FavoritePanel : UserControl
{
    private readonly ObservableCollection<FavoriteRow> rows = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>확인하는 중이면 거래소 제한 때문에 얼마나 기다리는지. 확인하지 않으면 null.</summary>
    private RequestWait? checking;

    public FavoritePanel()
    {
        InitializeComponent();
        FavoriteRows.ItemsSource = rows;
        timer.Tick += (_, _) => ShowSummary();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                checking = null;
                timer.Stop();
            }
        };
    }

    public event Action? CloseRequested;

    /// <summary>"지금 확인"을 눌렀다.</summary>
    public event Action? CheckRequested;

    /// <summary>"거래소에 없는 매물 빼기"를 눌렀다.</summary>
    public event Action? RemoveGoneRequested;

    /// <summary>"웹 거래소에서 사기"를 눌렀다.</summary>
    public event Action<MarketListing>? BuyOnWeb;

    /// <summary>매물의 별을 눌렀다. 다시 담았으면 true, 뺐으면 false다.</summary>
    public event Action<FavoriteListing, bool>? Toggled;

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open(IReadOnlyList<FavoriteListing> favorites)
    {
        rows.Clear();
        foreach (var favorite in favorites)
        {
            rows.Add(new FavoriteRow(favorite));
        }

        WarningText.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
        ShowSummary();
        // 키보드로 적는 글이 뒤에 가려진 검색 칸에 들어가지 않게 한다.
        Focus();
        if (rows.Count > 0)
        {
            FavoriteRows.ScrollIntoView(rows[0]);
        }
    }

    /// <summary>확인한 매물만 새 내용으로 바꾼다. 여기서 뺀 매물은 닫을 때까지 자리를 지켜 다시 담을 수 있게 한다.</summary>
    public void Refresh(IReadOnlyList<FavoriteListing> favorites)
    {
        foreach (var favorite in favorites)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].Favorite.Id == favorite.Id && rows[i].Favorite != favorite)
                {
                    rows[i] = new FavoriteRow(favorite);
                }
            }
        }

        ShowSummary();
    }

    public void ShowChecking(RequestWait wait)
    {
        checking = wait;
        WarningText.Visibility = Visibility.Collapsed;
        timer.Start();
        ShowSummary();
    }

    /// <param name="problem">다 확인하지 못했을 때의 안내. 다 확인했으면 null.</param>
    public void ShowChecked(string? problem)
    {
        checking = null;
        timer.Stop();
        WarningText.Text = problem is null ? string.Empty : $"거래소에 아직 있는지 다 확인하지 못했습니다. {problem}";
        WarningText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        ShowSummary();
    }

    private void ShowSummary()
    {
        var kept = rows.Where(row => row.Row.IsFavorite).ToList();
        var gone = kept.Count(row => row.IsGone);
        TitleText.Text = kept.Count > 0 ? $"즐겨찾기 {kept.Count}개" : "즐겨찾기";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FavoriteRows.Visibility = Buttons.Visibility = SummaryText.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        CheckButton.IsEnabled = checking is null && kept.Count > 0;
        RemoveGoneButton.Content = $"거래소에 없는 매물 {gone}개 빼기";
        RemoveGoneButton.Visibility = gone > 0 && checking is null ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Text = checking is { } wait
            ? wait.LeftText(DateTimeOffset.UtcNow) is { } left
                ? $"거래소에 막히지 않게 잠깐 기다리는 중입니다. {left} 뒤 이어서 확인합니다."
                : "거래소에 아직 있는지 확인하는 중..."
            : CheckedText(kept);
    }

    private string CheckedText(IReadOnlyList<FavoriteRow> kept)
    {
        const string order = "최근에 담은 매물이 위에 있습니다.";
        // 다 확인하지 못했다고 적었으면 "방금 확인했습니다"를 함께 적지 않는다.
        if (kept.Count == 0 || WarningText.Visibility == Visibility.Visible || kept.Any(row => row.Favorite.CheckedAt is null))
        {
            return order;
        }

        return $"{PriceWindow.FormatAgo(kept.Min(row => row.Favorite.CheckedAt!.Value))} 확인했습니다. {order}";
    }

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row)
        {
            return;
        }

        row.Row.IsFavorite = !row.Row.IsFavorite;
        Toggled?.Invoke(row.Favorite, row.Row.IsFavorite);
        ShowSummary();
    }

    private void OnBuyOnWebClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            BuyOnWeb?.Invoke(row.Favorite.Listing);
        }
    }

    private FavoriteRow? RowOf(object sender) =>
        (sender as FrameworkElement)?.DataContext is SearchWindow.ListingRow card ? rows.FirstOrDefault(row => row.Row == card) : null;

    private void OnCheckClick(object sender, RoutedEventArgs e) => CheckRequested?.Invoke();

    private void OnRemoveGoneClick(object sender, RoutedEventArgs e) => RemoveGoneRequested?.Invoke();

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e) => CloseRequested?.Invoke();

    /// <summary>즐겨찾기한 매물 한 줄.</summary>
    public sealed class FavoriteRow
    {
        public FavoriteRow(FavoriteListing favorite)
        {
            Favorite = favorite;
            Row = new SearchWindow.ListingRow(favorite.Listing) { CanFavorite = true, IsFavorite = true, IsGone = favorite.IsGone };
            Status = favorite.IsGone ? "거래소에 없음 · 팔렸거나 판매자가 내린 매물입니다."
                : favorite.PriceChanged ? $"가격 바뀜 · 즐겨찾기할 때 가격은 {PriceText(favorite.AddedPrice)}"
                : string.Empty;
            StatusBrush = (Brush)Application.Current.FindResource(favorite.IsGone ? "Bad" : "Warn");
        }

        public FavoriteListing Favorite { get; }
        public SearchWindow.ListingRow Row { get; }
        public bool IsGone => Favorite.IsGone;
        public string Status { get; }
        public Brush StatusBrush { get; }
        public bool HasStatus => Status.Length > 0;

        private static string PriceText(ListedPrice price) =>
            price.CurrencyId.Length == 0 ? "가격 없음" : $"{PriceWindow.FormatNumber(price.Amount)} {price.CurrencyName}";
    }
}
