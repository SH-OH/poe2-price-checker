using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.App.Views;

/// <summary>커서 옆에 뜨는 시세 창.</summary>
public partial class PriceWindow : Window
{
    private readonly List<(StatFilter Filter, CheckBox Check, TextBox Min)> statControls = [];
    private PriceCheckPlan? plan;
    private Uri? tradePage;
    private bool showingResult;

    public PriceWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) =>
        {
            // 사용자가 창을 눌러 썼다가 게임으로 돌아가면 닫는다.
            if (IsVisible)
            {
                Close();
            }
        };
    }

    /// <summary>
    /// "검색"이나 Enter를 눌렀을 때. 화면에서 고친 조건이 계획에 반영된 뒤 불린다.
    /// 두 번째 값은 5분 안의 같은 검색 결과를 다시 써도 되는지다. 결과를 본 뒤 "다시 검색"을 누르면 새로 찾는다.
    /// </summary>
    public event Func<PriceCheckPlan, bool, Task>? SearchRequested;

    /// <summary>Enter 단축키에서 부른다. "검색" 버튼을 누른 것과 같다.</summary>
    public Task RequestSearchAsync() => SearchAsync();

    public void ShowMessage(string title, string message)
    {
        ItemNameText.Text = title;
        ItemInfoText.Text = string.Empty;
        FilterPanel.Visibility = Visibility.Collapsed;
        ResultList.Visibility = Visibility.Collapsed;
        ReferenceText.Visibility = Visibility.Collapsed;
        SearchButton.IsEnabled = false;
        OpenTradeButton.IsEnabled = false;
        StatusText.Text = message;
        showingResult = false;
    }

    public void ShowPlan(PriceCheckPlan newPlan)
    {
        plan = newPlan;
        tradePage = null;
        var item = newPlan.Item;
        ItemNameText.Text = item.DisplayName;
        ItemInfoText.Text = DescribeItem(newPlan);

        statControls.Clear();
        StatRows.Children.Clear();
        var isSearch = newPlan.Mode == PriceCheckMode.Search;
        FilterPanel.Visibility = isSearch ? Visibility.Visible : Visibility.Collapsed;
        UseBaseTypeCheck.IsChecked = newPlan.UseBaseType;
        UseBaseTypeCheck.IsEnabled = newPlan.BaseType is not null && newPlan.Name is null;
        UseItemLevelCheck.IsChecked = newPlan.UseItemLevel;
        UseItemLevelCheck.IsEnabled = item.ItemLevel is not null;
        UseItemLevelCheck.Content = item.ItemLevel is { } level ? $"아이템 레벨 {level} 이상" : "아이템 레벨 이상";

        foreach (var filter in newPlan.Stats)
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var min = new TextBox
            {
                Width = 52,
                Text = filter.Min?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                ToolTip = "최솟값 (비우면 값 상관없이 검색)",
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(min, Dock.Right);
            var check = new CheckBox
            {
                IsChecked = filter.Enabled,
                Content = new TextBlock { Text = $"{KindLabel(filter.Kind)}{filter.Text}", TextWrapping = TextWrapping.Wrap },
            };
            row.Children.Add(min);
            row.Children.Add(check);
            StatRows.Children.Add(row);
            statControls.Add((filter, check, min));
        }

        if (newPlan.UnmatchedMods.Count > 0)
        {
            UnmatchedText.Text = "거래소 옵션과 맞추지 못한 줄: " + string.Join(" / ", newPlan.UnmatchedMods.Select(mod => mod.Text));
            UnmatchedText.Visibility = Visibility.Visible;
        }
        else
        {
            UnmatchedText.Visibility = Visibility.Collapsed;
        }

        SearchButton.IsEnabled = true;
        SearchButton.Content = "검색 (Enter)";
        showingResult = false;
        OpenTradeButton.IsEnabled = false;
        ResultList.Visibility = Visibility.Collapsed;
        ReferenceText.Visibility = Visibility.Collapsed;
    }

    /// <summary>거래소에 묻기 전에 보여 줄 것. 시세표 가격이 있으면 함께 보여 준다.</summary>
    public void ShowReady(InstantPrice instant)
    {
        ShowReference(instant.Reference, instant.ReferenceCurrencyName);
        StatusText.Text = instant.Reference is null
            ? "조건을 확인하고 Enter나 '검색'을 누르면 거래소에서 찾습니다."
            : "매물을 보려면 Enter나 '검색'을 누르세요.";
    }

    public void ShowSearching()
    {
        SearchButton.IsEnabled = false;
        StatusText.Text = "거래소에서 찾는 중...";
    }

    public void ShowResult(PriceCheckResult result)
    {
        SearchButton.IsEnabled = true;
        SearchButton.Content = "다시 검색";
        showingResult = true;
        tradePage = result.TradePage;
        OpenTradeButton.IsEnabled = tradePage is not null;

        StatusText.Text = (result.Total == 0
            ? "매물이 없습니다. 옵션을 줄여 다시 검색해 보세요."
            : $"매물 {result.Total:N0}개 중 싼 순서 {result.Listings.Count}개")
            + (result.CachedAt is { } cachedAt ? $" · {FormatAgo(cachedAt)} 검색 결과" : string.Empty);

        ResultList.ItemsSource = result.Listings.Select(listing => new ResultRow(listing, result.Mode)).ToList();
        ResultList.Visibility = result.Listings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        ShowReference(result.Reference, result.ReferenceCurrencyName);
    }

    private void ShowReference(Core.Ninja.NinjaReference? reference, string? currencyName)
    {
        if (reference is null)
        {
            ReferenceText.Visibility = Visibility.Collapsed;
            return;
        }

        ReferenceText.Text = $"poe.ninja 시세: {FormatNumber(reference.Value)} {currencyName ?? reference.CurrencyId} ({FormatAgo(reference.FetchedAt)} 기준)";
        ReferenceText.Visibility = Visibility.Visible;
    }

    private static string FormatAgo(DateTimeOffset at)
    {
        var age = DateTimeOffset.UtcNow - at;
        return age.TotalMinutes < 1 ? "방금"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}분 전"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}시간 전"
            : $"{(int)age.TotalDays}일 전";
    }

    public void ShowError(string message)
    {
        SearchButton.IsEnabled = plan is not null;
        StatusText.Text = message;
    }

    private void ApplyEdits()
    {
        if (plan is null)
        {
            return;
        }

        plan.UseBaseType = UseBaseTypeCheck.IsChecked == true;
        plan.UseItemLevel = UseItemLevelCheck.IsChecked == true;
        foreach (var (filter, check, min) in statControls)
        {
            filter.Enabled = check.IsChecked == true;
            filter.Min = double.TryParse(min.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
        }
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e) => await SearchAsync();

    private async Task SearchAsync()
    {
        if (plan is null || SearchRequested is null || !SearchButton.IsEnabled)
        {
            return;
        }

        ApplyEdits();
        await SearchRequested(plan, !showingResult);
    }

    private void OnOpenTradeClick(object sender, RoutedEventArgs e)
    {
        if (tradePage is not null)
        {
            Process.Start(new ProcessStartInfo(tradePage.ToString()) { UseShellExecute = true });
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private static string DescribeItem(PriceCheckPlan plan)
    {
        var item = plan.Item;
        var parts = new List<string>();
        if (plan.Mode == PriceCheckMode.Exchange)
        {
            parts.Add("환전 시세");
        }
        else if (item.ItemClass is not null)
        {
            parts.Add(item.ItemClass);
        }

        if (item.ItemLevel is { } level) parts.Add($"아이템 레벨 {level}");
        if (item.Corrupted) parts.Add(item.Language == Core.GameLanguage.Korean ? "타락" : "Corrupted");
        if (item.Unidentified) parts.Add(item.Language == Core.GameLanguage.Korean ? "미확인" : "Unidentified");
        parts.Add($"리그: {plan.League}");
        return string.Join(" · ", parts);
    }

    private static string KindLabel(ModKind kind) => kind switch
    {
        ModKind.Implicit => "[고정] ",
        ModKind.Enchant => "[인챈트] ",
        ModKind.Rune => "[룬] ",
        ModKind.Crafted => "[제작] ",
        ModKind.Fractured => "[분열] ",
        ModKind.Desecrated => "[훼손] ",
        _ => string.Empty,
    };

    internal static string FormatNumber(double value) =>
        value >= 100 ? value.ToString("N0", CultureInfo.InvariantCulture)
        : value >= 1 ? value.ToString("0.##", CultureInfo.InvariantCulture)
        : value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>결과 목록 한 줄.</summary>
    public sealed class ResultRow(PriceListing listing, PriceCheckMode mode)
    {
        public string Price { get; } = mode == PriceCheckMode.Exchange && listing.ItemAmount is { } itemAmount
            ? $"{FormatNumber(listing.UnitPrice)} {listing.CurrencyName} ({FormatNumber(listing.Amount)}:{FormatNumber(itemAmount)})"
            : $"{FormatNumber(listing.Amount)} {listing.CurrencyName}";

        public string Seller { get; } = (listing.IsAfk ? "[자리 비움] " : listing.IsOnline ? string.Empty : "[오프라인] ") + (listing.Seller ?? "-");

        public string Age { get; } = FormatAge(listing.Indexed);

        private static string FormatAge(DateTimeOffset? indexed)
        {
            if (indexed is null)
            {
                return "-";
            }

            var age = DateTimeOffset.UtcNow - indexed.Value;
            return age.TotalMinutes < 1 ? "방금"
                : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}분 전"
                : age.TotalDays < 1 ? $"{(int)age.TotalHours}시간 전"
                : $"{(int)age.TotalDays}일 전";
        }
    }
}
