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
        + "'반지'처럼 종류로 찾을 때는 옵션 조건을 함께 넣어 보세요.";

    private readonly DispatcherTimer waitTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<StatRow> statRows = [];
    private readonly ObservableCollection<ListingRow> listings = [];
    private ItemSearchService? service;
    private ItemSearchIndex? index;
    private string league = string.Empty;
    private SearchTarget? target;
    private ItemSearchResult? result;
    private CancellationTokenSource? running;
    private DateTime searchStarted;

    /// <summary>코드가 이름 칸을 채우는 동안에는 자동 완성을 띄우지 않는다.</summary>
    private bool settingText;

    public SearchWindow()
    {
        InitializeComponent();
        ListingList.ItemsSource = listings;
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
        Closed += (_, _) =>
        {
            waitTimer.Stop();
            running?.Cancel();
        };
        waitTimer.Tick += (_, _) => EmptyText.Text = SearchingText();
    }

    /// <summary>서버나 리그가 바뀌었을 때도 부른다. 이전 결과는 지운다.</summary>
    public async Task UseAsync(ItemSearchService newService, string serverName, string leagueName)
    {
        running?.Cancel();
        waitTimer.Stop();
        service = newService;
        league = leagueName;
        index = null;
        target = null;
        result = null;
        ServerText.Text = $"{serverName} · {leagueName}";
        SearchButton.IsEnabled = false;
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
            if (NameBox.Text.Length > 0 && NameBox.IsKeyboardFocused)
            {
                SuggestNames();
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

    /// <summary>Esc: 자동 완성이 떠 있으면 그것만 닫고, 아니면 창을 닫는다.</summary>
    public void HandleEscape()
    {
        if (NamePopup.IsOpen || StatPopup.IsOpen)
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
        if (StatPopup.IsOpen)
        {
            PickStat();
        }
        else if (NamePopup.IsOpen && NameList.SelectedItem is SearchTarget picked)
        {
            PickName(picked);
        }
        else
        {
            _ = SearchAsync();
        }
    }

    private void ClosePopups()
    {
        NamePopup.IsOpen = false;
        StatPopup.IsOpen = false;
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
        _ = SearchAsync();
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
        CorruptedPanel.Visibility = Show(current?.HasMods ?? true);
        StatPanel.Visibility = Show(current?.HasMods ?? true);
        LevelPanel.Visibility = Show(current is null || current.HasMods || current.IsGem);
        LevelLabel.Text = current?.IsGem == true ? "젬 레벨 이상" : "아이템 레벨 이상";
        QuantityPanel.Visibility = Show(current?.Kind == SearchTargetKind.Exchange);

        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- 옵션 ----

    private void OnStatTextChanged(object sender, TextChangedEventArgs e)
    {
        StatPlaceholder.Visibility = StatBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var found = index?.FindStats(StatBox.Text) ?? [];
        StatList.ItemsSource = found.Select(stat => new StatSuggestion(stat)).ToList();
        StatList.SelectedIndex = found.Count > 0 ? 0 : -1;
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

    private void OnStatLostFocus(object sender, KeyboardFocusChangedEventArgs e) => StatPopup.IsOpen = false;

    private void OnStatPicked(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder<StatSuggestion>(e) is { } picked)
        {
            StatList.SelectedItem = picked;
            PickStat();
        }
    }

    private void PickStat()
    {
        if (StatList.SelectedItem is not StatSuggestion picked)
        {
            return;
        }

        StatBox.Text = string.Empty;
        StatPopup.IsOpen = false;
        if (statRows.FirstOrDefault(row => row.Stat.Id == picked.Stat.Id) is { } existing)
        {
            existing.Min.Focus();
            return;
        }

        var min = new TextBox
        {
            Width = 64,
            Height = 26,
            VerticalContentAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            ToolTip = "최솟값: 이 값 이상인 매물만 찾습니다. 비우면 수치와 상관없이 이 옵션이 붙은 매물을 찾습니다.",
        };
        min.PreviewKeyDown += OnFieldKeyDown;
        min.TextChanged += OnFieldEdited;
        var remove = new Button { Content = "✕", Style = (Style)FindResource("IconButton"), ToolTip = "이 조건 빼기" };
        var line = new DockPanel { Margin = new Thickness(2, 3, 0, 0) };
        DockPanel.SetDock(remove, Dock.Right);
        DockPanel.SetDock(min, Dock.Right);
        var caption = new TextBlock { Text = "최솟값", FontSize = 11, Foreground = (Brush)FindResource("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
        DockPanel.SetDock(caption, Dock.Right);
        line.Children.Add(remove);
        line.Children.Add(min);
        line.Children.Add(caption);
        line.Children.Add(new TextBlock { Text = $"[{picked.Label}] {picked.Text}", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });

        var row = new StatRow(picked.Stat, min, line);
        remove.Click += (_, _) =>
        {
            statRows.Remove(row);
            StatRows.Children.Remove(line);
            MarkEdited();
        };
        statRows.Add(row);
        StatRows.Children.Add(line);
        MarkEdited();
        min.Focus();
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

    /// <summary>고르는 조건(사는 방법, 정렬 등)은 바꾸면 바로 다시 찾는다.</summary>
    private void OnConditionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && (result is not null || running is not null))
        {
            _ = SearchAsync();
        }
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => _ = SearchAsync();

    private async Task SearchAsync()
    {
        ClosePopups();
        if (service is not { } current || index is not { } names)
        {
            return;
        }

        if (target is null)
        {
            if (string.IsNullOrWhiteSpace(NameBox.Text))
            {
                NameBox.Focus();
                return;
            }

            SetName(names.Resolve(NameBox.Text));
        }

        if (BuildQuery(target!) is not { } query)
        {
            return;
        }

        running?.Cancel();
        var cancel = running = new CancellationTokenSource();
        result = null;
        SearchButton.Content = "검색";
        searchStarted = DateTime.Now;
        ShowMessage(SearchingText());
        waitTimer.Start();
        try
        {
            var watch = Stopwatch.StartNew();
            var found = await current.SearchAsync(query, league, cancel.Token);
            Log.Write($"[거래소 검색] {query.Target.Kind} '{query.Target.Text}', {query.Method}, {query.Sort}, 옵션 {query.Stats.Count}개: {found.Total}개 ({watch.ElapsedMilliseconds}ms)");
            if (!cancel.IsCancellationRequested)
            {
                result = found;
                ShowResult(found);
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
                ShowMessage($"검색하지 못했습니다.\n{ex.Message}");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"[거래소 검색] 오류: {ex}");
            if (!cancel.IsCancellationRequested)
            {
                ShowMessage($"알 수 없는 오류가 났습니다. 기록 폴더의 log.txt를 확인하세요.\n({ex.Message})");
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
        var stats = new List<StatCondition>();
        if (wanted.HasMods)
        {
            foreach (var row in statRows)
            {
                if (!TryNumber(row.Min, out var min))
                {
                    return null;
                }

                stats.Add(new StatCondition(row.Stat.Id, min));
            }
        }

        double? level = null;
        double? quantity = null;
        if ((LevelPanel.Visibility == Visibility.Visible && !TryNumber(LevelBox, out level))
            || (QuantityPanel.Visibility == Visibility.Visible && !TryNumber(QuantityBox, out quantity)))
        {
            return null;
        }

        return new ItemSearchQuery(wanted)
        {
            Method = Enum.Parse<BuyMethod>(Tag(MethodCombo)),
            Sort = Enum.Parse<SearchSort>(Tag(SortCombo)),
            Rarity = Tag(RarityCombo) is { Length: > 0 } rarity ? rarity : null,
            Corrupted = Tag(CorruptedCombo) is { Length: > 0 } corrupted ? corrupted == "true" : null,
            MinLevel = level is { } minLevel ? (int)minLevel : null,
            Quantity = quantity is { } wantedCount ? Math.Max(1, (int)Math.Ceiling(wantedCount)) : 1,
            Stats = stats,
        };

        static string Tag(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
    }

    private bool TryNumber(TextBox box, out double? value)
    {
        value = null;
        var text = box.Text.Trim();
        if (text.Length == 0)
        {
            return true;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && Math.Abs(parsed) < 1_000_000_000)
        {
            value = parsed;
            return true;
        }

        box.Focus();
        box.SelectAll();
        ShowMessage($"'{text}'은(는) 숫자가 아닙니다. 숫자로 고치거나 비워 주세요.");
        return false;
    }

    private string SearchingText()
    {
        var seconds = (int)(DateTime.Now - searchStarted).TotalSeconds;
        return seconds < 3 ? "거래소에서 찾는 중..." : $"거래소에서 찾는 중... {seconds}초 지남\n거래소가 느리면 30초 넘게 걸릴 수 있습니다.";
    }

    // ---- 결과 ----

    private void ShowMessage(string message)
    {
        ResultHeader.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Collapsed;
        EmptyText.Text = message;
        EmptyText.Visibility = Visibility.Visible;
    }

    private void ShowResult(ItemSearchResult found, bool keepPosition = false)
    {
        var query = found.Query;
        ResultHeader.Visibility = Visibility.Visible;
        OpenSearchPageButton.Visibility = found.SearchPage is not null && found.Listings.Any(IsFromItemSearch) ? Visibility.Visible : Visibility.Collapsed;
        OpenExchangePageButton.Visibility = found.ExchangePage is not null ? Visibility.Visible : Visibility.Collapsed;
        ResultWarning.Text = found.Warning ?? string.Empty;
        ResultWarning.Visibility = found.Warning is null ? Visibility.Collapsed : Visibility.Visible;

        var total = found.Total >= PriceCheckResult.TotalCap ? $"{PriceCheckResult.TotalCap:N0}개 이상" : $"{found.Total:N0}개";
        ResultTitle.Text = $"{query.Target.Text} · 매물 {total}";
        var order = query.Sort switch
        {
            SearchSort.PriceDescending => "위쪽이 가장 비쌉니다",
            SearchSort.Newest => "위쪽이 가장 최근에 올린 매물입니다",
            _ => "위쪽이 가장 쌉니다",
        };
        ResultDetail.Text = query.Target.Kind == SearchTargetKind.Exchange
            ? $"1개 값 기준으로 {order}."
            : $"{order}. 화폐가 섞여 있으면 거래소가 환산한 순서입니다.";

        ResultDetail.Visibility = found.Listings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (found.Listings.Count == 0)
        {
            ResultPanel.Visibility = Visibility.Collapsed;
            EmptyText.Text = query.Target.Kind == SearchTargetKind.Term
                ? $"이름에 '{query.Target.Text}'이(가) 들어간 매물이 없습니다.\n글자를 줄여 적고 아래에 뜨는 목록에서 골라 보세요."
                : "지금 살 수 있는 매물이 없습니다.\n조건을 줄이거나 '사는 방법'을 '모두'로 바꿔 보세요.";
            EmptyText.Visibility = Visibility.Visible;
            return;
        }

        EmptyText.Visibility = Visibility.Collapsed;
        if (keepPosition)
        {
            // 보던 자리가 움직이지 않게 새로 받은 매물만 제자리에 끼워 넣는다.
            for (var i = 0; i < found.Listings.Count; i++)
            {
                if (i >= listings.Count || !ReferenceEquals(listings[i].Listing, found.Listings[i]))
                {
                    listings.Insert(i, new ListingRow(found.Listings[i]));
                }
            }
        }
        else
        {
            listings.Clear();
            foreach (var listing in found.Listings)
            {
                listings.Add(new ListingRow(listing));
            }

            ListingList.ScrollIntoView(listings[0]);
        }

        MoreButton.Visibility = found.HasMore ? Visibility.Visible : Visibility.Collapsed;
        MoreButton.Content = "10개 더 보기";
        MoreButton.IsEnabled = true;
        ResultPanel.Visibility = Visibility.Visible;
    }

    private static bool IsFromItemSearch(MarketListing listing) => listing.Venue is MarketVenue.Instant or MarketVenue.InPerson;

    private async void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (service is not { } current || result is not { } shown)
        {
            return;
        }

        MoreButton.IsEnabled = false;
        MoreButton.Content = "받는 중...";
        try
        {
            await current.LoadMoreAsync(shown);
            if (result == shown)
            {
                ShowResult(shown, keepPosition: true);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"[거래소 검색] 더 보기 실패: {ex.Message}");
            if (result == shown)
            {
                MoreButton.IsEnabled = true;
                MoreButton.Content = ex is TradeApiException ? $"{ex.Message} (눌러서 다시 시도)" : "받지 못했습니다. 눌러서 다시 시도하세요.";
            }
        }
    }

    private void OnWhisperClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ListingRow { Whisper: { } whisper } row)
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
            Log.Write($"[거래소 검색] 귓속말 복사 실패: {ex.Message}");
            row.WhisperLabel = "복사 실패, 다시 누르기";
        }
    }

    private void OnOpenSearchPageClick(object sender, RoutedEventArgs e) => Open(result?.SearchPage);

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

    private sealed record StatRow(StatDefinition Stat, TextBox Min, DockPanel Line);

    /// <summary>옵션 자동 완성 한 줄.</summary>
    public sealed record StatSuggestion(StatDefinition Stat)
    {
        public string Label => ItemSearchIndex.StatCategoryLabel(Stat.Category) ?? Stat.Category;
        public string Text => Stat.Text.ReplaceLineEndings(" ");
    }

    /// <summary>매물 한 줄.</summary>
    public sealed class ListingRow(MarketListing listing) : INotifyPropertyChanged
    {
        private static readonly Brush InstantBrush = Brush("#FF4ADE80");
        private static readonly Brush MeetBrush = Brush("#FFC4B5FD");
        private static readonly Brush AverageBrush = Brush("#FFFBBF24");
        private static readonly Brush LineBrush = Brush("#FF44403C");

        private string whisperLabel = "귓속말 복사";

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
            listing.Corrupted ? "타락" : null,
            IsFromItemSearch(listing) && listing.Stock is > 1 ? $"{listing.Stock}개 묶음" : null,
        }.Where(part => part is not null));

        public bool HasInfo => Info.Length > 0;

        public string Mods { get; } = string.Join("\n", listing.Mods.Select(mod =>
            mod.Category == "explicit" ? mod.Text : $"[{ItemSearchIndex.StatCategoryLabel(mod.Category)}] {mod.Text}"));

        public bool HasMods => Mods.Length > 0;

        public string Price { get; } = PriceOf(listing);

        public string PriceDetail { get; } = DetailOf(listing);

        public bool HasPriceDetail => PriceDetail.Length > 0;

        public string Method { get; } = listing.Venue switch
        {
            MarketVenue.Instant => listing.GoldFee is { } fee ? $"즉시 구입 · 골드 {fee:N0}" : "즉시 구입",
            MarketVenue.InPerson => listing.IsAfk ? "직접 거래 · 자리 비움" : "직접 거래 · 접속 중",
            MarketVenue.Bulk => listing.IsAfk ? "묶음 판매 · 자리 비움" : "묶음 판매 · 접속 중",
            _ => "게임 안 화폐 거래소",
        };

        public Brush MethodBrush { get; } = listing.Venue switch
        {
            MarketVenue.Instant => InstantBrush,
            MarketVenue.InGameExchange => AverageBrush,
            _ => MeetBrush,
        };

        public Brush Edge { get; } = listing.Venue == MarketVenue.InGameExchange ? AverageBrush : LineBrush;

        public string SellerText { get; } = listing.Venue == MarketVenue.InGameExchange
            ? $"매물이 아니라 최근 평균 비율입니다 (poe.ninja{(listing.Indexed is { } at ? $", {PriceWindow.FormatAgo(at)} 받음" : string.Empty)}). 게임 안 화폐 거래소에서 이 근처 값으로 바로 바꿀 수 있고 골드가 듭니다."
            : string.Join(" · ", new[]
            {
                $"판매자 {listing.Seller ?? "-"}",
                listing.Venue == MarketVenue.Bulk && listing.Stock is { } stock ? $"재고 {stock:N0}개" : null,
                listing.Indexed is { } indexed ? $"{PriceWindow.FormatAgo(indexed)} 올림" : null,
            }.Where(part => part is not null));

        public string? Whisper => listing.Whisper;
        public bool HasWhisper => Whisper is not null;

        public string WhisperLabel
        {
            get => whisperLabel;
            set
            {
                whisperLabel = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WhisperLabel)));
            }
        }

        private static string PriceOf(MarketListing listing)
        {
            // 화폐 1개로 여러 개를 받는 값싼 물건은 "0.02개"보다 "1개에 43개"가 읽기 쉽다.
            var unit = listing.UnitPrice;
            return unit < 0.1 && listing.ItemAmount > 1
                ? $"{Number(1 / unit)}개에 1 {listing.CurrencyName}"
                : $"{Number(unit)} {listing.CurrencyName}";
        }

        private static string DetailOf(MarketListing listing)
        {
            var parts = new List<string>();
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
