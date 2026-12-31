using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Poe2PriceChecker.App.Native;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;
using Poe2PriceChecker.Core.Valuables;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 시세 창. 맨 위에 "추천 판매가" 결론을 크게 보여 주고, 그 아래에 근거가 되는 매물 목록과 검색 조건을 둔다.
/// 처음 쓰는 사람도 읽을 수 있게 숫자마다 무슨 뜻인지 한 줄씩 붙인다.
/// </summary>
public partial class PriceWindow : Window
{
    private static readonly Brush ValueBrush = Brush("#FFE7B478");
    private static readonly Brush PlainBrush = Brush("#FFE7E5E4");

    private readonly List<(StatFilter Filter, CheckBox Check, TextBox Min)> statControls = [];
    private readonly List<(ValueFilter Filter, CheckBox Check, TextBox Min)> valueControls = [];
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private PriceCheckPlan? plan;
    private Uri? tradePage;
    private bool showingResult;

    /// <summary>마지막 검색 뒤 검색 조건을 바꿨는지. 바꾼 조건으로 5분 안에 찾은 적이 있으면 그 결과를 쓴다.</summary>
    private bool filtersEdited;
    private DateTime searchStarted;
    private RequestWait? waiting;

    public PriceWindow()
    {
        InitializeComponent();
        WidthForButtons = MeasureButtons();
        Deactivated += (_, _) =>
        {
            // 사용자가 창을 눌러 썼다가 게임으로 돌아가면 닫는다. 화폐 시세표처럼 이 프로그램의 다른 창으로
            // 옮겨 간 것이면 그대로 둔다. 새 창이 활성화된 뒤에 확인하도록 한 박자 늦춘다.
            Dispatcher.BeginInvoke(() =>
            {
                var ownWindowActive = Application.Current.Windows.OfType<Window>().Any(other => other != this && other.IsActive);
                if (KeepOpen || !IsVisible || IsActive)
                {
                    return;
                }

                if (ownWindowActive)
                {
                    // 매물 정보는 늘 맨 위에 떠서, 새로 연 창을 가린다.
                    CloseCard();
                }
                else if (pinned is null || !GameWindow.IsForeground())
                {
                    // 매물 정보를 고정해 두었으면 게임을 눌러도 남긴다. Esc로 닫는다.
                    Close();
                }
            }, System.Windows.Threading.DispatcherPriority.Background);
        };
        Closed += (_, _) =>
        {
            searchTimer.Stop();
            CloseCard();
        };
        hoverTimer.Tick += (_, _) => OnHoverSettled();
        LocationChanged += (_, _) => MoveCard();
        searchTimer.Tick += (_, _) => ShowProgress();
        SizeChanged += (_, _) => KeepInsideBottom();
        ResultList.SizeChanged += (_, _) => FitPriceColumn();
    }

    private const string PreloadItem = """
        아이템 종류: 반지
        아이템 희귀도: 희귀
        미리 준비
        사파이어 반지
        --------
        아이템 레벨: 80
        --------
        생명력 최대치 +42
        """;

    /// <summary>
    /// 창을 화면 밖에 한 번 띄웠다가 닫는다. 창을 처음 만들 때는 화면 구성과 글꼴을 읽느라 1초 가까이 걸리므로,
    /// 프로그램을 켤 때 미리 해 두어 첫 시세 확인이 늦지 않게 한다. 게임의 포커스는 뺏지 않는다.
    /// </summary>
    public static void Preload()
    {
        var item = ItemParser.Parse(PreloadItem);
        var plan = new PriceCheckPlan
        {
            Item = item,
            Mode = PriceCheckMode.Search,
            League = string.Empty,
            Stats = [.. item.Mods.Select(line => new StatFilter { Match = new StatMatch(line, new StatDefinition(string.Empty, "explicit", line.Text), []) })],
        };
        var listing = new PriceListing(1, "exalted", "엑잘티드 오브", null, IsOnline: false, IsAfk: false, DateTimeOffset.UtcNow);
        var window = new PriceWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
        window.ShowPlan(plan);
        window.ShowResult(new PriceCheckResult
        {
            Mode = plan.Mode,
            Total = 1,
            Listings = [listing],
            Summary = PriceSummary.From([listing], null),
        });
        window.Show();
        // 그리기까지 끝난 뒤에 닫아야 그리는 데 필요한 것도 준비된다.
        window.Dispatcher.BeginInvoke(window.Close, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>버튼 줄이 접히지 않는 창 너비. 화면이 좁으면 이보다 좁게 놓고 버튼을 두 줄로 접는다.</summary>
    public double WidthForButtons { get; }

    /// <summary>검색 버튼에 쓰는 글. 글이 바뀌어도 버튼 줄이 접히지 않게 가장 긴 것에 창 너비를 맞춘다.</summary>
    private static class SearchLabel
    {
        public const string First = "거래소에서 찾기 (Enter)";
        public const string Searching = "찾는 중…";
        public const string Again = "다시 검색";
        public const string Changed = "바뀐 조건으로 검색";
        public static readonly string[] All = [First, Searching, Again, Changed];
    }

    /// <summary>글꼴에 따라 글 너비가 달라지므로 버튼을 실제로 재서 정한다.</summary>
    private double MeasureButtons()
    {
        var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
        var shown = SearchButton.Content;
        var row = 0.0;
        foreach (var label in SearchLabel.All)
        {
            SearchButton.Content = label;
            ButtonRow.InvalidateMeasure();
            ButtonRow.Measure(unlimited);
            row = Math.Max(row, ButtonRow.DesiredSize.Width);
        }

        SearchButton.Content = shown;
        // 내용이 길면 스크롤 막대가 생겨 그만큼 좁아진다.
        return Math.Ceiling(row + Body.Margin.Left + Body.Margin.Right + ScrollBarWidth + BorderThickness.Left + BorderThickness.Right);
    }

    /// <summary>App.xaml의 스크롤 막대 너비.</summary>
    private const double ScrollBarWidth = 10;

    /// <summary>조건을 일부 빼고 찾았을 때 거래소 로그인을 권하는 말. 권할 것이 없으면 null을 준다.</summary>
    public Func<string?>? LoginHint { get; init; }

    /// <summary>true인 동안에는 창이 앞에서 물러나도 닫지 않는다. 다음 아이템을 이 창에 이어서 보여 줄 때 쓴다.</summary>
    public bool KeepOpen { get; set; }

    /// <summary>정해진 자리와 크기로 고정한다. 내용이 넘치면 안에서 스크롤한다.</summary>
    public void PlaceFixed(PriceWindowLayout layout)
    {
        BottomLimit = double.PositiveInfinity;
        TopLimit = double.NegativeInfinity;
        SizeToContent = SizeToContent.Manual;
        MaxHeight = double.PositiveInfinity;
        Width = layout.Width;
        Height = layout.Height;
        Left = layout.Left;
        Top = layout.Top;
    }

    /// <summary>높이를 내용에 맞춘다. 위치와 위아래 한계는 부르는 쪽에서 정한다.</summary>
    public void FitToContent()
    {
        Width = WidthForButtons;
        Height = double.NaN;
        SizeToContent = SizeToContent.Height;
    }

    /// <summary>매물 목록의 가격 열이 창 너비에 맞춰 남는 자리를 쓴다.</summary>
    private void FitPriceColumn()
    {
        // 나머지는 목록 테두리와 줄 안쪽 여백이다.
        PriceColumn.Width = Math.Max(120, ResultList.ActualWidth - BuyColumn.Width - AgeColumn.Width - 14);
    }

    /// <summary>창 아래쪽이 이 값(DIP)을 넘지 않게 위로 올린다. 위치를 정할 때 함께 정한다.</summary>
    public double BottomLimit
    {
        get => bottomLimit;
        set
        {
            bottomLimit = value;
            FitHeight();
        }
    }

    /// <summary>창 위쪽이 이 값(DIP)보다 위로 가지 않게 한다.</summary>
    public double TopLimit
    {
        get => topLimit;
        set
        {
            topLimit = value;
            FitHeight();
        }
    }

    private double bottomLimit = double.PositiveInfinity;
    private double topLimit = double.NegativeInfinity;

    /// <summary>창이 게임 화면(또는 모니터) 높이를 넘지 않게 한다. 넘치는 부분은 스크롤한다.</summary>
    private void FitHeight()
    {
        if (!double.IsInfinity(bottomLimit) && !double.IsInfinity(topLimit) && bottomLimit - topLimit > 200)
        {
            MaxHeight = bottomLimit - topLimit;
        }
    }

    /// <summary>
    /// "검색"이나 Enter를 눌렀을 때. 화면에서 고친 조건이 계획에 반영된 뒤 불린다.
    /// 두 번째 값은 5분 안의 같은 검색 결과를 다시 써도 되는지다. 결과를 본 뒤 조건을 그대로 두고 "다시 검색"을 누르면 새로 찾는다.
    /// </summary>
    public event Func<PriceCheckPlan, bool, Task>? SearchRequested;

    /// <summary>이 계획으로 거래소에서 몇 번 더 찾을 수 있는지 묻는다.</summary>
    public Func<PriceCheckPlan, RequestAllowance?>? Allowance { get; init; }

    /// <summary>비싼 아이템 목록에 있는 것의 마지막 시세를 묻는다. 예: "55.0 디바인 (12월 27일 조사)".</summary>
    public Func<ValuableItem, string?>? ValuablePriceText { get; init; }

    /// <summary>"방금 본 아이템"에서 하나를 눌렀을 때.</summary>
    public event Action<RecentCheck>? RecentRequested;

    /// <summary>"검색 조건" 맨 위의 체크를 직접 눌렀을 때. 다음 아이템에도 쓰도록 기억하게 한다.</summary>
    public event Action<PriceCheckPlan, SearchCheck, bool>? CheckChosen;

    /// <summary>"거래소 검색 창에서 보기"를 눌렀을 때. 화면에서 고친 조건이 계획에 반영된 뒤 불린다.</summary>
    public event Action<PriceCheckPlan>? OpenSearchRequested;

    /// <summary>매물 하나만 보여 주는 웹 거래소 페이지를 묻는다. 두 번째 값은 리그다.</summary>
    public Func<MarketListing, string, Uri?>? ListingPage { get; init; }

    /// <summary>"화폐 시세표" 버튼을 눌렀을 때.</summary>
    public event Action? CurrencyTableRequested;

    /// <summary>Enter 단축키에서 부른다. "검색" 버튼을 누른 것과 같다.</summary>
    public Task RequestSearchAsync() => SearchAsync();

    public void KeepInsideBottom()
    {
        if (double.IsInfinity(BottomLimit) || ActualHeight <= 0)
        {
            return;
        }

        if (Top + ActualHeight > BottomLimit)
        {
            Top = Math.Max(TopLimit, BottomLimit - ActualHeight);
        }
    }

    /// <summary>복사 실패 등 알림만 보여 준다.</summary>
    public void ShowMessage(string title, string message)
    {
        searchTimer.Stop();
        CloseCard();
        plan = null;
        ItemNameText.Text = title;
        ItemNameText.Foreground = ValueBrush;
        ItemInfoText.Text = string.Empty;
        ValuablePanel.Visibility = Visibility.Collapsed;
        SetVerdict("알림", message, null, null, big: false);
        FilterExpander.Visibility = Visibility.Collapsed;
        ListingsPanel.Visibility = Visibility.Collapsed;
        ReferenceText.Visibility = Visibility.Collapsed;
        SearchButton.IsEnabled = false;
        OpenSearchButton.IsEnabled = false;
        OpenTradeButton.IsEnabled = false;
        FooterText.Text = "Esc로 닫기";
        UpdateAllowance();
        showingResult = false;
    }

    /// <summary>방금 본 아이템을 최근 것부터 보여 준다. 지금 보고 있는 것은 부르는 쪽에서 뺀다.</summary>
    public void ShowRecent(IReadOnlyList<RecentCheck> recent)
    {
        RecentItems.Children.Clear();
        foreach (var check in recent)
        {
            var name = new TextBlock { Text = check.Name, FontSize = 12, Foreground = RarityBrush(check.Rarity), MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis };
            var price = new TextBlock { Text = ResultPrice(check.Result, check.Plan), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 1, 0, 0) };
            var button = new Button
            {
                Style = (Style)FindResource("RecentButton"),
                Content = new StackPanel { Children = { name, price } },
                ToolTip = $"{check.Name} · {FormatAgo(check.At)} 확인",
            };
            button.Click += (_, _) => RecentRequested?.Invoke(check);
            RecentItems.Children.Add(button);
        }

        RecentPanel.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>한 줄로 줄인 결론. 예: "7 카오스".</summary>
    private static string ResultPrice(PriceCheckResult result, PriceCheckPlan plan) =>
        ShownText(result) is { } shown ? shown
        : result is { NeedsLogin: true, Reference: { } reference } ? ReferencePrice(reference, result.ReferenceCurrencyName)
        : result.Summary is not { } summary ? "매물 없음"
        : SellsAtReference(result, plan) ? ReferencePrice(result.Reference!, result.ReferenceCurrencyName)
        : result.Sell is { } sell ? $"{FormatNumber(sell.Amount)} {CurrencyLabel(sell.CurrencyId, result.SellCurrencyName)}"
        : $"{FormatNumber(summary.TypicalAmount)} {CurrencyLabel(summary.TypicalCurrencyId, result.SummaryCurrencyName)}";

    /// <summary>자주 보는 화폐는 흔히 부르는 짧은 이름으로 쓴다. 화폐 시세표의 열 이름과 같다.</summary>
    internal static string CurrencyLabel(string id, string? name)
    {
        var korean = name is not null && name.Any(letter => letter is >= '가' and <= '힣');
        return (id, korean) switch
        {
            ("exalted", true) => "엑잘티드",
            ("divine", true) => "디바인",
            ("chaos", true) => "카오스",
            _ => name ?? id,
        };
    }

    public void ShowPlan(PriceCheckPlan newPlan)
    {
        searchTimer.Stop();
        CloseCard();
        plan = newPlan;
        tradePage = null;
        showingResult = false;
        var item = newPlan.Item;
        ItemNameText.Text = item.DisplayName;
        ItemNameText.Foreground = RarityBrush(item.Rarity);
        ItemInfoText.Text = DescribeItem(newPlan);
        FooterText.Text = $"리그: {newPlan.League} · {StatusLabel(newPlan.Mode == PriceCheckMode.Exchange ? ListingStatus.Online : newPlan.Status)} 매물 기준 · Esc로 닫기";

        BuildFilters(newPlan);
        ShowValuable(newPlan);
        UpdateAllowance();

        SearchButton.IsEnabled = true;
        SearchButton.Content = SearchLabel.First;
        OpenSearchButton.IsEnabled = false;
        OpenTradeButton.IsEnabled = false;
        ListingsPanel.Visibility = Visibility.Collapsed;
        ReferenceText.Visibility = Visibility.Collapsed;
        VerdictWarning.Visibility = Visibility.Collapsed;
        LoosenButton.Visibility = Visibility.Collapsed;
    }

    /// <summary>놓치기 쉬운 비싼 아이템이면 맨 위에 알린다.</summary>
    private void ShowValuable(PriceCheckPlan newPlan)
    {
        // 비싼 아이템 목록에서 연 것은 이미 알고 눌렀으므로 다시 알리지 않는다.
        if (newPlan.Valuable is not { } match || newPlan.Item.RawText.Length == 0)
        {
            ValuablePanel.Visibility = Visibility.Collapsed;
            return;
        }

        var price = ValuablePriceText?.Invoke(match.Item);
        if (match.Unidentified)
        {
            ValuableTitle.Text = "버리지 말고 감정해 보세요";
            ValuableDetail.Text = $"감정했을 때 '{match.Item.Title}'에 맞으면 비싸게 팔립니다."
                + (price is null ? string.Empty : $" 시세는 {price}입니다.")
                + " 드물게 나오므로, 안 나오는 때가 훨씬 많습니다.";
        }
        else
        {
            ValuableTitle.Text = "놓치기 쉬운 비싼 아이템입니다";
            ValuableDetail.Text = $"{match.Item.Title}" + (price is null ? string.Empty : $": {price}") + ". 아래에서 지금 매물을 확인한 뒤 파세요.";
        }

        ValuablePanel.Visibility = Visibility.Visible;
    }

    /// <summary>거래소에 묻기 전에 시세표 가격을 결론 자리에 보여 준다. 빌드 찾기의 "시세 보기"에서 쓴다.</summary>
    public void ShowReady(InstantPrice instant)
    {
        if (plan is null || instant.Reference is not { } reference)
        {
            return;
        }

        OpenSearchButton.IsEnabled = true;
        SetVerdict(
            "poe.ninja 시세",
            ReferencePrice(reference, instant.ReferenceCurrencyName),
            $"{FormatAgo(reference.FetchedAt)} 받은 시세표입니다. 거래소 검색 횟수는 쓰지 않았습니다.",
            (plan.Item.Rarity == ItemRarity.Unique ? "옵션 수치에 따라 실제 값은 꽤 다를 수 있습니다. " : string.Empty)
                + "지금 올라온 실제 매물 가격을 보려면 Enter를 누르세요.",
            big: true);
    }

    /// <summary>찾는 동안. 시세표 가격이 있으면 매물이 나오기 전에 참고로 먼저 보여 준다.</summary>
    public void ShowSearching(RequestWait wait, InstantPrice? instant = null)
    {
        if (instant?.Reference is { } reference)
        {
            ShowReference(reference, instant.ReferenceCurrencyName);
        }

        waiting = wait;
        SearchButton.IsEnabled = false;
        SearchButton.Content = SearchLabel.Searching;
        OpenSearchButton.IsEnabled = false;
        searchStarted = DateTime.Now;
        SetVerdict(
            "검색 중",
            "거래소에서 찾는 중…",
            "0초 지남",
            SlowHint,
            big: false);
        searchTimer.Start();
    }

    private const string SlowHint = "거래소 응답이 느리면 30초 넘게 걸릴 수 있습니다. 기다리는 동안 게임을 계속해도 됩니다.";

    private void ShowProgress()
    {
        if (waiting?.LeftText(DateTimeOffset.UtcNow) is { } left)
        {
            VerdictValue.Text = $"{left} 뒤 자동으로 찾습니다";
            VerdictDetail.Text = "거래소에 막히지 않게 잠깐 기다리는 중입니다.";
            VerdictHint.Text = "짧은 시간에 너무 많이 찾으면 거래소가 길게는 30분 동안 막습니다. 이대로 두고 게임을 계속해도 됩니다.";
            return;
        }

        VerdictValue.Text = "거래소에서 찾는 중…";
        VerdictDetail.Text = $"{(int)(DateTime.Now - searchStarted).TotalSeconds}초 지남";
        VerdictHint.Text = SlowHint;
    }

    private void UpdateAllowance()
    {
        AllowanceText.Text = plan is { } current && Allowance?.Invoke(current) is { } allowance ? AllowanceLine(allowance) : string.Empty;
        AllowanceText.Visibility = AllowanceText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>"거래소 검색 22번 더 가능"처럼 남은 횟수를 한 줄로 쓴다.</summary>
    internal static string AllowanceLine(RequestAllowance allowance)
    {
        var next = RateLimitedException.Describe(allowance.NextFree);
        return Line() + (allowance.Rule.IsLong ? $" · {allowance.Rule.PeriodSeconds / 3600}시간 한도 {allowance.Rule.MaxHits}번" : string.Empty);

        string Line() => allowance.Left == 0 ? $"거래소 검색 횟수를 다 썼습니다 · {next} 뒤 다시 가능"
            : allowance.NextFree > TimeSpan.Zero ? $"거래소 검색 {allowance.Left}번 더 가능 · {next} 뒤부터 다시 늘어남"
            : $"거래소 검색 {allowance.Left}번 더 가능";
    }

    /// <summary>시세표 값. 아주 싼 것은 "0.02개"보다 "50개에 1"이 읽기 쉽다.</summary>
    internal static string ReferencePrice(NinjaReference reference, string? currencyName)
    {
        var name = CurrencyLabel(reference.CurrencyId, currencyName);
        return reference.Value is > 0 and < 0.1 ? $"{FormatNumber(1 / reference.Value)}개에 1 {name}" : $"{FormatNumber(reference.Value)} {name}";
    }

    public void ShowResult(PriceCheckResult result)
    {
        searchTimer.Stop();
        UpdateAllowance();
        SearchButton.IsEnabled = true;
        SearchButton.Content = SearchLabel.Again;
        OpenSearchButton.IsEnabled = true;
        showingResult = true;
        ShowUsedFilters();
        tradePage = result.TradePage;
        OpenTradeButton.IsEnabled = tradePage is not null;

        var totalText = result.TotalIsCapped ? $"{PriceCheckResult.TotalCap:N0}개 이상" : $"{result.Total:N0}개";
        var cached = result.CachedAt is { } cachedAt ? $" · {FormatAgo(cachedAt)} 검색한 결과를 다시 보여 줌" : string.Empty;

        if (result is { NeedsLogin: true, Reference: { } known })
        {
            SetVerdict(
                plan?.Item.RawText.Length > 0 ? "추천 판매가 (게임 안 화폐 거래소 평균)" : "게임 안 화폐 거래소 평균",
                ShownText(result) ?? ReferencePrice(known, result.ReferenceCurrencyName),
                $"{ShownReferenceText(result)}{FormatAgo(known.FetchedAt)} 받은 poe.ninja 시세입니다.",
                "판매자와 직접 거래하는 매물은 거래소가 로그인 없이는 보여 주지 않아 뺐습니다.",
                big: true);
            ListingsPanel.Visibility = Visibility.Collapsed;
        }
        else if (result.Summary is not { } summary)
        {
            SetVerdict(
                "예상 시세",
                "매물 없음",
                $"{StatusLabel(result.Status)} 매물이 하나도 없습니다{cached}.",
                plan?.CanLoosen(result.Total) == true
                    ? "옵션이 모두 맞는 매물이 없습니다. 아래 버튼으로 하나가 빠진 매물까지 찾거나, '검색 조건'에서 체크를 줄여 보세요."
                    : "조건이 너무 좁을 수 있습니다. 아래 '검색 조건'에서 체크를 줄이거나 최솟값을 낮춘 뒤 '다시 검색'을 누르세요.",
                big: true);
            FilterExpander.IsExpanded = FilterExpander.Visibility == Visibility.Visible;
            ListingsPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            ShowPrice(result, summary, $"{StatusLabel(result.Status)} 매물 {totalText}{cached}");

            ListingsTitle.Text = $"가장 싼 매물 {result.Listings.Count}개";
            ListingsHelp.Visibility = result.Listings.Any(listing => listing.Detail is not null) ? Visibility.Visible : Visibility.Collapsed;
            BuyColumn.Header = result.Status == ListingStatus.Securable ? string.Empty : "상태";
            var recommended = RecommendedRow(result);
            var rows = result.Listings.Select((listing, index) => new ResultRow(listing, result.Mode, result.Status, index == recommended)).ToList();
            KeepCard(rows);
            ResultList.ItemsSource = rows;
            ListingsPanel.Visibility = Visibility.Visible;
        }

        LoosenButton.Visibility = plan?.CanLoosen(result.Total) == true ? Visibility.Visible : Visibility.Collapsed;
        ShowWarning(result);
        ShowReference(result.NeedsLogin || (plan is not null && SellsAtReference(result, plan)) ? null : result.Reference, result.ReferenceCurrencyName);
    }

    // ---- 매물 정보 ----

    /// <summary>매물 정보를 띄우거나 닫기 전에 잠깐 기다린다. 줄을 스쳐 지나갈 때 깜빡이지 않게 한다.</summary>
    private readonly DispatcherTimer hoverTimer = new();

    private static readonly TimeSpan ShowDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan HideDelay = TimeSpan.FromMilliseconds(80);

    /// <summary>마우스가 올라가 있는 줄.</summary>
    private ResultRow? hovered;

    /// <summary>매물 정보를 고정한 줄. 고정하지 않았으면 null.</summary>
    private ResultRow? pinned;

    /// <summary>지금 매물 정보를 보여 주는 줄.</summary>
    private ResultRow? shown;

    /// <summary>매물 정보 칸의 너비. 창 왼쪽에 자리가 모자라면 MinCardWidth까지 줄인다.</summary>
    private const double CardWidth = 540;
    private const double MinCardWidth = 390;

    private void OnRowMouseEnter(object sender, MouseEventArgs e)
    {
        hovered = (sender as FrameworkElement)?.DataContext as ResultRow;
        if (pinned is not null)
        {
            return;
        }

        if (CardPopup.IsOpen && hovered?.Listing.Detail is not null)
        {
            hoverTimer.Stop();
            ShowCard(hovered);
        }
        else
        {
            WaitForHover(ShowDelay);
        }
    }

    private void OnRowMouseLeave(object sender, MouseEventArgs e)
    {
        hovered = null;
        if (pinned is null)
        {
            WaitForHover(HideDelay);
        }
    }

    private void WaitForHover(TimeSpan delay)
    {
        hoverTimer.Stop();
        hoverTimer.Interval = delay;
        hoverTimer.Start();
    }

    private void OnHoverSettled()
    {
        hoverTimer.Stop();
        if (pinned is not null)
        {
            return;
        }

        if (hovered is { Listing.Detail: not null } row)
        {
            ShowCard(row);
        }
        else if (!CardFrame.IsMouseOver)
        {
            // 화면이 좁아 매물 정보가 마우스 자리까지 덮었으면 닫지 않는다. 닫으면 다시 뜨기를 되풀이한다.
            CloseCard();
        }
    }

    /// <summary>누른 줄의 매물 정보를 고정한다. 고정한 줄을 또 누르면 푼다.</summary>
    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ResultRow { Listing.Detail: not null } row)
        {
            return;
        }

        hoverTimer.Stop();
        Pin(ReferenceEquals(row, pinned) ? null : row);
        ShowCard(row);
    }

    private void Pin(ResultRow? row)
    {
        if (pinned is not null)
        {
            pinned.IsPinned = false;
        }

        pinned = row;
        if (row is not null)
        {
            row.IsPinned = true;
        }
    }

    private void ShowCard(ResultRow row)
    {
        if (row.Listing.Detail is not { } detail)
        {
            return;
        }

        if (!ReferenceEquals(row, shown))
        {
            shown = row;
            var card = new SearchWindow.ListingRow(detail);
            if (plan is { } current)
            {
                var onMine = PriceCheckService.OnMine(current.Item);
                foreach (var mod in card.AllMods)
                {
                    mod.IsPicked = onMine(mod.Mod);
                }
            }

            Card.DataContext = card;
            CardLegend.Visibility = card.AllMods.Any(mod => mod.IsPicked) ? Visibility.Visible : Visibility.Collapsed;
            CardScroll.ScrollToTop();
        }

        var isPinned = pinned is not null;
        CardHint.Text = isPinned ? "고정됨 · 같은 줄을 다시 누르면 풀려요" : "줄을 누르면 이 정보가 고정돼요";
        CardHint.Foreground = isPinned ? ReferenceText.Foreground : (Brush)FindResource("Muted");
        // 자리를 비워 두어, 고정할 때 칸이 움직이지 않게 한다.
        CardCloseButton.Visibility = isPinned ? Visibility.Visible : Visibility.Hidden;
        CardFrame.BorderBrush = (Brush)FindResource(isPinned ? "AccentHover" : "Line");

        FitCard();
        if (ResultList.ItemContainerGenerator.ContainerFromItem(row) is FrameworkElement line)
        {
            CardPopup.VerticalOffset = line.TranslatePoint(default, Root).Y - 40;
        }

        CardPopup.IsOpen = true;
    }

    /// <summary>창 왼쪽에 남는 너비와 화면 높이에 맞춘다. 넘치는 내용은 스크롤한다.</summary>
    private void FitCard()
    {
        if (PresentationSource.FromVisual(this)?.CompositionTarget is not { } target)
        {
            return;
        }

        var corner = PointToScreen(default);
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)corner.X, (int)corner.Y)).Bounds;
        var gap = (corner.X - screen.Left) * target.TransformFromDevice.M11 - CardFrame.Margin.Left - CardFrame.Margin.Right;
        CardFrame.Width = gap >= MinCardWidth ? Math.Min(CardWidth, gap) : CardWidth;
        CardFrame.MaxHeight = screen.Height * target.TransformFromDevice.M22;
    }

    /// <summary>창을 옮기면 매물 정보도 따라 옮긴다. Popup은 값이 바뀌어야 자리를 다시 잡는다.</summary>
    private void MoveCard()
    {
        if (CardPopup.IsOpen)
        {
            FitCard();
            CardPopup.HorizontalOffset = CardPopup.HorizontalOffset == 0 ? 0.01 : 0;
        }
    }

    /// <summary>추천 판매가까지 정한 결과로 목록을 바꿀 때, 보고 있던 매물이 그대로 있으면 매물 정보도 그대로 둔다.</summary>
    private void KeepCard(IReadOnlyList<ResultRow> rows)
    {
        var same = shown is { } before ? rows.FirstOrDefault(row => ReferenceEquals(row.Listing, before.Listing)) : null;
        if (same is null)
        {
            CloseCard();
            return;
        }

        shown = same;
        hovered = hovered is null ? null : same;
        if (pinned is not null)
        {
            Pin(same);
        }
    }

    private void CloseCard()
    {
        hoverTimer.Stop();
        hovered = null;
        shown = null;
        Pin(null);
        CardPopup.IsOpen = false;
        Card.DataContext = null;
    }

    private void OnCardCloseClick(object sender, RoutedEventArgs e) => CloseCard();

    private void OnBuyOnWebClick(object sender, RoutedEventArgs e)
    {
        if (shown?.Listing.Detail is { } listing && plan is { } current && ListingPage?.Invoke(listing, current.League) is { } page)
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
        }
    }

    /// <summary>Esc를 눌렀을 때. 매물 정보를 고정해 두었으면 그것부터 닫는다.</summary>
    public void HandleEscape()
    {
        if (pinned is not null)
        {
            CloseCard();
        }
        else
        {
            Close();
        }
    }

    /// <summary>쌓이는 아이템은 게임 안 화폐 거래소에서 파는 것이 보통이라, 그 평균가를 추천 판매가로 쓴다.</summary>
    private static bool SellsAtReference(PriceCheckResult result, PriceCheckPlan plan) =>
        result is { Mode: PriceCheckMode.Exchange, Reference: not null, Summary: not null } && plan.Item.RawText.Length > 0;

    /// <summary>추천 판매가와 같은 가격의 매물이 있는 줄. 여럿이면 마지막 줄이고, 없으면 -1.</summary>
    internal static int RecommendedRow(PriceCheckResult result)
    {
        if (result.Sell is not { } sell)
        {
            return -1;
        }

        for (var index = result.Listings.Count - 1; index >= 0; index--)
        {
            var listing = result.Listings[index];
            if (listing.CurrencyId == sell.CurrencyId && Math.Max(1, Math.Floor(listing.UnitPrice)) == sell.Amount)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>결론 자리. 내 아이템이면 추천 판매가를, 빌드 찾기처럼 살 것을 찾는 때는 보통 가격을 크게 보여 준다.</summary>
    private void ShowPrice(PriceCheckResult result, PriceSummary summary, string count)
    {
        var cheapest = PriceText(summary.Cheapest, result.Mode);
        var typical = $"{FormatNumber(summary.TypicalAmount)} {CurrencyLabel(summary.TypicalCurrencyId, result.SummaryCurrencyName)}";
        var detail = string.Join(" · ", new[] { ConvertedText(result), count }.Where(part => part is not null));
        if (plan is { } current && SellsAtReference(result, current))
        {
            SetVerdict(
                "추천 판매가 (게임 안 화폐 거래소 평균)",
                ShownText(result) ?? ReferencePrice(result.Reference!, result.ReferenceCurrencyName),
                $"{ShownReferenceText(result)}직접 거래 매물 중 가장 싼 것 {cheapest} · {count}",
                null,
                big: true);
            ShowReason($"게임 안 화폐 거래소에서 이 비율로 팔면 됩니다. poe.ninja가 {FormatAgo(result.Reference!.FetchedAt)} 모은 평균 시세입니다. 아래 목록은 판매자와 직접 거래하는 매물입니다.");
        }
        else if (result.SellPending)
        {
            SetVerdict("추천 판매가", "추천 판매가 계산 중…", $"가장 싼 매물 {cheapest} · {count}", null, big: false);
        }
        else if (result.Sell is { } sell)
        {
            // 크게 쓴 값이 어림값이면, 거래소에 그대로 입력할 가격을 아래 줄에 함께 쓴다.
            var exact = $"{FormatNumber(sell.Amount)} {CurrencyLabel(sell.CurrencyId, result.SellCurrencyName)}";
            var shown = ShownText(result);
            SetVerdict(SellLabel(plan), shown ?? exact, shown is null ? detail : $"올릴 가격 {exact} · {count}", null, big: true);
            var (speed, reason) = SellReason(sell);
            ShowSpeed(sell.Speed, speed);
            ShowReason($"{reason}\n가장 싼 매물은 {cheapest}, 싼 매물 {summary.SampleSize}개의 중간 가격은 {typical}입니다.\n"
                + "거래소는 팔린 가격을 알려 주지 않아, 매물이 올라온 지 지난 시간으로 짐작한 값입니다.");
        }
        else if (plan is { SearchesWithOneMissing: true })
        {
            // 값진 옵션이 빠진 싼 매물이 앞에 오므로 추천 판매가라고 하지 않는다.
            SetVerdict("적어도 이 가격 (옵션 하나가 빠진 매물 기준)", $"{typical} 이상", detail, null, big: true);
            ShowReason($"옵션 하나가 없거나 낮은 매물 중에서 싼 {summary.SampleSize}개의 중간 가격입니다. 내 아이템은 옵션이 모두 있으니 이보다 비싸게 올려 보세요. "
                + "매물에 마우스를 올리면 어떤 옵션이 있는지 보입니다. 옵션이 모두 맞는 매물만 보려면 '검색 조건'에서 '옵션 하나는 빠져도 찾기'를 끄세요.");
        }
        else
        {
            SetVerdict("예상 시세 (보통 가격)", typical, detail, null, big: true);
            ShowReason($"가장 싼 매물 {summary.SampleSize}개의 중간 가격입니다. 가장 싼 매물은 {cheapest}입니다."
                + (summary.Converted ? " 화폐가 섞여 있어 poe.ninja 환율로 한 화폐로 바꿔 계산했습니다." : string.Empty));
        }
    }

    /// <summary>추천 판매가를 카오스나 디바인으로 바꾼 글. 바꾸지 않았으면 null.</summary>
    internal static string? ShownText(PriceCheckResult result) =>
        result.Shown is { } shown ? $"약 {FormatNumber(shown.Value)} {CurrencyLabel(shown.CurrencyId, result.ShownCurrencyName)}" : null;

    /// <summary>화폐 거래소 평균을 카오스로 바꿔 크게 썼을 때 아래 줄에 붙이는 원래 값.</summary>
    private static string ShownReferenceText(PriceCheckResult result) =>
        result.Shown is null ? string.Empty : $"{ReferencePrice(result.Reference!, result.ReferenceCurrencyName)} · ";

    private static string? ConvertedText(PriceCheckResult result) =>
        result.Converted is { } converted ? $"약 {FormatNumber(converted.Value)} {CurrencyLabel(converted.CurrencyId, result.ConvertedCurrencyName)}" : null;

    /// <summary>가격 옆에 얼마나 잘 팔리는지를 색과 글로 붙인다.</summary>
    private void ShowSpeed(SellSpeed speed, string text)
    {
        var (dot, back, line) = speed switch
        {
            SellSpeed.Fast => ("#FF4ADE80", "#FF10231A", "#FF1F5B3A"),
            SellSpeed.Normal => ("#FFFBBF24", "#FF2A2212", "#FF7A5B1C"),
            _ => ("#FFF87171", "#FF2C1616", "#FF7F2D2D"),
        };
        SpeedText.Text = text;
        SpeedDot.Fill = Brush(dot);
        SpeedBadge.Background = Brush(back);
        SpeedBadge.BorderBrush = Brush(line);
        SpeedBadge.Visibility = Visibility.Visible;
    }

    /// <summary>길게 풀어 쓴 이유는 접어 두고, 펼치면 다음 아이템에서도 펼친 채로 둔다.</summary>
    private void ShowReason(string reason)
    {
        ReasonText.Text = reason;
        ReasonToggle.Visibility = Visibility.Visible;
        ReasonText.Visibility = ReasonToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnReasonToggled(object sender, RoutedEventArgs e) =>
        ReasonText.Visibility = ReasonToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>추천 판매가를 그렇게 정한 이유 한 줄.</summary>
    internal static (string Speed, string Reason) SellReason(SellPrice sell)
    {
        var age = AgeText(sell.CheapestAge);
        return sell.Speed switch
        {
            SellSpeed.Fast => ("잘 팔림", "이 가격까지의 매물은 대부분 30분 안에 올라온 것입니다. 오래 남지 않고 팔린다는 뜻입니다."),
            SellSpeed.Normal => ("조금 걸림", $"가장 싼 매물과 같은 가격입니다. 싼 매물이 보통 {age}째 남아 있어 조금 기다려야 할 수 있습니다."),
            _ => ("잘 안 팔림", $"싼 매물도 보통 {age}째 남아 있어, 가장 싼 매물에 맞추거나 조금 낮췄습니다. 이 가격에도 안 팔릴 수 있습니다."),
        };
    }

    private static string AgeText(TimeSpan age) =>
        age.TotalHours < 1 ? $"{Math.Max(1, (int)age.TotalMinutes)}분"
        : age.TotalDays < 1 ? $"{(int)age.TotalHours}시간"
        : $"{(int)age.TotalDays}일";

    public void ShowError(string message)
    {
        searchTimer.Stop();
        UpdateAllowance();
        SearchButton.IsEnabled = plan is not null;
        SearchButton.Content = SearchLabel.Again;
        OpenSearchButton.IsEnabled = plan is not null;
        ShowUsedFilters();
        SetVerdict("검색하지 못했습니다", message, null, null, big: false);
    }

    private void ShowWarning(PriceCheckResult result)
    {
        string? warning = null;
        if (result.Total is > 0 and < 5)
        {
            warning = $"매물이 {result.Total}개뿐이라 시세가 정확하지 않을 수 있습니다.";
        }
        else if (plan is { Mode: PriceCheckMode.Search } current && current.Item.Rarity is ItemRarity.Rare or ItemRarity.Magic
                 && !current.Stats.Any(stat => stat.Enabled) && !current.Values.Exists(value => value.Enabled))
        {
            warning = "옵션 조건 없이 찾은 결과입니다. 이 아이템의 옵션 값어치는 반영되지 않았습니다.";
        }
        else if (plan is { Mode: PriceCheckMode.Search } unique && unique.Item.Rarity == ItemRarity.Unique && !unique.Stats.Any(stat => stat.Enabled))
        {
            warning = "고유 아이템은 이름으로만 찾았습니다. 옵션 수치가 좋거나 타락 옵션이 있으면 더 비쌀 수 있습니다.";
        }

        if (plan is { SwitchedToDps: true })
        {
            const string switched = "옵션으로 찾으니 내 것보다 약한 무기가 많이 나와서, 초당 물리 피해로 바꿔 찾았습니다.";
            warning = warning is null ? switched : $"{switched}\n{warning}";
        }

        if (plan is not null && LeftOutText(plan) is { } leftOut)
        {
            leftOut = LoginHint?.Invoke() is { } hint ? $"{leftOut} {hint}" : leftOut;
            warning = warning is null ? leftOut : $"{leftOut}\n{warning}";
        }

        VerdictWarning.Text = warning ?? string.Empty;
        VerdictWarning.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>거래소가 조건을 다 받지 않아 일부를 빼고 찾았으면, 추천 판매가에도 그렇게 적는다.</summary>
    internal static string SellLabel(PriceCheckPlan? plan) =>
        plan is { LeftOutConditions.Count: > 0 } ? "적어도 이 가격 (조건을 일부 빼고 찾음)"
        : plan is { LeftOut.Count: > 0 } ? $"추천 판매가 (옵션 {plan.Stats.Count}개 중 {plan.Stats.Count(stat => stat.Enabled)}개로 찾음)"
        : "추천 판매가";

    /// <summary>거래소가 받는 조건 수가 모자라 무엇을 빼고 찾았는지. 뺀 것이 없으면 null.</summary>
    internal static string? LeftOutText(PriceCheckPlan plan)
    {
        var names = plan.LeftOutConditions.Concat(plan.LeftOut.Select(stat => stat.Text)).ToList();
        return names.Count == 0 ? null
            : $"거래소가 한 번에 받는 조건 수를 줄여서 일부를 빼고 찾았습니다. 뺀 조건: {string.Join(", ", names)}."
                + (plan.Item.RawText.Length > 0 ? " 뺀 것이 좋은 옵션이면 더 비싸게 올려 보세요." : string.Empty)
                + " 다른 옵션으로 찾으려면 '검색 조건'에서 바꿔 체크하세요.";
    }

    /// <summary>찾는 동안 프로그램이 끈 조건을 체크 상자에 맞춘다. 그래야 실제로 찾은 조건이 보인다.</summary>
    private void ShowUsedFilters()
    {
        if (plan is null)
        {
            return;
        }

        foreach (var (filter, check, _) in statControls)
        {
            check.IsChecked = filter.Enabled;
        }

        foreach (var (filter, check, _) in valueControls)
        {
            check.IsChecked = filter.Enabled;
        }

        AllowOneMissingCheck.IsChecked = plan.AllowOneMissing;
        AllowOneMissingCheck.IsEnabled = !plan.MissingBlocked;
        UseItemLevelCheck.IsChecked = plan.UseItemLevel;
        UseWearLevelCheck.IsChecked = plan.UseWearLevel;
        UseSocketsCheck.IsChecked = plan.UseSockets;
        UpdateFilterHeader();
    }

    private void SetVerdict(string label, string value, string? detail, string? hint, bool big)
    {
        VerdictLabel.Text = label;
        VerdictValue.Text = value;
        VerdictValue.FontSize = big ? 22 : 15;
        VerdictValue.Foreground = big ? ValueBrush : PlainBrush;
        VerdictDetail.Text = detail ?? string.Empty;
        VerdictDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        VerdictHint.Text = hint ?? string.Empty;
        VerdictHint.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
        VerdictWarning.Visibility = Visibility.Collapsed;
        SpeedBadge.Visibility = Visibility.Collapsed;
        LoosenButton.Visibility = Visibility.Collapsed;
        ReasonToggle.Visibility = Visibility.Collapsed;
        ReasonText.Visibility = Visibility.Collapsed;
    }

    private void ShowReference(NinjaReference? reference, string? currencyName)
    {
        if (reference is null)
        {
            ReferenceText.Visibility = Visibility.Collapsed;
            return;
        }

        ReferenceText.Text = $"참고: poe.ninja 시세 {ReferencePrice(reference, currencyName)} ({FormatAgo(reference.FetchedAt)} 기준)";
        ReferenceText.Visibility = Visibility.Visible;
    }

    private void BuildFilters(PriceCheckPlan newPlan)
    {
        statControls.Clear();
        valueControls.Clear();
        StatRows.Children.Clear();
        var item = newPlan.Item;
        var isSearch = newPlan.Mode == PriceCheckMode.Search;
        FilterExpander.Visibility = isSearch ? Visibility.Visible : Visibility.Collapsed;
        FilterExpander.IsExpanded = false;
        if (!isSearch)
        {
            return;
        }

        FilterHelpText.Text = item.Rarity == ItemRarity.Unique
            ? "고유 아이템은 이름으로 찾습니다. 옵션 수치까지 비슷한 매물만 보려면 옵션을 체크하세요. 오른쪽 칸은 최솟값으로, 이 값 이상인 매물만 찾습니다."
            : "체크한 옵션이 붙은 매물만 찾습니다. 오른쪽 칸은 최솟값으로, 이 값 이상인 매물만 찾습니다(비우면 수치와 상관없이). 바꾼 뒤 '다시 검색'을 누르세요.";
        if (newPlan.StartChecks.Count > 0)
        {
            FilterHelpText.Text += " 바로 아래 체크는 마지막에 고른 대로 다음 아이템에도 쓰고, 옵션 체크는 아이템마다 새로 정합니다.";
        }

        AllowOneMissingCheck.IsChecked = newPlan.AllowOneMissing;
        AllowOneMissingCheck.IsEnabled = !newPlan.MissingBlocked;
        AllowOneMissingCheck.Visibility = newPlan.OffersOneMissing ? Visibility.Visible : Visibility.Collapsed;
        UseBaseTypeCheck.IsChecked = newPlan.UseBaseType;
        UseBaseTypeCheck.IsEnabled = newPlan.BaseType is not null && newPlan.Name is null;
        UseBaseTypeCheck.Content = newPlan.BaseType is { } baseType ? $"같은 베이스만 ({baseType})" : "같은 베이스만";
        UseItemLevelCheck.IsChecked = newPlan.UseItemLevel;
        UseItemLevelCheck.IsEnabled = newPlan.MinItemLevel is not null;
        UseSocketsCheck.IsChecked = newPlan.UseSockets;
        UseSocketsCheck.Content = $"홈 {newPlan.MinSockets}개 이상";
        UseSocketsCheck.Visibility = newPlan.MinSockets is null ? Visibility.Collapsed : Visibility.Visible;
        ExcludeCorruptedCheck.IsChecked = newPlan.ExcludeCorrupted;
        ExcludeCorruptedCheck.Visibility = newPlan.ExcludeCorrupted || newPlan.StartChecks.ContainsKey(SearchCheck.NoCorrupted) ? Visibility.Visible : Visibility.Collapsed;
        UseItemLevelCheck.Content = newPlan.MinItemLevel is { } level ? $"아이템 레벨 {level} 이상" : "아이템 레벨 이상";

        // 빌드 찾기에서 옵션만으로 찾을 때는 견줄 아이템이 없어서, 쓸 수 없는 칸을 감춘다.
        UseBaseTypeCheck.Visibility = item.RawText.Length > 0 || newPlan.BaseType is not null ? Visibility.Visible : Visibility.Collapsed;
        UseItemLevelCheck.Visibility = item.RawText.Length > 0 || newPlan.MinItemLevel is not null ? Visibility.Visible : Visibility.Collapsed;
        UseWearLevelCheck.Visibility = newPlan.WearLevelText is null ? Visibility.Collapsed : Visibility.Visible;
        UseWearLevelCheck.IsChecked = newPlan.UseWearLevel;
        UseWearLevelCheck.Content = $"착용 {newPlan.WearLevelText}";

        // 경로석 출현 확률이나 초당 물리 피해처럼 옵션이 아닌 수치. 옵션보다 값에 중요해서 위에 둔다.
        foreach (var filter in newPlan.Values)
        {
            var (check, min, label) = AddFilterRow(filter.Filter.Label, filter.Enabled, filter.Min);
            if (filter.Note is { } note)
            {
                label.Inlines.Add(new System.Windows.Documents.Run($"  ({note})") { Foreground = (Brush)FindResource("Muted") });
            }

            valueControls.Add((filter, check, min));
        }

        foreach (var filter in newPlan.Stats)
        {
            var (check, min, label) = AddFilterRow($"{KindLabel(filter.Kind)}{filter.Text}", filter.Enabled, filter.Min);
            if (filter.Match.RangeText is { } range)
            {
                // 이 옵션이 나올 수 있는 최소~최대 수치(고급 복사에서 읽음).
                label.Inlines.Add(new System.Windows.Documents.Run($"  ({range})")
                {
                    Foreground = (Brush)FindResource("Muted"),
                    ToolTip = "이 옵션이 나올 수 있는 최소~최대 수치",
                });
                min.ToolTip = $"최솟값: 이 값 이상인 매물만 찾습니다. 비우면 수치와 상관없이 찾습니다. 나올 수 있는 범위: {range}";
            }

            statControls.Add((filter, check, min));
        }

        filtersEdited = false;
        UpdateFilterHeader();

        if (newPlan.UnmatchedMods.Count > 0)
        {
            UnmatchedText.Text = "거래소 검색 조건으로 바꾸지 못한 옵션 (검색에 쓰지 않음): " + string.Join(" / ", newPlan.UnmatchedMods.Select(mod => mod.Text));
            UnmatchedText.Visibility = Visibility.Visible;
        }
        else
        {
            UnmatchedText.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>검색 조건 한 줄: 체크 상자와 최솟값 칸.</summary>
    private (CheckBox Check, TextBox Min, TextBlock Label) AddFilterRow(string text, bool enabled, double? value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        var min = new TextBox
        {
            Width = 56,
            Text = value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ToolTip = "최솟값: 이 값 이상인 매물만 찾습니다. 비우면 수치와 상관없이 찾습니다.",
            VerticalContentAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        DockPanel.SetDock(min, Dock.Right);
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
        label.Inlines.Add(new System.Windows.Documents.Run(text));
        var check = new CheckBox
        {
            IsChecked = enabled,
            Content = label,
            Margin = new Thickness(0, 0, 6, 0),
        };
        check.Click += OnFilterChanged;
        min.TextChanged += (_, _) => OnFilterChanged(min, new RoutedEventArgs());
        row.Children.Add(min);
        row.Children.Add(check);
        StatRows.Children.Add(row);
        return (check, min, label);
    }

    private void UpdateFilterHeader()
    {
        var checks = valueControls.Select(control => control.Check).Concat(statControls.Select(control => control.Check)).ToList();
        FilterHeaderText.Text = checks.Count == 0
            ? "검색 조건"
            : $"검색 조건 (옵션 {checks.Count}개 중 {checks.Count(check => check.IsChecked == true)}개 사용)";
        FilterSummaryText.Text = string.Join(", ", ChangedChecks().Concat(valueControls.Where(control => control.Check.IsChecked == true).Select(control => control.Filter.Text)
            .Concat(statControls.Where(control => control.Check.IsChecked == true).Select(control => control.Filter.Text))));
    }

    /// <summary>처음 값과 다른 체크. 지난번에 고른 것이 남아 값이 달라질 수 있으므로, 조건을 펼치지 않아도 보이게 맨 앞에 쓴다.</summary>
    private IEnumerable<string> ChangedChecks()
    {
        foreach (var (check, start) in plan?.StartChecks ?? new Dictionary<SearchCheck, bool>())
        {
            var (box, off) = CheckBoxOf(check);
            var on = box.IsChecked == true;
            if (on != start)
            {
                yield return on ? (string)box.Content : off;
            }
        }
    }

    /// <summary>체크 상자와, 꺼졌을 때 제목 옆에 쓸 말.</summary>
    private (CheckBox Box, string Off) CheckBoxOf(SearchCheck check) => check switch
    {
        SearchCheck.OneMissing => (AllowOneMissingCheck, "옵션 모두 맞게"),
        SearchCheck.SameBase => (UseBaseTypeCheck, "다른 베이스도"),
        SearchCheck.ItemLevel => (UseItemLevelCheck, "아이템 레벨 상관없이"),
        SearchCheck.Sockets => (UseSocketsCheck, "홈 수 상관없이"),
        _ => (ExcludeCorruptedCheck, "타락한 것도"),
    };

    /// <summary>
    /// 맨 위의 체크를 직접 눌렀을 때. "옵션 하나 빼고 다시 찾기" 버튼은 그 아이템에만 쓰는 것이라 여기로 오지 않고, 기억하지도 않는다.
    /// </summary>
    private void OnCheckClick(object sender, RoutedEventArgs e)
    {
        OnFilterChanged(sender, e);
        if (plan is null)
        {
            return;
        }

        foreach (var check in plan.StartChecks.Keys.Where(check => CheckBoxOf(check).Box == sender))
        {
            CheckChosen?.Invoke(plan, check, CheckBoxOf(check).Box.IsChecked == true);
        }
    }

    /// <summary>검색 조건을 바꾸면 바로 표시하고, 버튼을 "바뀐 조건으로 다시 검색"으로 바꾼다.</summary>
    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (plan is null)
        {
            return;
        }

        filtersEdited = true;
        UpdateFilterHeader();
        if (SearchButton.IsEnabled)
        {
            SearchButton.Content = SearchLabel.Changed;
        }
    }

    /// <summary>매물 목록 위에서 굴려도 창 전체가 스크롤되게 한다.</summary>
    private void OnListMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        BodyScroll.ScrollToVerticalOffset(BodyScroll.VerticalOffset - e.Delta / 3.0);
    }

    private void ApplyEdits()
    {
        if (plan is null)
        {
            return;
        }

        plan.AllowOneMissing = AllowOneMissingCheck.IsChecked == true;
        plan.UseBaseType = UseBaseTypeCheck.IsChecked == true;
        plan.UseItemLevel = UseItemLevelCheck.IsChecked == true;
        plan.UseWearLevel = UseWearLevelCheck.IsChecked == true;
        plan.UseSockets = UseSocketsCheck.IsChecked == true;
        plan.ExcludeCorrupted = ExcludeCorruptedCheck.IsChecked == true;
        if (filtersEdited)
        {
            // 사용자가 고른 조건 그대로 찾는다. 프로그램이 초당 물리 피해로 바꿔 다시 찾지 않는다.
            plan.Edited = true;
        }

        foreach (var (filter, check, min) in valueControls)
        {
            var wanted = check.IsChecked == true;
            if (wanted != filter.Enabled)
            {
                filter.Picked = wanted;
            }

            filter.Enabled = wanted;
            filter.Min = double.TryParse(min.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
        }

        foreach (var (filter, check, min) in statControls)
        {
            var wanted = check.IsChecked == true;
            if (wanted != filter.Enabled)
            {
                filter.Picked = wanted;
            }

            filter.Enabled = wanted;
            filter.Min = double.TryParse(min.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
        }
    }

    /// <summary>"옵션 하나 빼고 다시 찾기". 검색 조건의 체크 상자를 켜고 한 번 찾는다.</summary>
    private async void OnLoosenClick(object sender, RoutedEventArgs e)
    {
        AllowOneMissingCheck.IsChecked = true;
        OnFilterChanged(sender, e);
        await SearchAsync();
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e) => await SearchAsync();

    private async Task SearchAsync()
    {
        if (plan is null || SearchRequested is null || !SearchButton.IsEnabled)
        {
            return;
        }

        ApplyEdits();
        var useCache = !showingResult || filtersEdited;
        filtersEdited = false;
        await SearchRequested(plan, useCache);
    }

    private void OnOpenSearchClick(object sender, RoutedEventArgs e)
    {
        if (plan is not null)
        {
            ApplyEdits();
            OpenSearchRequested?.Invoke(plan);
        }
    }

    private void OnOpenTradeClick(object sender, RoutedEventArgs e)
    {
        if (tradePage is not null)
        {
            Process.Start(new ProcessStartInfo(tradePage.ToString()) { UseShellExecute = true });
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnCurrencyTableClick(object sender, RoutedEventArgs e) => CurrencyTableRequested?.Invoke();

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
        var parts = new List<string> { item.RawText.Length == 0 && item.Rarity == ItemRarity.Unknown ? "일반, 마법, 희귀 모두" : RarityLabel(item.Rarity) };
        if (item.ItemClass is not null)
        {
            parts.Add(item.ItemClass);
        }

        if (plan.WearLevelText is { } wearLevel) parts.Add($"착용 {wearLevel}");
        if (item.ItemLevel is { } level) parts.Add($"아이템 레벨 {level}");
        if (plan.MinSockets is { } sockets && item.Sockets is not null) parts.Add($"홈 {sockets}개(특출난)");
        if (item.Corrupted) parts.Add("타락");
        if (item.Unidentified) parts.Add("미확인");
        return string.Join(" · ", parts);
    }

    private static string RarityLabel(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Unique => "고유",
        ItemRarity.Rare => "희귀",
        ItemRarity.Magic => "마법",
        ItemRarity.Normal => "일반",
        ItemRarity.Currency => "화폐",
        ItemRarity.Gem => "젬",
        ItemRarity.DivinationCard => "점술 카드",
        _ => "아이템",
    };

    private static Brush RarityBrush(ItemRarity rarity) => rarity switch
    {
        // POE 아이템 이름 색 (Sidekick과 같은 값). 고유는 어두운 바탕에서 읽히도록 조금 밝게 썼다.
        ItemRarity.Unique => Brush("#FFC8752F"),
        ItemRarity.Rare => Brush("#FFFFFF77"),
        ItemRarity.Magic => Brush("#FF8888FF"),
        ItemRarity.Gem => Brush("#FF1BA29B"),
        ItemRarity.Currency or ItemRarity.DivinationCard => Brush("#FFAA9E82"),
        _ => PlainBrush,
    };

    internal static string StatusLabel(string status) => status switch
    {
        ListingStatus.Securable => "즉시 구입",
        ListingStatus.Online => "직접 거래",
        _ => "오프라인까지 포함한",
    };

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

    private static Brush Brush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    internal static string FormatNumber(double value) =>
        value >= 100 ? value.ToString("N0", CultureInfo.InvariantCulture)
        : value >= 1 ? value.ToString("0.#", CultureInfo.InvariantCulture)
        : value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string PriceText(PriceListing listing, PriceCheckMode mode) =>
        mode == PriceCheckMode.Exchange && listing.ItemAmount is { } itemAmount && itemAmount != 1
            ? $"{FormatNumber(listing.UnitPrice)} {CurrencyLabel(listing.CurrencyId, listing.CurrencyName)} (묶음 {FormatNumber(listing.Amount)}:{FormatNumber(itemAmount)})"
            : $"{FormatNumber(listing.UnitPrice)} {CurrencyLabel(listing.CurrencyId, listing.CurrencyName)}";

    internal static string FormatAgo(DateTimeOffset at)
    {
        var age = DateTimeOffset.UtcNow - at;
        return age.TotalMinutes < 1 ? "방금"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}분 전"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}시간 전"
            : $"{(int)age.TotalDays}일 전";
    }

    /// <summary>결과 목록 한 줄.</summary>
    public sealed class ResultRow(PriceListing listing, PriceCheckMode mode, string status, bool recommended = false) : INotifyPropertyChanged
    {
        private bool isPinned;

        public event PropertyChangedEventHandler? PropertyChanged;

        public PriceListing Listing => listing;

        public string Price { get; } = PriceText(listing, mode);

        /// <summary>
        /// 추천 판매가인 줄이면 그 표시, 아니면 판매자의 접속 상태. 즉시 구입 매물은 판매자가 오프라인이어도 바로 살 수 있으므로
        /// 접속 상태를 보이지 않는다.
        /// </summary>
        public string Note { get; } = recommended ? "추천 판매가"
            : status == ListingStatus.Securable ? string.Empty
            : listing.IsAfk ? "자리 비움"
            : listing.IsOnline ? "접속 중"
            : "접속 안 함";

        public string Age { get; } = listing.Indexed is { } indexed ? FormatAgo(indexed) : "-";

        /// <summary>추천 판매가와 같은 가격인지.</summary>
        public bool Recommended { get; } = recommended;

        /// <summary>이 매물의 정보를 고정해 두었는지.</summary>
        public bool IsPinned
        {
            get => isPinned;
            set
            {
                if (isPinned != value)
                {
                    isPinned = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPinned)));
                }
            }
        }
    }
}

/// <summary>방금 본 아이템 하나와 그때 결과.</summary>
public sealed record RecentCheck(PriceCheckPlan Plan, PriceCheckResult Result, DateTimeOffset At)
{
    public string Name => Plan.Item.DisplayName;
    public ItemRarity Rarity => Plan.Item.Rarity;
}
