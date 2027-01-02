using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 거래소 검색 창. 게임에서 복사하지 않고 이름이나 종류로 매물을 찾는다. 처음에는 가장 싼 순서로 보여 준다.
/// </summary>
public partial class SearchWindow : Window
{
    private const string StartHint =
        "사고 싶은 아이템의 이름이나 종류를 적으세요.\n\n"
        + "장비와 고유 아이템: 즉시 구입과 직접 거래 매물을 함께 찾습니다.\n"
        + "화폐, 룬, 에센스 등: 묶음 판매 매물과 게임 안 화폐 거래소의 최근 평균을 한 목록에 모읍니다.\n"
        + "경로석: 여기에 즉시 구입 매물까지 더합니다.\n\n"
        + "'반지'처럼 종류로 찾을 때는 옵션 조건과 필터를 함께 넣어 보세요. 이름을 비우고 필터만으로 찾을 수도 있습니다.";

    private readonly DispatcherTimer waitTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>조건 여러 개를 잇달아 고를 때마다 검색하지 않도록 잠깐 모았다가 한 번만 찾는다.</summary>
    private readonly DispatcherTimer conditionTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly DispatcherTimer allowanceTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ObservableCollection<ListingRow> listings = [];
    private ItemSearchService? service;
    private ItemSearchIndex? index;

    /// <summary>열려 있는 옵션 목록에서 마지막에 고른 옵션. 다 고르면 그 수치 칸으로 간다.</summary>
    private string? lastPicked;

    /// <summary>지금 글로 찾은 목록에서 고르거나 뺀 것이 있는지.</summary>
    private bool statsTouched;
    private string server = string.Empty;
    private string league = string.Empty;
    private SearchTarget? target;
    private ItemSearchResult? result;
    private CancellationTokenSource? running;
    private DateTime searchStarted;
    private RequestWait waiting = new();
    private bool loadingMore;

    /// <summary>거래소에 묻기 전에 보여 준 시세표 값. 그것이 화면에 없으면 null.</summary>
    private (SearchTarget Target, InstantPrice Price)? shownReference;

    /// <summary>구매 추천에 쓸 매물을 받는 중이면 그것을 멈추는 손잡이.</summary>
    private CancellationTokenSource? picking;

    /// <summary>시세 창에서 넘겨받았지만 아이템 목록이 아직 없어 보여 주지 못한 것.</summary>
    private (PriceCheckPlan Plan, EarlierSearch? Earlier)? handed;

    /// <summary>옵션 조건과 장비 수치 필터가 함께 쓰는 정렬 순서.</summary>
    private readonly SortOrder sorts = new();

    /// <summary>코드가 이름 칸을 채우는 동안에는 자동 완성을 띄우지 않는다.</summary>
    private bool settingText;

    /// <summary>두 타락 칸을 같은 값으로 맞추는 중인지.</summary>
    private bool pairing;

    /// <summary>조건이 많아 거절당했을 때 거래소 로그인을 권하는 말. 권할 것이 없으면 null을 준다.</summary>
    public Func<string?>? LoginHint { get; init; }

    /// <summary>즐겨찾기한 매물. 없으면 즐겨찾기 버튼을 보이지 않는다.</summary>
    public FavoriteListings? Favorites { get; init; }

    /// <summary>즐겨찾기한 매물이 아직 있는지 확인하는 중이면 그것을 멈추는 손잡이.</summary>
    private CancellationTokenSource? checking;

    public SearchWindow()
    {
        InitializeComponent();
        ListingList.ItemsSource = listings;
        CategoryCombo.Items.Add(new ComboBoxItem { Content = "모두", IsSelected = true });
        foreach (var kind in ItemKinds.All)
        {
            CategoryCombo.Items.Add(new ComboBoxItem { Content = kind.Korean, Tag = kind.Id });
        }

        StatGroups.Order = sorts;
        FilterSorts.Use(sorts);
        StatGroups.Edited += OnFiltersEdited;
        StatGroups.SortsChanged += OnStatSortsChanged;
        FilterSorts.SortsChanged += OnStatSortsChanged;
        StatGroups.Submitted += () => _ = SearchAsync();
        FilterPanel.Edited += OnFiltersEdited;
        FilterPanel.Submitted += () => _ = SearchAsync();
        // 창이 낮으면 필터가 결과를 모두 가리지 않게 줄인다.
        SizeChanged += (_, _) =>
        {
            FilterScroll.MaxHeight = Math.Max(110, ActualHeight - 430);
            StatScroll.MaxHeight = Math.Max(90, ActualHeight - 560);
        };
        PickPanel.CloseRequested += ClosePicks;
        PickPanel.BuyOnWeb += OpenListing;
        PickPanel.ShowInList += ShowInList;
        FavoriteList.CloseRequested += CloseFavorites;
        FavoriteList.BuyOnWeb += OpenListing;
        FavoriteList.CheckRequested += () => _ = CheckFavoritesAsync();
        FavoriteList.RemoveGoneRequested += RemoveGoneFavorites;
        FavoriteList.Toggled += OnFavoriteToggled;
        UpdateFilterHeader();
        EmptyText.Text = StartHint;
        FooterText.Text = "Esc로 닫기 · Grinding Gear Games, 카카오게임즈와 관련 없는 비공식 도구입니다.";
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                HandleEscape();
            }
        };
        Loaded += (_, _) => NameBox.Focus();
        Activated += (_, _) => NameBox.Focus();
        // 자동 완성 목록은 창과 따로 뜨므로, 창을 옮기거나 다른 창으로 가면 닫는다.
        LocationChanged += (_, _) => ClosePopups();
        Deactivated += (_, _) => ClosePopups();
        // 최근 검색 목록은 바깥을 누르면 닫는다.
        PreviewMouseDown += (_, _) =>
        {
            if (!RecentButton.IsMouseOver && !RecentPopup.Child.IsMouseOver)
            {
                RecentPopup.IsOpen = false;
            }

            // 옵션 목록은 골라도 열려 있으므로, 바깥 어디를 눌러도 닫히게 한다.
            if (!StatBox.IsMouseOver && !StatPopup.Child.IsMouseOver)
            {
                CloseStats();
            }
        };
        IsVisibleChanged += (_, _) => OnShownOrHidden();
        Closed += (_, _) =>
        {
            waitTimer.Stop();
            conditionTimer.Stop();
            allowanceTimer.Stop();
            running?.Cancel();
            picking?.Cancel();
            checking?.Cancel();
        };
        waitTimer.Tick += (_, _) => EmptyText.Text = SearchingText();
        conditionTimer.Tick += (_, _) => _ = SearchAsync(reuse: true);
        allowanceTimer.Tick += (_, _) => UpdateAllowance();
    }

    /// <summary>찾은 결과를 보여 줬을 때. 검색과 매물을 받은 때를 최근 검색에 남긴다.</summary>
    public event Action<ItemSearchQuery, DateTimeOffset>? Searched;

    /// <summary>닫으면 숨기기만 한다. 그래야 다시 열었을 때 적어 둔 조건과 매물, 보던 자리가 그대로 있다. 프로그램을 끌 때는 취소를 무시하고 닫힌다.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = true;
        Hide();
    }

    private void OnShownOrHidden()
    {
        if (!IsVisible)
        {
            allowanceTimer.Stop();
            ClosePopups();
            CloseFavorites();
            return;
        }

        allowanceTimer.Start();
        UpdateAllowance();
        // 숨겨 둔 동안 시간이 흘렀으므로 "3분 전" 같은 글을 고친다.
        if (result is { } shown && ResultHeader.Visibility == Visibility.Visible)
        {
            ShowAge(shown);
        }

        foreach (var row in listings)
        {
            row.RefreshAge();
        }

        ShowReferenceDetail();
        // 다른 것을 찾으려면 바로 새 이름을 적을 수 있게 한다.
        NameBox.SelectAll();
    }

    /// <summary>서버나 리그가 바뀌었을 때도 부른다. 그때는 이전 결과를 지우고, 그대로면 보던 화면을 둔다.</summary>
    public async Task UseAsync(ItemSearchService newService, string marketText, string leagueName)
    {
        if (index is not null && server == marketText && league == leagueName)
        {
            await KeepAsync(newService);
            return;
        }

        running?.Cancel();
        ClosePicks();
        CloseFavorites();
        waitTimer.Stop();
        conditionTimer.Stop();
        service = newService;
        server = marketText;
        league = leagueName;
        index = null;
        target = null;
        result = null;
        ServerText.Text = $"{marketText} · {leagueName}";
        ShowFavoriteCount();
        SearchButton.IsEnabled = false;
        SearchButton.Content = "검색";
        ShowMessage("거래소의 아이템 목록을 받는 중입니다...");
        try
        {
            var created = await newService.CreateIndexAsync();
            if (service != newService)
            {
                return;
            }

            index = created;
            SearchButton.IsEnabled = true;
            ShowMessage(StartHint);
            if (handed is { } waitingPlan)
            {
                ShowPlan(waitingPlan.Plan, waitingPlan.Earlier);
            }
            else if (NameBox.Text.Length > 0 && NameBox.IsKeyboardFocused)
            {
                SuggestNames();
            }
            else
            {
                ShowLastSearch(newService);
            }

            // 환율과 함께 화폐의 영어 이름도 받으므로, 받은 뒤에 목록을 한 번 더 만든다.
            await newService.WarmUpAsync();
            var named = await newService.CreateIndexAsync();
            if (service == newService)
            {
                index = named;
            }
        }
        catch (TradeApiException ex) when (service == newService)
        {
            ShowMessage($"거래소의 아이템 목록을 받지 못했습니다. 창을 닫았다가 다시 열어 주세요.\n{ex.Message}");
        }
    }

    /// <summary>프로그램을 켜고 처음 열면 마지막으로 보던 검색을 남겨 둔 매물로 다시 보여 준다. 매물이 남아 있지 않으면 거래소에 묻지 않고 처음 안내를 둔다.</summary>
    private void ShowLastSearch(ItemSearchService current)
    {
        var blank = NameBox.Text.Length == 0 && StatGroups.Count == 0 && FilterPanel.Summaries().Count == 0;
        if (blank && RecentList.Items.Count > 0 && RecentList.Items[0] is RecentRow last && current.CanReuse(last.Search.Query, league))
        {
            Restore(last.Search);
            NameBox.SelectAll();
        }
    }

    /// <summary>보던 화면은 두고 아이템 목록과 환율만 새로 읽는다.</summary>
    private async Task KeepAsync(ItemSearchService newService)
    {
        var replaced = service != newService;
        service = newService;
        if (replaced && running is not null)
        {
            // 설정을 저장하면 찾던 연결이 끊기므로 새 연결로 다시 찾는다.
            _ = SearchAsync(reuse: true);
        }

        try
        {
            await newService.WarmUpAsync();
            var renewed = await newService.CreateIndexAsync();
            if (service == newService)
            {
                index = renewed;
            }
        }
        catch (TradeApiException ex)
        {
            Log.Write($"[거래소 검색] 아이템 목록을 새로 읽지 못해 있던 것을 씁니다: {ex.Message}");
        }
    }

    /// <summary>시세 창에서 보던 아이템과 조건으로 모두 바꾸고 바로 매물을 보여 준다.</summary>
    /// <param name="earlier">같은 조건으로 방금 찾은 거래소의 답. 있으면 다시 검색하지 않는다.</param>
    public void ShowPlan(PriceCheckPlan plan, EarlierSearch? earlier)
    {
        if (index is not { } names)
        {
            handed = (plan, earlier);
            return;
        }

        handed = null;
        StopSearch();
        Fill(PlanSearch.From(plan, names), condition => names.FindStat(condition.StatId)
            ?? plan.Stats.SelectMany(stat => stat.Others.Prepend(stat.Match.Stat)).First(stat => stat.Is(condition.StatId)));
        _ = SearchAsync(reuse: true, earlier);
    }

    /// <summary>화면의 이름과 조건을 모두 이 검색의 것으로 바꾼다.</summary>
    private void Fill(ItemSearchQuery query, Func<StatCondition, StatDefinition> find)
    {
        if (query.Target.Kind == SearchTargetKind.Any)
        {
            settingText = true;
            NameBox.Clear();
            settingText = false;
            target = null;
        }
        else
        {
            SetName(query.Target);
        }

        SearchFields.Select(MethodCombo, query.Method.ToString());
        SearchFields.Select(SortCombo, query.Sort.ToString());
        SearchFields.Select(SortScopeCombo, query.StatSorts.Count > 0 && !query.SortsFrontOnly ? "all" : "front");
        SearchFields.Select(CategoryCombo, query.Category);
        SearchFields.Select(RarityCombo, query.Rarity);
        SearchFields.Write(LevelBox, query.MinLevel);
        SearchFields.Write(MaxLevelBox, query.MaxLevel);
        SearchFields.Write(QuantityBox, query.Quantity > 1 ? query.Quantity : null);
        StatGroups.Fill(query.StatGroups, find);
        FilterPanel.Fill(query.Filters);
        // 필터를 채우면 타락 칸도 비워지므로 그 뒤에 고른다.
        SearchFields.Select(CorruptedCombo, query.Corrupted is { } corrupted ? (corrupted ? "true" : "false") : string.Empty);
        // 조건에 없는 옵션의 정렬은 건너뛴다.
        sorts.Fill(query.StatSorts.Select(sort => (Key: sort.Filter ?? StatGroups.SortKey(sort.Id), Sort: sort)).Where(entry => entry.Key is not null).Select(entry => (entry.Key!, entry.Sort)));
        UpdateConditions();
    }

    // ---- 최근 검색 ----

    /// <summary>최근 검색 목록을 바꾼다.</summary>
    public void UseRecent(IReadOnlyList<RecentSearch> searches)
    {
        RecentList.ItemsSource = searches.Select(search => new RecentRow(search)).ToList();
        RecentEmpty.Visibility = searches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        var open = !RecentPopup.IsOpen;
        ClosePopups();
        if (open)
        {
            // "3분 전"을 지금에 맞게 고친다.
            RecentList.Items.Refresh();
            RecentPopup.IsOpen = true;
        }
    }

    private void OnRecentPicked(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder<RecentRow>(e) is { } picked)
        {
            Restore(picked.Search);
        }
    }

    /// <summary>찾았던 조건을 모두 채우고 그때 받은 매물을 보여 준다. 남아 있지 않으면 새로 찾는다.</summary>
    private void Restore(RecentSearch search)
    {
        if (index is not { } names)
        {
            return;
        }

        ClosePopups();
        StopSearch();
        var query = search.Query;
        Fill(query with { Target = names.FindTarget(query.Target.Kind, query.Target.Value) ?? query.Target },
            condition => names.FindStat(condition.StatId) ?? condition.Stat ?? new StatDefinition(condition.StatId, condition.StatId.Split('.')[0], condition.StatId));
        _ = SearchAsync(reuse: true);
    }

    /// <summary>창을 닫아도 조건이 남으므로, 한 번에 비우고 처음부터 찾을 수 있게 한다.</summary>
    private void OnNewSearchClick(object sender, RoutedEventArgs e)
    {
        ClosePopups();
        StopSearch();
        Fill(new ItemSearchQuery(SearchTarget.Anything), _ => throw new InvalidOperationException());
        StatBox.Clear();
        FilterExpander.IsExpanded = false;
        SearchButton.Content = "검색";
        listings.Clear();
        if (index is not null)
        {
            ShowMessage(StartHint);
        }

        NameBox.Focus();
    }

    /// <summary>Esc: 구매 추천이나 자동 완성이 떠 있으면 그것만 닫고, 아니면 창을 닫는다.</summary>
    public void HandleEscape()
    {
        if (PickPanel.IsOpen)
        {
            ClosePicks();
            return;
        }

        if (FavoriteList.IsOpen)
        {
            CloseFavorites();
            return;
        }

        if (StatPopup.IsOpen)
        {
            FinishStats();
        }
        else if (NamePopup.IsOpen || RecentPopup.IsOpen)
        {
            ClosePopups();
        }
        else
        {
            Close();
        }
    }

    /// <summary>Enter를 눌렀을 때. 시세 창이 Enter를 전역 단축키로 잡고 있으면 그쪽에서 부른다.</summary>
    public void HandleEnter()
    {
        // 추천이나 즐겨찾기에 가려진 검색 칸에서 새로 찾지 않는다.
        if (PickPanel.IsOpen || FavoriteList.IsOpen)
        {
            return;
        }

        if (StatPopup.IsOpen)
        {
            // 이미 고른 줄에서 한 번 더 누르면 다 고른 것이다. 빼지 않아야 Enter를 거듭 눌러도 고른 것이 사라지지 않는다.
            if (StatList.SelectedItem is StatSuggestion { IsPicked: false } suggestion)
            {
                ToggleStat(suggestion);
                return;
            }

            if (StatList.SelectedItem is StatSuggestion picked)
            {
                lastPicked = picked.Stat.Id;
                statsTouched = true;
            }

            FinishStats();
        }
        else if (NamePopup.IsOpen && NameList.SelectedItem is SearchTarget name)
        {
            PickName(name);
        }
        else
        {
            _ = SearchAsync();
        }
    }

    private void ClosePopups()
    {
        NamePopup.IsOpen = false;
        CloseStats();
        RecentPopup.IsOpen = false;
    }

    // ---- 이름 ----

    private void OnNameChanged(object sender, TextChangedEventArgs e)
    {
        NamePlaceholder.Visibility = NameBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (settingText)
        {
            return;
        }

        target = null;
        UpdateConditions();
        SuggestNames();
    }

    private void SuggestNames()
    {
        var found = index?.Find(NameBox.Text) ?? [];
        NameList.ItemsSource = found;
        NameList.SelectedIndex = -1;
        NamePopup.IsOpen = found.Count > 0;
    }

    private void OnNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            HandleEnter();
        }
        else if (e.Key is Key.Down or Key.Up)
        {
            e.Handled = true;
            Move(NameList, NamePopup, e.Key == Key.Down ? 1 : -1);
        }
    }

    private void OnNameLostFocus(object sender, KeyboardFocusChangedEventArgs e) => NamePopup.IsOpen = false;

    private void OnNamePicked(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder<SearchTarget>(e) is { } picked)
        {
            PickName(picked);
        }
    }

    private void PickName(SearchTarget picked)
    {
        SetName(picked);
        _ = ShowPickedAsync(picked);
    }

    /// <summary>
    /// 목록에서 고른 것이 시세표에 있으면 그 값을 먼저 보여 준다. 값만 궁금할 때 거래소 검색 횟수를 쓰지 않으려는 것이다.
    /// 시세표에 없거나, 조건을 걸었거나, 방금 찾은 매물이 있으면 바로 매물을 보여 준다.
    /// </summary>
    private async Task ShowPickedAsync(SearchTarget picked)
    {
        if (service is not { } current || BuildQuery(picked) is not { } query)
        {
            return;
        }

        var instant = query.IsPlain && !current.CanReuse(query, league, fresh: true) ? await current.GetReferenceAsync(picked) : null;
        if (target != picked || service != current)
        {
            return;
        }

        if (instant?.Reference is not { } reference)
        {
            await SearchAsync(reuse: true);
            return;
        }

        StopSearch();
        ShowMessage(string.Empty);
        ReferenceTitle.Text = $"{picked.Text} · poe.ninja 시세";
        ReferenceValue.Text = PriceWindow.ReferencePrice(reference, instant.ReferenceCurrencyName);
        shownReference = (picked, instant);
        ShowReferenceDetail();
        ReferenceCard.Visibility = Visibility.Visible;
        Searched?.Invoke(query, DateTimeOffset.UtcNow);
    }

    private void ShowReferenceDetail()
    {
        if (shownReference is ({ } shown, { Reference: { } reference }))
        {
            ReferenceDetail.Text = $"{PriceWindow.FormatAgo(reference.FetchedAt)} 받은 시세입니다. 거래소 검색 횟수는 쓰지 않았습니다."
                + (shown.Kind == SearchTargetKind.Unique ? "\n옵션 수치에 따라 실제 매물 값은 꽤 다를 수 있습니다." : string.Empty);
        }
    }

    private void StopSearch()
    {
        ClosePicks();
        CloseFavorites();
        running?.Cancel();
        running = null;
        waitTimer.Stop();
        conditionTimer.Stop();
        result = null;
        SearchButton.Content = "검색";
    }

    private void SetName(SearchTarget picked)
    {
        settingText = true;
        NameBox.Text = picked.Text;
        NameBox.CaretIndex = NameBox.Text.Length;
        settingText = false;
        target = picked;
        NamePopup.IsOpen = false;
        UpdateConditions();
    }

    /// <summary>찾는 대상에 뜻이 없는 조건은 숨긴다. 예: 화폐에는 희귀도와 옵션이 없다.</summary>
    private void UpdateConditions()
    {
        var current = target;
        RarityPanel.Visibility = Show(current?.HasRarity ?? true);
        CategoryPanel.Visibility = Show(current?.CanNarrowCategory ?? true);
        CorruptedPanel.Visibility = Show(current?.CanBeCorrupted ?? true);
        StatPanel.Visibility = Show(current?.HasMods ?? true);
        LevelPanel.Visibility = Show(current is null || current.HasMods || current.IsGem);
        LevelLabel.Text = current?.IsGem == true ? "젬 레벨" : "아이템 레벨";
        QuantityPanel.Visibility = Show(current?.Kind == SearchTargetKind.Exchange);
        FilterArea.Visibility = Show(current?.HasFilters ?? true);
        var category = CategoryPanel.Visibility == Visibility.Visible ? SearchFields.Tag(CategoryCombo) : current?.Category;
        FilterPanel.UseCategory(category);
        sorts.Use(current, category);
        FilterSorts.Show(FilterPanel.Sortable);
        ShowSortScope();
        UpdateFilterHeader();

        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- 옵션 ----

    private void OnStatTextChanged(object sender, TextChangedEventArgs e)
    {
        StatPlaceholder.Visibility = StatBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        // 새로 적기 시작했으면, 목록이 닫혀도 적던 글을 지우지 않는다. 한글은 "ㅅ"처럼 맞는 옵션이 없는 글자를 거쳐 가며 닫힌다.
        statsTouched = false;
        lastPicked = null;
        var found = index?.FindStats(StatBox.Text) ?? [];
        StatList.ItemsSource = found.Select(stat => new StatSuggestion(stat)).ToList();
        StatList.SelectedIndex = found.Count > 0 ? 0 : -1;
        MarkPickedStats();
        StatPopup.IsOpen = found.Count > 0;
    }

    private void OnStatKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            HandleEnter();
        }
        else if (e.Key is Key.Down or Key.Up)
        {
            e.Handled = true;
            Move(StatList, StatPopup, e.Key == Key.Down ? 1 : -1);
        }
    }

    private void OnStatLostFocus(object sender, KeyboardFocusChangedEventArgs e) => CloseStats();

    private void OnStatPicked(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder<StatSuggestion>(e) is { } picked)
        {
            StatList.SelectedItem = picked;
            ToggleStat(picked);
        }
    }

    /// <summary>옵션을 조건에 넣거나 뺀다. 이어서 더 고를 수 있게 목록은 열어 두고 포커스도 글 칸에 둔다.</summary>
    private void ToggleStat(StatSuggestion picked)
    {
        if (picked.IsPicked)
        {
            StatGroups.RemoveFromActive(picked.Stat.Id);
            if (lastPicked == picked.Stat.Id)
            {
                lastPicked = null;
            }
        }
        else
        {
            StatGroups.AddStat(picked.Stat, picked.Label, picked.Text, focus: false);
            lastPicked = picked.Stat.Id;
        }

        statsTouched = true;
        // 다른 옵션을 이어서 찾을 때 지우지 않고 바로 적을 수 있게 한다.
        StatBox.SelectAll();
    }

    private void OnStatDoneClick(object sender, RoutedEventArgs e) => FinishStats();

    /// <summary>다 골랐으니 목록을 닫고, 마지막에 고른 옵션의 수치를 적을 수 있게 한다.</summary>
    private void FinishStats()
    {
        var last = lastPicked;
        CloseStats();
        if (last is not null)
        {
            StatGroups.FocusStat(last);
        }
    }

    /// <summary>옵션 목록을 닫는다. 고른 것이 있으면 적은 글을 지워 다음 옵션을 찾을 수 있게 하고, 없으면 남겨 둔다.</summary>
    private void CloseStats()
    {
        StatPopup.IsOpen = false;
        if (statsTouched)
        {
            StatBox.Clear();
        }
    }

    /// <summary>지금 옵션이 들어가는 묶음에 이미 있는 옵션을 목록에 표시한다.</summary>
    private void MarkPickedStats()
    {
        var picked = 0;
        foreach (var suggestion in StatList.Items.OfType<StatSuggestion>())
        {
            suggestion.IsPicked = StatGroups.IsInActive(suggestion.Stat.Id);
            picked += suggestion.IsPicked ? 1 : 0;
        }

        StatPickText.Text = picked == 0 ? "여러 개를 이어서 고를 수 있습니다." : $"이 목록에서 {picked}개 고름 · 다시 누르면 뺍니다.";
    }

    private void OnAddGroupClick(object sender, RoutedEventArgs e)
    {
        StatGroups.AddGroup();
        StatScroll.ScrollToEnd();
        StatBox.Focus();
    }

    // ---- 필터 ----

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        UpdateConditions();
        MarkEdited();
    }

    private void OnFiltersEdited()
    {
        // 필터 안에서 고른 타락 조건을 위쪽 칸에도 옮긴다. 다른 필터처럼 바로 찾지는 않는다.
        if (!pairing)
        {
            pairing = true;
            SearchFields.Select(CorruptedCombo, FilterPanel.Option(TradeFilters.Corrupted) ?? string.Empty);
            pairing = false;
        }

        FilterSorts.Show(FilterPanel.Sortable);
        ShowSortScope();
        MarkPickedMods();
        MarkPickedStats();
        UpdateFilterHeader();
        MarkEdited();
    }

    /// <summary>필터를 펴면 처음 안내를 다 보여 줄 자리가 없어서 숨긴다.</summary>
    private void OnFilterToggled(object sender, RoutedEventArgs e)
    {
        if (EmptyText.Text == StartHint)
        {
            EmptyText.Visibility = FilterExpander.IsExpanded ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        sorts.Fill([]);
        FilterPanel.Clear();
        StatGroups.Clear();
    }

    /// <summary>필터를 접어 두어도 무엇이 걸려 있는지 보이게 한다.</summary>
    private void UpdateFilterHeader()
    {
        var active = FilterPanel.Summaries();
        FilterHeader.Text = active.Count == 0 ? "필터 더 보기 (가격, 장비 수치, 요구치, 판매자, 상태)" : $"필터 {active.Count}개: {string.Join(" · ", active)}";
        FilterHeader.ToolTip = active.Count == 0 ? null : string.Join("\n", active);
        ClearButton.Visibility = active.Count > 0 || StatGroups.Count > 0 || sorts.Sorts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- 검색 ----

    private void OnFieldKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = SearchAsync();
        }
    }

    private void OnFieldEdited(object sender, TextChangedEventArgs e) => MarkEdited();

    /// <summary>결과를 본 뒤 조건을 고치면 다시 검색해야 한다는 것을 버튼으로 알린다.</summary>
    private void MarkEdited()
    {
        if (result is not null)
        {
            SearchButton.Content = "바뀐 조건으로 검색";
        }
    }

    /// <summary>고르는 조건(사는 방법, 정렬 등)은 바꾸면 바로 다시 찾는다. 여러 개를 고를 수 있으니 잠깐 기다렸다가 한 번만 찾는다.</summary>
    private void OnConditionChanged(object sender, SelectionChangedEventArgs e) => SearchSoon();

    /// <summary>위쪽의 타락 칸을 바꾸면 필터 안의 타락 칸도 같은 값으로 맞춘다.</summary>
    private void OnCorruptedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || pairing)
        {
            return;
        }

        pairing = true;
        FilterPanel.SetOption(TradeFilters.Corrupted, SearchFields.Tag(CorruptedCombo) is { Length: > 0 } option ? option : null);
        pairing = false;
        SearchSoon();
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SortFrontItem is not null)
        {
            SortFrontItem.Content = $"{FrontOf(Enum.Parse<SearchSort>(SearchFields.Tag(SortCombo)!))} 50개만";
        }

        SearchSoon();
    }

    private void OnStatSortsChanged()
    {
        ShowSortScope();
        UpdateFilterHeader();
        SearchSoon();
    }

    /// <summary>수치 정렬을 쓸 때만 어디까지 정렬할지 고르게 한다.</summary>
    private void ShowSortScope() => SortScopePanel.Visibility = sorts.Sorts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private static string FrontOf(SearchSort sort) => sort switch
    {
        SearchSort.PriceDescending => "가장 비싼",
        SearchSort.Newest => "최근 올린",
        _ => "가장 싼",
    };

    private void SearchSoon()
    {
        if (IsLoaded && (result is not null || running is not null))
        {
            conditionTimer.Stop();
            conditionTimer.Start();
        }
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => _ = SearchAsync();

    /// <param name="reuse">보고 있는 것과 같은 검색이어도 받아 둔 결과를 쓸지. 버튼이나 Enter로 다시 찾으면 새로 찾는다.</param>
    /// <param name="earlier">시세 창이 같은 조건으로 방금 받은 거래소의 답.</param>
    private async Task SearchAsync(bool reuse = false, EarlierSearch? earlier = null)
    {
        conditionTimer.Stop();
        ClosePopups();
        if (service is not { } current || index is not { } names)
        {
            return;
        }

        if (target is null && !string.IsNullOrWhiteSpace(NameBox.Text))
        {
            SetName(names.Resolve(NameBox.Text));
        }

        // 이름을 비워 두면 필터만으로 찾는다. 필터도 없으면 거래소 전체라 뜻이 없다.
        if (BuildQuery(target ?? SearchTarget.Anything) is not { } query)
        {
            return;
        }

        if (target is null && query is { Category: null, StatGroups.Count: 0, Filters.Count: 0 })
        {
            // 희귀도, 레벨, 타락 여부만으로는 거래소 전체나 다름없다.
            ShowMessage("무엇을 찾을지 적어 주세요.\n이름을 적거나, 아이템 종류나 옵션, 필터를 하나 이상 고르면 찾을 수 있습니다.\n희귀도, 타락, 아이템 레벨만으로는 매물이 너무 많아 찾지 않습니다.");
            NameBox.Focus();
            return;
        }

        running?.Cancel();
        ClosePicks();
        var cancel = running = new CancellationTokenSource();
        var refresh = !reuse && result is { } shown && ItemSearchService.IsSame(shown.Query, query);
        var wait = waiting = new RequestWait();
        result = null;
        SearchButton.Content = "검색";
        searchStarted = DateTime.Now;
        ShowMessage(SearchingText());
        waitTimer.Start();
        try
        {
            var watch = Stopwatch.StartNew();
            var found = await current.SearchAsync(query, league, cancel.Token, refresh, wait, earlier);
            Log.Write($"[거래소 검색] {query.Target.Kind} '{query.Target.Text}', {query.Method}, {query.Sort}, 수치 정렬 {query.StatSorts.Count}개{(query is { SortsByStats: true, SortsFrontOnly: true } ? "(앞쪽만)" : string.Empty)}, 옵션 묶음 {query.StatGroups.Count}개, 필터 {string.Join(", ", query.Filters.Where(value => value.Filter.Id != "account").Select(value => value.Summary))}: {found.Total}개 ({watch.ElapsedMilliseconds}ms)");
            if (!cancel.IsCancellationRequested)
            {
                result = found;
                FilterExpander.IsExpanded = false;
                ShowResult(found);
                Searched?.Invoke(query, found.FoundAt);
            }
        }
        catch (OperationCanceledException)
        {
            // 새 검색을 시작했거나 창을 닫았다.
        }
        catch (TradeApiException ex)
        {
            if (!cancel.IsCancellationRequested)
            {
                var hint = ex is QueryTooComplexException { Member: false } ? LoginHint?.Invoke() : null;
                ShowMessage($"검색하지 못했습니다.\n{ex.Message}{(hint is null ? string.Empty : $"\n{hint}")}");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"[거래소 검색] 오류: {ex}");
            if (!cancel.IsCancellationRequested)
            {
                ShowMessage($"알 수 없는 오류가 났습니다. 트레이 메뉴의 '오류 기록 폴더 열기'에서 log.txt를 확인하세요.\n({ex.Message})");
            }
        }
        finally
        {
            if (running == cancel)
            {
                running = null;
                waitTimer.Stop();
            }
        }
    }

    /// <summary>화면의 조건을 읽는다. 숫자가 아닌 것이 적혀 있으면 알리고 null.</summary>
    private ItemSearchQuery? BuildQuery(SearchTarget wanted)
    {
        try
        {
            var level = LevelPanel.Visibility == Visibility.Visible;
            return new ItemSearchQuery(wanted)
            {
                Method = Enum.Parse<BuyMethod>(Tag(MethodCombo)),
                Sort = Enum.Parse<SearchSort>(Tag(SortCombo)),
                StatSorts = sorts.Sorts,
                SortsFrontOnly = Tag(SortScopeCombo) == "front",
                Rarity = Tag(RarityCombo) is { Length: > 0 } rarity ? rarity : null,
                Corrupted = Tag(CorruptedCombo) is { Length: > 0 } corrupted ? corrupted == "true" : null,
                MinLevel = level ? (int?)SearchFields.Read(LevelBox) : null,
                MaxLevel = level ? (int?)SearchFields.Read(MaxLevelBox) : null,
                Category = wanted.CanNarrowCategory ? SearchFields.Tag(CategoryCombo) : null,
                Quantity = QuantityPanel.Visibility == Visibility.Visible && SearchFields.Read(QuantityBox) is { } count ? Math.Max(1, (int)Math.Ceiling(count)) : 1,
                StatGroups = wanted.HasMods ? StatGroups.Read() : [],
                // 타락은 Corrupted에 넣었다.
                Filters = wanted.HasFilters ? [.. FilterPanel.Read().Where(value => value.Filter != TradeFilters.Corrupted)] : [],
            };
        }
        catch (BadNumberException ex)
        {
            if (FilterPanel.IsAncestorOf(ex.Box))
            {
                FilterExpander.IsExpanded = true;
                FilterExpander.UpdateLayout();
            }

            ex.Box.Focus();
            ex.Box.SelectAll();
            ex.Box.BringIntoView();
            ShowMessage($"'{ex.Box.Text.Trim()}'은(는) 숫자가 아닙니다. 숫자로 고치거나 비워 주세요.");
            return null;
        }

        static string Tag(ComboBox combo) => SearchFields.Tag(combo) ?? string.Empty;
    }

    private string SearchingText()
    {
        if (waiting.LeftText(DateTimeOffset.UtcNow) is { } left)
        {
            return $"거래소에 막히지 않게 잠깐 기다리는 중입니다.\n{left} 뒤 자동으로 찾습니다.\n\n짧은 시간에 너무 많이 찾으면 거래소가 길게는 30분 동안 막습니다.";
        }

        var seconds = (int)(DateTime.Now - searchStarted).TotalSeconds;
        return seconds < 3 ? "거래소에서 찾는 중..." : $"거래소에서 찾는 중... {seconds}초 지남\n거래소가 느리면 30초 넘게 걸릴 수 있습니다.";
    }

    private void UpdateAllowance()
    {
        AllowanceText.Text = service?.GetAllowance(target) is { } allowance ? PriceWindow.AllowanceLine(allowance) : string.Empty;
        AllowanceText.Visibility = AllowanceText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (loadingMore)
        {
            var wait = waiting.LeftText(DateTimeOffset.UtcNow);
            if (picking is not null)
            {
                PickPanel.ShowMessage(PickingText(wait));
            }

            MoreButton.Content = wait is { } left ? $"거래소에 막히지 않게 기다리는 중, {left} 뒤 자동으로 받습니다..." : "받는 중...";
        }
    }

    // ---- 결과 ----

    private void ShowMessage(string message)
    {
        ResultHeader.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Collapsed;
        ReferenceCard.Visibility = Visibility.Collapsed;
        shownReference = null;
        EmptyText.Text = message;
        EmptyText.Visibility = Visibility.Visible;
    }

    private void ShowResult(ItemSearchResult found, bool keepPosition = false)
    {
        var query = found.Query;
        ResultHeader.Visibility = Visibility.Visible;
        OpenSearchPageButton.Visibility = found.SearchPage is not null && found.Listings.Any(IsFromItemSearch) ? Visibility.Visible : Visibility.Collapsed;
        PickButton.Visibility = found.HasMore || found.Listings.Any(IsFromItemSearch) ? Visibility.Visible : Visibility.Collapsed;
        PickButton.IsEnabled = true;
        OpenExchangePageButton.Visibility = found.ExchangePage is not null ? Visibility.Visible : Visibility.Collapsed;
        ResultWarning.Text = found.Warning ?? string.Empty;
        ResultWarning.Visibility = found.Warning is null ? Visibility.Collapsed : Visibility.Visible;

        var total = found.Total >= PriceCheckResult.TotalCap ? $"{PriceCheckResult.TotalCap:N0}개 이상" : $"{found.Total:N0}개";
        // 묶음 매물을 볼 수 없어 시세표 값만 있을 때는 "매물 0개"라고 쓰지 않는다.
        var onlyAverage = found.Total == 0 && found.Listings.Count > 0;
        ResultTitle.Text = $"{QueryText.Title(query)} · {(onlyAverage ? "poe.ninja 시세" : $"매물 {total}")}";
        ResultDetail.Visibility = found.Listings.Count == 0 || onlyAverage ? Visibility.Collapsed : Visibility.Visible;

        if (found.Listings.Count == 0)
        {
            ResultPanel.Visibility = Visibility.Collapsed;
            EmptyText.Text = query.Target.Kind == SearchTargetKind.Term
                ? $"이름에 '{query.Target.Text}'이(가) 들어간 매물이 없습니다.\n글자를 줄여 적고 아래에 뜨는 목록에서 골라 보세요."
                : "지금 살 수 있는 매물이 없습니다.\n조건이나 필터를 줄이거나 '사는 방법'을 '모두'로 바꿔 보세요.";
            EmptyText.Visibility = Visibility.Visible;
            return;
        }

        EmptyText.Visibility = Visibility.Collapsed;
        if (keepPosition)
        {
            // 보던 자리가 움직이지 않게 팔린 매물만 빼고, 새로 받은 매물만 제자리에 끼워 넣는다.
            for (var i = listings.Count - 1; i >= 0; i--)
            {
                if (!found.Listings.Any(listing => ReferenceEquals(listing, listings[i].Listing)))
                {
                    listings.RemoveAt(i);
                }
            }

            for (var i = 0; i < found.Listings.Count; i++)
            {
                if (i >= listings.Count || !ReferenceEquals(listings[i].Listing, found.Listings[i]))
                {
                    listings.Insert(i, NewRow(found.Listings[i]));
                }
            }
        }
        else
        {
            listings.Clear();
            foreach (var listing in found.Listings)
            {
                listings.Add(NewRow(listing));
            }

            ListingList.ScrollIntoView(listings[0]);
        }

        MarkPickedMods();
        ShowAge(found);
        MoreButton.Visibility = found.HasMore ? Visibility.Visible : Visibility.Collapsed;
        MoreButton.Content = "10개 더 보기";
        MoreButton.IsEnabled = true;
        ResultPanel.Visibility = Visibility.Visible;
    }

    /// <summary>매물을 언제 받았는지 알리고, 오래됐으면 "검색" 버튼을 "새로 찾기"로 바꾼다.</summary>
    private void ShowAge(ItemSearchResult found)
    {
        ResultDetail.Text = DetailText(found);
        if (IsOld(found) && SearchButton.Content as string == "검색")
        {
            SearchButton.Content = "새로 찾기";
        }
    }

    private static bool IsOld(ItemSearchResult found) => DateTimeOffset.UtcNow - found.FoundAt >= TimeSpan.FromMinutes(1);

    /// <summary>매물이 어떤 순서인지와 언제 받은 것인지.</summary>
    private string DetailText(ItemSearchResult found)
    {
        var query = found.Query;
        var order = query.Sort switch
        {
            SearchSort.PriceDescending => "위쪽이 가장 비쌉니다",
            SearchSort.Newest => "위쪽이 가장 최근에 올린 매물입니다",
            _ => "위쪽이 가장 쌉니다",
        };
        var text = query.Target.Kind == SearchTargetKind.Exchange
            ? $"1개 값 기준으로 {order}."
            : query.SortsByStats ? StatOrderText(found)
            : $"{order}. 화폐가 섞여 있으면 {(found.SortedHere ? "poe.ninja 환율로" : "거래소가")} 환산한 순서입니다.";
        if (IsOld(found))
        {
            var sold = DateTimeOffset.UtcNow - found.FoundAt >= ItemSearchService.ReuseFor ? " 그 사이 팔렸거나 값이 바뀌었을 수 있습니다." : string.Empty;
            text = $"{PriceWindow.FormatAgo(found.FoundAt)}에 받은 매물입니다.{sold}\n{text}";
        }

        return listings.Any(row => row.AllMods.Any(mod => mod.CanPick)) ? text + "\n옵션을 누르면 검색 조건에 추가됩니다." : text;
    }

    /// <summary>수치 정렬을 어떻게 했는지. 예: "모든 소환수 스킬 레벨 높은 순입니다. 수치가 같으면 싼 것이 위입니다."</summary>
    private static string StatOrderText(ItemSearchResult found)
    {
        var query = found.Query;
        var keys = string.Join(" → ", query.StatSorts.Select(sort => sort.Label));
        var tie = query.Sort switch
        {
            SearchSort.PriceDescending => "비싼 것",
            SearchSort.Newest => "최근 올린 것",
            _ => "싼 것",
        };
        var text = (query.SortsFrontOnly ? $"{FrontOf(query.Sort)} 매물 {found.Listings.Count}개를 정렬: " : string.Empty) + $"{keys}. 수치가 같으면 {tie}이 위입니다.";
        return !query.SortsFrontOnly && !found.HasMore && found.Total > found.Listings.Count ? $"{text} 위에서 {found.Listings.Count}개까지 보입니다." : text;
    }

    // ---- 매물의 옵션으로 조건 더하기 ----

    /// <summary>매물의 옵션을 검색 조건으로 바꾼다. 화폐류처럼 옵션으로 찾을 수 없는 대상이면 null.</summary>
    private ModCondition? ConditionOf(ListedMod mod) =>
        index is { } names && result?.Query.Target.HasMods == true ? ModCondition.From(mod, names) : null;

    private void OnModClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ModRow { Condition: { } condition } } line || StatPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        var before = line.TranslatePoint(default, this).Y;
        if (StatGroups.Has(condition.Stat.Id))
        {
            StatGroups.RemoveStat(condition.Stat.Id);
        }
        else
        {
            StatGroups.AddStat(condition.Stat, ItemSearchIndex.StatCategoryLabel(condition.Stat.Category) ?? condition.Stat.Category, condition.Stat.Text.ReplaceLineEndings(" "), condition);
        }

        // 위의 조건 칸이 늘거나 줄어 목록이 밀린 만큼 되돌린다. 그래야 옵션을 잇달아 누를 때 누르던 줄이 제자리에 있다.
        UpdateLayout();
        if (FindScroll(ListingList) is { } scroll)
        {
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + line.TranslatePoint(default, this).Y - before);
        }
    }

    /// <summary>조건에 걸린 옵션을 매물에도 표시한다. 조건 칸에서 직접 빼거나 체크를 풀어도 맞춘다.</summary>
    private void MarkPickedMods()
    {
        foreach (var mod in listings.SelectMany(row => row.AllMods))
        {
            mod.IsPicked = mod.Condition is { } condition && StatGroups.Has(condition.Stat.Id);
        }
    }

    private static ScrollViewer? FindScroll(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScroll(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static bool IsFromItemSearch(MarketListing listing) => listing.Venue is MarketVenue.Instant or MarketVenue.InPerson;

    private async void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (service is not { } current || result is not { } shown)
        {
            return;
        }

        MoreButton.IsEnabled = false;
        PickButton.IsEnabled = false;
        MoreButton.Content = "받는 중...";
        var wait = waiting = new RequestWait();
        loadingMore = true;
        var before = shown.Listings.Count;
        try
        {
            await current.LoadMoreAsync(shown, wait: wait);
            loadingMore = false;
            if (result == shown)
            {
                ShowResult(shown, keepPosition: true);
                if (shown.Listings.Count == before)
                {
                    ResultWarning.Text = "남은 매물은 그 사이 모두 팔렸거나 내려갔습니다. 위의 '새로 찾기'를 눌러 주세요.";
                    ResultWarning.Visibility = Visibility.Visible;
                }
            }
        }
        catch (Exception ex)
        {
            loadingMore = false;
            Log.Write($"[거래소 검색] 더 보기 실패: {ex.Message}");
            if (result == shown)
            {
                MoreButton.IsEnabled = true;
                PickButton.IsEnabled = true;
                MoreButton.Content = ex is TradeApiException ? $"{ex.Message} (눌러서 다시 시도)" : "받지 못했습니다. 눌러서 다시 시도하세요.";
            }
        }
    }

    // ---- 구매 추천 ----

    /// <summary>검색 결과 앞쪽 매물을 마저 받아 살 만한 것을 고른다. 검색은 다시 하지 않는다.</summary>
    private async void OnPickClick(object sender, RoutedEventArgs e)
    {
        if (service is not { } current || result is not { } shown || loadingMore)
        {
            return;
        }

        ClosePopups();
        var cancel = picking = new CancellationTokenSource();
        string? problem = null;
        var gone = 0;
        if (shown.HasMore || IsOld(shown))
        {
            MoreButton.IsEnabled = PickButton.IsEnabled = false;
            PickPanel.ShowMessage(PickingText(null));
            var wait = waiting = new RequestWait();
            loadingMore = true;
            try
            {
                // 받아 둔 지 오래된 매물은 이미 팔렸을 수 있다. 팔린 것을 추천하지 않게 먼저 확인한다.
                gone = await current.RemoveGoneAsync(shown, cancel.Token, wait);
                await current.LoadAsync(shown, BuyPicker.MaxListings, cancel.Token, wait);
            }
            catch (OperationCanceledException)
            {
                // 추천을 닫았거나 새로 찾았다. 그때까지 받은 매물은 목록에 더한다.
            }
            catch (Exception ex)
            {
                Log.Write($"[구매 추천] 매물을 더 받지 못함: {ex.Message}");
                problem = ex is TradeApiException ? ex.Message : "인터넷 연결을 확인하고 다시 눌러 주세요.";
            }

            loadingMore = false;
            if (result == shown)
            {
                ShowResult(shown, keepPosition: true);
                if (shown.Listings.Count == 0)
                {
                    EmptyText.Text = "받아 둔 매물이 모두 팔렸거나 내려갔습니다.\n'새로 찾기'를 눌러 주세요.";
                }
            }
        }

        if (picking != cancel)
        {
            return;
        }

        picking = null;
        if (result == shown)
        {
            var found = BuyPicker.Pick(shown.Listings, shown.Query);
            Log.Write($"[구매 추천] {found.Seen}개 중 {found.Compared}개 비교: {string.Join(", ", found.Picks.Select(pick => $"{pick.Position}번째 {pick.Basis} +{pick.Wins}-{pick.Losses}"))}");
            PickPanel.ShowPicks(found, problem, gone);
        }
    }

    private static string PickingText(string? left) =>
        left is null ? "비교할 매물을 받는 중..." : $"거래소에 막히지 않게 잠깐 기다리는 중입니다.\n{left} 뒤 이어서 받습니다.";

    private void ClosePicks()
    {
        picking?.Cancel();
        picking = null;
        PickPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowInList(MarketListing listing)
    {
        ClosePicks();
        if (listings.FirstOrDefault(row => ReferenceEquals(row.Listing, listing)) is { } row)
        {
            ListingList.ScrollIntoView(row);
        }
    }

    // ---- 즐겨찾기 ----

    private ListingRow NewRow(MarketListing listing) => new(listing, ConditionOf)
    {
        CanFavorite = Favorites is not null && FavoriteListings.CanAdd(listing),
        IsFavorite = service is { } current && Favorites?.Has(current.Server, league, listing.Id) == true,
    };

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ListingRow { Listing.Id: { } id } row || Favorites is not { } favorites || service is not { } current)
        {
            return;
        }

        if (row.IsFavorite)
        {
            favorites.Remove(current.Server, league, id);
        }
        else if (!favorites.Add(current.Server, league, row.Listing))
        {
            row.FavoriteLabel = $"{FavoriteListings.Max}개가 꽉 찼어요";
            return;
        }

        MarkFavorites();
    }

    /// <summary>즐겨찾기 화면에서 뺐거나, 뺐던 것을 다시 담았다.</summary>
    private void OnFavoriteToggled(FavoriteListing favorite, bool keep)
    {
        if (keep)
        {
            Favorites?.Add(favorite);
        }
        else
        {
            Favorites?.Remove(favorite.Server, favorite.League, favorite.Id);
        }

        MarkFavorites();
    }

    /// <summary>즐겨찾기한 매물을 검색 결과에도 표시하고 몇 개인지 고친다.</summary>
    private void MarkFavorites()
    {
        foreach (var row in listings)
        {
            row.IsFavorite = service is { } current && Favorites?.Has(current.Server, league, row.Listing.Id) == true;
        }

        ShowFavoriteCount();
    }

    private IReadOnlyList<FavoriteListing> CurrentFavorites() =>
        Favorites is { } favorites && service is { } current ? favorites.For(current.Server, league) : [];

    private void ShowFavoriteCount()
    {
        var count = CurrentFavorites().Count;
        FavoritesButton.Content = count > 0 ? $"★ 즐겨찾기 {count}" : "★ 즐겨찾기";
        FavoritesButton.Visibility = Favorites is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnFavoritesClick(object sender, RoutedEventArgs e)
    {
        if (service is null)
        {
            return;
        }

        ClosePopups();
        ClosePicks();
        var saved = CurrentFavorites();
        FavoriteList.Open(saved);
        // 방금 확인했으면 다시 묻지 않는다. 이미 사라진 매물만 남았을 때도 마찬가지다.
        if (saved.Any(favorite => !favorite.IsGone && (favorite.CheckedAt is not { } at || DateTimeOffset.UtcNow - at >= ItemSearchService.RecheckAfter)))
        {
            _ = CheckFavoritesAsync();
        }
    }

    /// <summary>즐겨찾기한 매물이 거래소에 아직 있는지 확인하고 지금 가격으로 고친다.</summary>
    private async Task CheckFavoritesAsync()
    {
        if (Favorites is not { } favorites || service is not { } current || CurrentFavorites() is not { Count: > 0 } saved)
        {
            return;
        }

        checking?.Cancel();
        var cancel = checking = new CancellationTokenSource();
        var where = league;
        var wait = new RequestWait();
        FavoriteList.ShowChecking(wait);
        string? problem = null;
        try
        {
            await current.CheckAsync([.. saved.Select(favorite => favorite.Listing)], found =>
            {
                favorites.Update(current.Server, where, found);
                FavoriteList.Refresh(CurrentFavorites());
            }, cancel.Token, wait);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Write($"[즐겨찾기] 확인 실패: {ex.Message}");
            problem = ex is TradeApiException ? ex.Message : "인터넷 연결을 확인하고 다시 눌러 주세요.";
        }

        if (checking == cancel)
        {
            checking = null;
            FavoriteList.ShowChecked(problem);
            var checkedNow = CurrentFavorites();
            Log.Write($"[즐겨찾기] {checkedNow.Count}개 확인: 사라진 매물 {checkedNow.Count(favorite => favorite.IsGone)}개, 가격이 바뀐 매물 {checkedNow.Count(favorite => favorite.PriceChanged)}개");
        }
    }

    private void RemoveGoneFavorites()
    {
        foreach (var favorite in CurrentFavorites().Where(favorite => favorite.IsGone))
        {
            Favorites?.Remove(favorite.Server, favorite.League, favorite.Id);
        }

        MarkFavorites();
        FavoriteList.Open(CurrentFavorites());
    }

    private void CloseFavorites()
    {
        checking?.Cancel();
        checking = null;
        if (FavoriteList.IsOpen)
        {
            FavoriteList.Visibility = Visibility.Collapsed;
            NameBox.Focus();
        }
    }

    private void OnOpenSearchPageClick(object sender, RoutedEventArgs e) => Open(result?.SearchPage);

    private void OnBuyOnWebClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ListingRow row)
        {
            OpenListing(row.Listing);
        }
    }

    private void OpenListing(MarketListing listing) => Open(service?.ListingPage(listing, league));

    private void OnOpenExchangePageClick(object sender, RoutedEventArgs e) => Open(result?.ExchangePage);

    private static void Open(Uri? page)
    {
        if (page is not null)
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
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

    private static void Move(ListBox list, System.Windows.Controls.Primitives.Popup popup, int step)
    {
        if (!popup.IsOpen || list.Items.Count == 0)
        {
            return;
        }

        list.SelectedIndex = Math.Clamp(list.SelectedIndex + step, 0, list.Items.Count - 1);
        list.ScrollIntoView(list.SelectedItem);
    }

    /// <summary>눌린 줄의 내용. 스크롤 막대나 빈 곳을 누른 것이면 null.</summary>
    private static T? ItemUnder<T>(MouseButtonEventArgs e)
        where T : class =>
        (e.OriginalSource as FrameworkElement)?.DataContext as T;

    /// <summary>옵션 자동 완성 한 줄.</summary>
    public sealed class StatSuggestion(StatDefinition stat) : INotifyPropertyChanged
    {
        private bool isPicked;

        public event PropertyChangedEventHandler? PropertyChanged;

        public StatDefinition Stat { get; } = stat;
        public string Label => ItemSearchIndex.StatCategoryLabel(Stat.Category) ?? Stat.Category;
        public string Text => Stat.Text.ReplaceLineEndings(" ");

        /// <summary>이미 조건에 넣은 옵션인지.</summary>
        public bool IsPicked
        {
            get => isPicked;
            set
            {
                if (isPicked != value)
                {
                    isPicked = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPicked)));
                }
            }
        }
    }

    /// <summary>최근 검색 한 줄.</summary>
    public sealed record RecentRow(RecentSearch Search)
    {
        public string Title { get; } = QueryText.Title(Search.Query);

        /// <summary>건 조건. 없으면 무엇을 찾았는지(예: "종류 전체")를 적는다.</summary>
        public string Conditions { get; } = QueryText.Conditions(Search.Query) is { Length: > 0 } text ? text : Search.Query.Target.Detail;

        public string Ago => PriceWindow.FormatAgo(Search.At);
    }

    /// <summary>매물에 적힌 옵션 한 줄.</summary>
    /// <param name="label">옵션 글 대신 보여 줄 글. 주지 않으면 분류를 붙인 옵션 글이다.</param>
    public sealed class ModRow(ListedMod mod, ModCondition? condition, string? label = null) : INotifyPropertyChanged
    {
        private bool isPicked;

        public event PropertyChangedEventHandler? PropertyChanged;

        public ModCondition? Condition => condition;
        public bool CanPick => condition is not null;
        public string Text { get; } = label ?? LabelOf(mod);
        public string Range { get; } = RangeOf(mod);

        public string Help { get; } = string.Join("\n", new[]
        {
            "누르면 검색 조건에 더하고, 다시 누르면 뺍니다.",
            mod.RangeText is null ? null
                : mod.Tier is { } tier ? $"괄호 안은 이 옵션 단계(T{tier})에서 나올 수 있는 최소치와 최대치입니다. T1이 가장 좋습니다."
                : "괄호 안은 이 옵션이 나올 수 있는 최소치와 최대치입니다. 퀄리티나 타락으로 넘기도 합니다.",
        }.Where(line => line is not null));

        public ListedMod Mod => mod;

        /// <summary>✓를 붙여 눈에 띄게 할지. 거래소 검색 창에서는 검색 조건에 걸린 옵션, 시세 창에서는 내 아이템에도 있는 옵션이다.</summary>
        public bool IsPicked
        {
            get => isPicked;
            set
            {
                if (isPicked != value)
                {
                    isPicked = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPicked)));
                }
            }
        }

        public static string LabelOf(ListedMod mod) =>
            mod.Label is { } label ? $"[{label}] {mod.Text}" : mod.Text;

        /// <summary>옵션 오른쪽에 붙일 범위와 단계. 예: "  (36~40) T2".</summary>
        public static string RangeOf(ListedMod mod) =>
            (mod.RangeText is { } range ? $"  ({range})" : string.Empty) + (mod.Tier is { } tier ? $"  T{tier}" : string.Empty);
    }

    /// <summary>증강물 묶음 하나와 그 효과.</summary>
    public sealed record AugmentRow(string Name, IReadOnlyList<ModRow> Mods)
    {
        public bool HasName => Name.Length > 0;
    }

    /// <summary>홈 하나를 그린 동그라미. 채운 홈에는 박힌 것의 아이콘이 들어간다.</summary>
    public sealed record SocketDot(bool IsFilled, string? Icon);

    /// <summary>매물의 소켓 칸.</summary>
    public sealed class SocketBox
    {
        public SocketBox(ItemSockets sockets, Func<ListedMod, ModCondition?>? conditionOf)
        {
            Title = $"소켓(홈) {sockets.Count}개";
            State = sockets.StateText;
            Summary = sockets.Summary;
            Dots = [.. sockets.FilledIcons.Select(icon => new SocketDot(true, icon)), .. Enumerable.Repeat(new SocketDot(false, null), sockets.Empty)];
            Augments = [.. sockets.Groups.Select(group => new AugmentRow(group.Label, Rows(group.Mods)))];
            if (sockets.OtherMods.Count > 0)
            {
                Augments = [.. Augments, new AugmentRow(string.Empty, Rows(sockets.OtherMods))];
            }

            // 묶음 앞에 "샤먼만 적용"이라고 적으므로 줄마다 붙은 "결속됨: "은 뺀다.
            Bonded = [.. sockets.BondedMods.Select(mod => new ModRow(mod, conditionOf?.Invoke(mod), mod.Text[(mod.Text.IndexOf(':') + 1)..].TrimStart()))];

            IReadOnlyList<ModRow> Rows(IReadOnlyList<ListedMod> mods) => [.. mods.Select(mod => new ModRow(mod, conditionOf?.Invoke(mod), mod.Text))];
        }

        public string Title { get; }
        public string State { get; }
        public string Summary { get; }
        public IReadOnlyList<SocketDot> Dots { get; }
        public IReadOnlyList<AugmentRow> Augments { get; }
        public IReadOnlyList<ModRow> Bonded { get; }
        public bool HasBonded => Bonded.Count > 0;
        public IEnumerable<ModRow> Mods => Augments.SelectMany(augment => augment.Mods).Concat(Bonded);
    }

    /// <summary>아이템이 주는 스킬 하나.</summary>
    /// <param name="alwaysDescribe">설명을 펼치지 않아도 보여 줄지. 고유 아이템의 스킬은 이름만으로는 무엇인지 알기 어렵다.</param>
    public sealed class SkillRow(GrantedSkill skill, ModCondition? condition, bool alwaysDescribe) : INotifyPropertyChanged
    {
        private bool isOpen;

        public event PropertyChangedEventHandler? PropertyChanged;

        public string? Icon => skill.Icon;
        public ModRow Mod { get; } = new(skill.Mod, condition, skill.Name);
        public string Sockets { get; } = skill.SupportSockets > 0 ? $"보조 젬 홈 {skill.SupportSockets}개" : string.Empty;
        public string? Description => skill.Description;
        public string Details { get; } = string.Join("\n", skill.Details);
        public bool HasDescription => Description is not null && (alwaysDescribe || isOpen);
        public bool HasDetails => isOpen && Details.Length > 0;
        public bool CanOpen => Details.Length > 0 || (Description is not null && !alwaysDescribe);
        public string OpenLabel => isOpen ? "접기" : "자세히";

        public void Toggle()
        {
            isOpen = !isOpen;
            foreach (var name in new[] { nameof(HasDescription), nameof(HasDetails), nameof(OpenLabel) })
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }
    }

    /// <summary>매물 한 줄.</summary>
    /// <param name="conditionOf">옵션을 검색 조건으로 바꾸는 방법. 옵션을 누를 수 없는 곳에서는 null.</param>
    public sealed class ListingRow(MarketListing listing, Func<ListedMod, ModCondition?>? conditionOf = null) : INotifyPropertyChanged
    {
        private static readonly Brush InstantBrush = Brush("#FF4ADE80");
        private static readonly Brush MeetBrush = Brush("#FFC4B5FD");
        private static readonly Brush AverageBrush = Brush("#FFFBBF24");
        private static readonly Brush OfflineBrush = Brush("#FFA8A29E");
        private static readonly Brush LineBrush = Brush("#FF44403C");

        private string whisperLabel = "귓속말 복사";
        private bool isFavorite;
        private string? favoriteLabel;

        public event PropertyChangedEventHandler? PropertyChanged;

        public MarketListing Listing => listing;
        public string Name => listing.Name;

        public Brush NameBrush { get; } = Brush(listing.Rarity?.ToLowerInvariant() switch
        {
            "unique" => "#FFC8752F",
            "rare" => "#FFFFFF77",
            "magic" => "#FF8888FF",
            "gem" => "#FF1BA29B",
            "currency" or null => "#FFAA9E82",
            _ => "#FFE7E5E4",
        });

        public string? Icon => listing.Icon;
        public bool HasIcon => Icon is not null;

        public string Info { get; } = string.Join(" · ", new[]
        {
            listing.TypeLine,
            listing.ItemLevel is { } level ? $"아이템 레벨 {level}" : null,
            IsFromItemSearch(listing) && listing.Stock is > 1 ? $"{listing.Stock}개 묶음" : null,
        }.Where(part => part is not null));

        public bool HasInfo => Info.Length > 0 || States.Length > 0;

        /// <summary>타락, 복제처럼 살 때 알아야 할 상태. Info 뒤에 눈에 띄는 색으로 이어 쓴다.</summary>
        public string States { get; } = string.Join(" · ", listing.States);
        public string StatesGap => Info.Length > 0 && States.Length > 0 ? " · " : string.Empty;

        /// <summary>아이템이 주는 스킬.</summary>
        public IReadOnlyList<SkillRow> Skills { get; } =
            [.. listing.Skills.Select(skill => new SkillRow(skill, conditionOf?.Invoke(skill.Mod), skill.HasOwnLevel && string.Equals(listing.Rarity, "unique", StringComparison.OrdinalIgnoreCase)))];

        public bool HasSkills => Skills.Count > 0;

        public string? Properties => listing.Properties;
        public bool HasProperties => Properties is not null;

        /// <summary>소켓 칸. 소켓이 없는 아이템이면 null.</summary>
        public SocketBox? Sockets { get; } = listing.Sockets is { } sockets ? new SocketBox(sockets, conditionOf) : null;

        public bool HasSockets => Sockets is not null;

        /// <summary>소켓 칸에 보이는 증강물 효과와 스킬 칸에 보이는 스킬을 뺀 옵션.</summary>
        public IReadOnlyList<ModRow> Mods { get; } = [.. listing.Totals.Concat(listing.Mods).Where(mod => mod.Category != "skill" && (listing.Sockets is null || mod.Category != "rune")).Select(mod => new ModRow(mod, conditionOf?.Invoke(mod)))];

        public bool HasMods => Mods.Count > 0;

        /// <summary>소켓 칸의 효과와 스킬까지 더한 모든 옵션.</summary>
        public IEnumerable<ModRow> AllMods => Skills.Select(skill => skill.Mod).Concat(Mods).Concat(Sockets?.Mods ?? []);

        public string Price { get; } = PriceOf(listing);

        public string PriceDetail { get; } = DetailOf(listing);

        public bool HasPriceDetail => PriceDetail.Length > 0;

        /// <summary>사는 방법. 거래소에서 사라진 매물은 살 수 없으므로 위의 가격이 언제 것인지 적는다.</summary>
        public string Method => IsGone ? "내려가기 전 가격" : listing.Venue switch
        {
            MarketVenue.Instant => listing.GoldFee is { } fee ? $"즉시 구입 · 골드 수수료 {fee:N0}" : "즉시 구입",
            MarketVenue.InPerson => listing.IsOffline ? "직접 거래 · 접속 안 함" : listing.IsAfk ? "직접 거래 · 자리 비움" : "직접 거래 · 접속 중",
            MarketVenue.Bulk => listing.IsOffline ? "묶음 판매 · 접속 안 함" : listing.IsAfk ? "묶음 판매 · 자리 비움" : "묶음 판매 · 접속 중",
            _ => "게임 안 화폐 거래소",
        };

        public Brush MethodBrush => IsGone ? OfflineBrush : listing.Venue switch
        {
            MarketVenue.Instant => InstantBrush,
            MarketVenue.InGameExchange => AverageBrush,
            _ when listing.IsOffline => OfflineBrush,
            _ => MeetBrush,
        };

        public Brush Edge { get; } = listing.Venue == MarketVenue.InGameExchange ? AverageBrush : LineBrush;

        public string SellerText => listing.Venue == MarketVenue.InGameExchange
            ? $"매물이 아니라 최근 평균 비율입니다 (poe.ninja{(listing.Indexed is { } at ? $", {PriceWindow.FormatAgo(at)} 받음" : string.Empty)}). 게임 안 화폐 거래소에서 이 근처 값으로 바로 바꿀 수 있고 골드가 듭니다."
            : string.Join(" · ", new[]
            {
                $"판매자 {listing.Seller ?? "-"}",
                listing.Venue == MarketVenue.Bulk && listing.Stock is { } stock ? $"재고 {stock:N0}개" : null,
                listing.Indexed is { } indexed ? $"{PriceWindow.FormatAgo(indexed)} 올림" : null,
            }.Where(part => part is not null));

        public string? Whisper => listing.Whisper;
        public bool HasWhisper => Whisper is not null && !IsGone;

        /// <summary>즉시 구입 매물은 귓속말이 아니라 웹 거래소에서 산다.</summary>
        public bool CanBuyOnWeb => !IsGone && ListingSearch.For(listing) is not null;

        /// <summary>거래소에서 사라진 매물. 살 수 없으므로 사는 버튼을 감춘다.</summary>
        public bool IsGone { get; init; }

        /// <summary>즐겨찾기 버튼을 보일지. 거래소 검색 창에서만 쓴다.</summary>
        public bool CanFavorite { get; init; }

        public bool IsFavorite
        {
            get => isFavorite;
            set
            {
                isFavorite = value;
                favoriteLabel = null;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteLabel)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteHelp)));
            }
        }

        public string FavoriteLabel
        {
            get => favoriteLabel ?? (IsFavorite ? "★ 즐겨찾기됨" : "☆ 즐겨찾기");
            set
            {
                favoriteLabel = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteLabel)));
            }
        }

        public string FavoriteHelp => IsFavorite
            ? "누르면 즐겨찾기에서 뺍니다."
            : "이 매물을 즐겨찾기합니다. 창 위쪽의 '★ 즐겨찾기'에서 언제든 다시 볼 수 있습니다.";

        public string WhisperLabel
        {
            get => whisperLabel;
            set
            {
                whisperLabel = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WhisperLabel)));
            }
        }

        /// <summary>"3분 전 올림"을 지금에 맞게 고친다.</summary>
        public void RefreshAge() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SellerText)));

        private static string PriceOf(MarketListing listing)
        {
            if (!listing.HasPrice)
            {
                return "가격 없음";
            }

            // 화폐 1개로 여러 개를 받는 값싼 물건은 "0.02개"보다 "1개에 43개"가 읽기 쉽다.
            var unit = listing.UnitPrice;
            return unit < 0.1 && listing.ItemAmount > 1
                ? $"{Number(1 / unit)}개에 1 {listing.CurrencyName}"
                : $"{Number(unit)} {listing.CurrencyName}";
        }

        private static string DetailOf(MarketListing listing)
        {
            var parts = new List<string>();
            if (!listing.HasPrice || listing.IsPriceHint)
            {
                parts.Add(listing.HasPrice ? "참고 가격, 판매자와 정하기" : "판매자에게 물어보기");
            }

            if (listing.Venue == MarketVenue.Bulk && listing.ItemAmount != 1)
            {
                parts.Add($"{Number(listing.ItemAmount)}개 묶음 = {Number(listing.Amount)} {listing.CurrencyName}");
            }

            if (listing.Venue is MarketVenue.Bulk or MarketVenue.InGameExchange && listing.CurrencyId != "exalted" && listing.ExaltedValue is { } exalted)
            {
                parts.Add($"1개 약 {Number(exalted)} 엑잘티드");
            }

            return string.Join("\n", parts);
        }

        /// <summary>1보다 작은 값도 0으로 보이지 않게 유효 숫자를 남긴다.</summary>
        private static string Number(double value) =>
            value is > 0 and < 0.1 ? value.ToString("0.####", CultureInfo.InvariantCulture) : PriceWindow.FormatNumber(value);

        private static Brush Brush(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
    }
}
