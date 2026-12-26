using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using Poe2PriceChecker.App.Native;
using Poe2PriceChecker.App.Views;
using Poe2PriceChecker.Core;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;
using Forms = System.Windows.Forms;

namespace Poe2PriceChecker.App;

/// <summary>단축키 → 아이템 복사 → 검색 → 시세 창 표시를 잇는다.</summary>
/// <param name="updateSettings">설정 하나를 바꿔 저장한다 (시세표 정렬, 고른 서버).</param>
internal sealed class PriceCheckController(HotkeyManager hotkeys, Action<Action<AppSettings>> updateSettings) : IDisposable
{
    /// <summary>"카카오 시세 받기"를 다시 누를 수 있기까지의 시간. 거래소 요청 제한을 아끼려는 것.</summary>
    private static readonly TimeSpan CollectCooldown = TimeSpan.FromMinutes(5);

    private CurrencyTableWindow? tableWindow;
    private SearchWindow? searchWindow;
    private ItemSearchService? search;
    private KakaoPriceBook? kakaoBook;
    private CancellationTokenSource? collecting;
    private KakaoCollectProgress? collectProgress;
    private string? collectMessage;
    private DateTimeOffset collectStarted;
    private DateTimeOffset lastCollect = DateTimeOffset.MinValue;
    private AppSettings settings = new();
    private TradeApiClient? api;
    private NinjaPriceClient? ninja;
    private TradeDataStore? store;
    private PriceCheckService? service;
    private PriceWindow? window;
    private CancellationTokenSource? running;
    private int? escapeHotkeyId;
    private int? enterHotkeyId;

    /// <summary>지금 하는 시세 확인. 요청 제한이 풀리기를 기다리는 동안에는 새 시세 확인이 이것을 대신할 수 있다.</summary>
    private RequestWait? checking;

    /// <summary>거래소가 인터넷 주소마다 세는 요청 횟수. 설정을 바꿔 다시 만들어도 이어서 센다.</summary>
    private readonly Dictionary<GameServer, RateLimiter> limiters = [];
    private PriceCheckPlan? lastPlan;

    public void Apply(AppSettings newSettings)
    {
        settings = newSettings.Clone();
        collecting?.Cancel();
        api?.Dispose();
        ninja?.Dispose();

        var server = ServerInfo.For(settings.Server);
        var userAgent = App.UserAgent(settings.Contact);
        if (!limiters.TryGetValue(settings.Server, out var limiter))
        {
            limiters[settings.Server] = limiter = TradeApiClient.CreateLimiter();
        }

        api = new TradeApiClient(server, userAgent, limiter: limiter, log: Log.Write);

        // 화폐와 고유 아이템은 두 서버 모두 거래소에 묻기 전에 시세표 값을 먼저 보여 준다. 거래소 검색 횟수를 아끼려는 것이다.
        ninja = new NinjaPriceClient(userAgent, AppPaths.CacheDirectory, log: Log.Write);
        ninja.Use(settings.ToOptions().League);

        // 카카오 서버 화폐 시세는 직접 모은다 (버튼으로 받기 + 평소 시세 확인 결과).
        if (kakaoBook is not null)
        {
            kakaoBook.Changed -= OnKakaoPricesChanged;
        }

        kakaoBook = null;
        if (server.Server == GameServer.Kakao)
        {
            kakaoBook = new KakaoPriceBook(AppPaths.CacheDirectory, log: Log.Write);
            kakaoBook.Use(settings.ToOptions().League);
            kakaoBook.Changed += OnKakaoPricesChanged;
        }

        store = new TradeDataStore(api, AppPaths.CacheDirectory);
        service = new PriceCheckService(api, store, ninja, kakaoPrices: kakaoBook);
        search = new ItemSearchService(api, store, ninja, Log.Write);
        if (tableWindow is not null)
        {
            _ = RefreshTableAsync();
        }

        if (searchWindow is not null)
        {
            _ = UseSearchAsync(searchWindow);
        }

        // 첫 검색이 빠르도록 거래소 데이터를 미리 받아 둔다.
        _ = WarmUpAsync(store);
    }

    /// <summary>
    /// 요청 방식(User-Agent, HTTP 버전)별로 거래소 응답 시간을 잰다. 마지막으로 본 아이템의 검색 조건을 쓰고,
    /// 없으면 조건 없는 검색을 쓴다.
    /// </summary>
    public Task<IReadOnlyList<DiagnosticResult>> RunDiagnosticsAsync()
    {
        var options = settings.ToOptions();
        var body = lastPlan is { Mode: PriceCheckMode.Search } plan
            ? TradeQueryBuilder.BuildSearch(plan)
            : new JsonObject
            {
                ["query"] = new JsonObject { ["status"] = new JsonObject { ["option"] = "online" } },
                ["sort"] = new JsonObject { ["price"] = "asc" },
            };

        return TradeDiagnostics.RunAsync(ServerInfo.For(settings.Server), App.UserAgent(settings.Contact), options.League, body, Log.Write);
    }

    public async Task RefreshDataAsync()
    {
        if (store is not null)
        {
            await store.GetCatalogAsync(forceRefresh: true);
        }

        if (ninja is not null)
        {
            await ninja.RefreshAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 화폐 시세표 단축키를 눌렀을 때. 시세표가 앞에 있으면 닫고, 아니면 연다.
    /// "POE2 창이 앞에 있을 때만" 설정이 켜져 있으면 게임이나 이 프로그램 창이 앞에 있을 때만 동작한다.
    /// </summary>
    public async Task OnCurrencyTableHotkeyAsync()
    {
        if (tableWindow is { IsActive: true } open)
        {
            open.Close();
            return;
        }

        var ours = Application.Current.Windows.OfType<Window>().Any(window => window.IsActive);
        if (settings.OnlyWhenGameFocused && !ours && !GameWindow.IsForeground())
        {
            Log.Write($"[단축키] 화폐 시세표: 앞 창이 POE2가 아니라 무시: {GameWindow.Describe().Summary}");
            return;
        }

        await OpenCurrencyTableAsync();
    }

    /// <summary>화폐 시세표 창을 연다. 이미 열려 있으면 앞으로 가져온다.</summary>
    public async Task OpenCurrencyTableAsync()
    {
        if (ninja is null || store is null)
        {
            return;
        }

        if (tableWindow is null || !tableWindow.IsLoaded)
        {
            tableWindow = new CurrencyTableWindow(settings.CurrencyTableSort, settings.CurrencyTableDescending);
            tableWindow.SortChanged += (key, descending) =>
            {
                settings.CurrencyTableSort = key;
                settings.CurrencyTableDescending = descending;
                updateSettings(saved =>
                {
                    saved.CurrencyTableSort = key;
                    saved.CurrencyTableDescending = descending;
                });
            };
            tableWindow.SourceChanged += kakao =>
            {
                settings.CurrencyTableKakao = kakao;
                updateSettings(saved => saved.CurrencyTableKakao = kakao);
                _ = RefreshTableAsync();
            };
            tableWindow.CollectRequested += () => _ = CollectKakaoAsync();
            tableWindow.Closed += (_, _) => tableWindow = null;
            tableWindow.Show();
        }

        tableWindow.Activate();
        await RefreshTableAsync();
    }

    /// <summary>거래소 검색 단축키를 눌렀을 때. 창이 앞에 있으면 닫고, 아니면 연다.</summary>
    public async Task OnSearchHotkeyAsync()
    {
        if (searchWindow is { IsActive: true } open)
        {
            open.Close();
            return;
        }

        var ours = Application.Current.Windows.OfType<Window>().Any(window => window.IsActive);
        if (settings.OnlyWhenGameFocused && !ours && !GameWindow.IsForeground())
        {
            Log.Write($"[단축키] 거래소 검색: 앞 창이 POE2가 아니라 무시: {GameWindow.Describe().Summary}");
            return;
        }

        await OpenSearchAsync();
    }

    /// <summary>거래소 검색 창을 연다. 이미 열려 있으면 앞으로 가져온다.</summary>
    public async Task OpenSearchAsync()
    {
        if (search is null)
        {
            return;
        }

        if (searchWindow is not null)
        {
            searchWindow.Activate();
            return;
        }

        searchWindow = new SearchWindow();
        searchWindow.Closed += (_, _) => searchWindow = null;
        searchWindow.Show();
        searchWindow.Activate();
        await UseSearchAsync(searchWindow);
    }

    /// <summary>검색 창이 지금 고른 서버와 리그를 쓰게 한다.</summary>
    private async Task UseSearchAsync(SearchWindow target)
    {
        if (search is not { } current || ninja is null)
        {
            return;
        }

        // 묶음 판매 매물을 1개 값으로 바꿔 정렬할 환율과 화폐의 영어 이름. 카카오 거래소에도 해외 판매자의 매물이
        // 함께 나와 값이 서로 이어져 있으므로, 두 서버 모두 poe.ninja 환율을 쓴다.
        var league = settings.ToOptions().League;
        if (ninja.League != league)
        {
            ninja.Use(league);
        }

        try
        {
            await target.UseAsync(current, ServerInfo.For(settings.Server).DisplayName, league);
        }
        catch (Exception ex)
        {
            Log.Write($"[거래소 검색] 준비 실패: {ex}");
        }
    }

    /// <summary>시세표 창 내용을 지금 고른 서버로 다시 채운다. 해외 시세표가 오래됐으면 새로 받은 뒤 한 번 더 채운다.</summary>
    private async Task RefreshTableAsync()
    {
        if (tableWindow is not { } table || ninja is not { } client || store is null)
        {
            return;
        }

        var league = settings.ToOptions().League;
        if (client.League != league)
        {
            client.Use(league);
        }

        var catalog = await CatalogOrNullAsync(store);
        string Name(string id) => catalog?.CurrencyName(id) ?? id;
        var stale = client.FetchedAt is not { } at || DateTimeOffset.UtcNow - at >= NinjaPriceClient.RefreshAfter;

        Fill(table, catalog, Name, league, loading: stale);
        if (!stale)
        {
            return;
        }

        try
        {
            await client.EnsureFreshAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Write($"[시세표] 새로 받기 실패: {ex.Message}");
        }

        if (table.IsLoaded)
        {
            Fill(table, catalog, Name, league, loading: false);
        }
    }

    private void Fill(CurrencyTableWindow table, TradeCatalog? catalog, Func<string, string> name, string league, bool loading)
    {
        var kakaoServer = settings.Server == GameServer.Kakao;
        var ninjaRows = ninja?.CurrencyRows() ?? [];
        if (kakaoServer && settings.CurrencyTableKakao && kakaoBook is { } book)
        {
            table.SetContent(KakaoContent(book, ninjaRows, catalog, name, league));
        }
        else
        {
            var rows = ninjaRows.Select(row => CurrencyTableWindow.Row.International(row, KoreanOrEnglish(name(row.Id), row))).ToList();
            var age = ninja?.FetchedAt is { } at ? CurrencyTableWindow.Age(DateTimeOffset.UtcNow - at) + " 기준" : null;
            table.SetContent(new TableContent(
                rows,
                string.Join(" · ", new[] { "poe.ninja 해외 서버 평균", age, league, loading ? "새 시세 받는 중..." : null }.Where(part => part is not null)),
                KakaoMode: false,
                ShowSourceToggle: kakaoServer,
                InternationalNotice: kakaoServer,
                loading
                    ? "시세표를 받는 중입니다. 잠시만 기다려 주세요."
                    : $"시세표를 받지 못했습니다. 인터넷 연결을 확인하거나, poe.ninja에 이 리그({league})의 시세가 있는지 확인해 주세요.",
                "7일 변동"));
        }

        table.SetCollectState(collecting is not null, CollectStatus());
    }

    private static TableContent KakaoContent(KakaoPriceBook book, IReadOnlyList<CurrencyRow> ninjaRows, TradeCatalog? catalog, Func<string, string> name, string league)
    {
        // 아이콘, 영어 이름, 종류는 해외 시세표(poe.ninja)에서 빌려 온다. 가격은 모두 카카오 거래소 값이다.
        var byId = ninjaRows.GroupBy(row => row.Id).ToDictionary(group => group.Key, group => group.First());
        var prices = book.All;
        var divine = book.ExaltedPerUnit("divine");
        var now = DateTimeOffset.UtcNow;
        var rows = new List<CurrencyTableWindow.Row>();

        foreach (var (id, price) in prices)
        {
            byId.TryGetValue(id, out var info);
            var type = info?.Type ?? catalog?.FindExchangeById(id)?.Category ?? "Currency";
            var age = now - price.CheckedAt;
            var how = price.Source == KakaoPriceBook.FromButton ? "'카카오 시세 받기'로 받음" : "단축키로 확인한 값";
            rows.Add(new CurrencyTableWindow.Row(
                KoreanOrEnglish(name(id), info) is var shown && shown != id ? shown : info?.EnglishName ?? id,
                info?.EnglishName ?? id,
                CurrencyTableWindow.TypeLabel(type),
                info?.Icon,
                price.ExaltedValue,
                divine is > 0 ? price.ExaltedValue / divine.Value : null,
                new CurrencyTableWindow.LastCell(
                    CurrencyTableWindow.Age(age),
                    -age.TotalMinutes,
                    0,
                    $"{price.CheckedAt.ToLocalTime():M월 d일 HH:mm} · {how} · 매물 {price.SampleSize}개 기준")));
        }

        // 기준 화폐인 엑잘티드도 넣어 디바인과의 비율을 볼 수 있게 한다.
        if (divine is > 0 && rows.Count > 0)
        {
            byId.TryGetValue("exalted", out var exalted);
            rows.Add(new CurrencyTableWindow.Row(
                KoreanOrEnglish(name("exalted"), exalted),
                exalted?.EnglishName ?? "Exalted Orb",
                CurrencyTableWindow.TypeLabel("Currency"),
                exalted?.Icon,
                1,
                1 / divine.Value,
                new CurrencyTableWindow.LastCell("기준", 0, 0, "모든 가격은 엑잘티드 오브 1개 기준입니다.")));
        }

        var newest = prices.Count == 0 ? (DateTimeOffset?)null : prices.Values.Max(price => price.CheckedAt);
        return new TableContent(
            rows,
            string.Join(" · ", new[]
            {
                "카카오 거래소 직접 확인",
                prices.Count == 0 ? null : $"{prices.Count}개",
                newest is { } at ? "마지막 " + CurrencyTableWindow.Age(now - at) : null,
                league,
            }.Where(part => part is not null)),
            KakaoMode: true,
            ShowSourceToggle: true,
            InternationalNotice: false,
            "아직 모은 카카오 시세가 없습니다.\n위의 '카카오 시세 받기'를 누르거나, 게임에서 화폐에 단축키를 쓰면 여기에 쌓입니다.",
            "받은 때");
    }

    private static string KoreanOrEnglish(string name, CurrencyRow? row) =>
        string.IsNullOrWhiteSpace(name) || (row is not null && name == row.Id) ? row?.EnglishName ?? name : name;

    /// <summary>카카오 거래소에서 주요 화폐 시세를 차례로 받는다. 창을 닫아도 계속 받는다.</summary>
    private async Task CollectKakaoAsync()
    {
        if (collecting is not null || api is not { } client || store is not { } dataStore || kakaoBook is not { } book)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - lastCollect < CollectCooldown)
        {
            var left = Math.Max(1, (int)Math.Ceiling((CollectCooldown - (now - lastCollect)).TotalMinutes));
            collectMessage = $"방금 받았습니다. 거래소 요청 제한을 아끼려고 {left}분 뒤에 다시 받을 수 있어요.";
            UpdateCollectState();
            return;
        }

        collecting = new CancellationTokenSource();
        lastCollect = now;
        collectStarted = now;
        collectMessage = null;
        collectProgress = null;
        UpdateCollectState();

        var league = settings.ToOptions().League;
        var progress = new Progress<KakaoCollectProgress>(report =>
        {
            collectProgress = report;
            UpdateCollectState();
        });
        try
        {
            var catalog = await dataStore.GetCatalogAsync(cancellationToken: collecting.Token);
            var guide = (ninja?.CurrencyRows() ?? []).GroupBy(row => row.Id).ToDictionary(group => group.Key, group => group.First().ExaltedValue);
            var saved = await KakaoPriceCollector.CollectAsync(
                client, catalog, book, league, id => guide.TryGetValue(id, out var value) ? value : null,
                progress, Log.Write, cancellationToken: collecting.Token);
            var took = DateTimeOffset.UtcNow - collectStarted;
            collectMessage = $"다 받았습니다. {saved}개 저장 ({(int)took.TotalMinutes}분 {took.Seconds}초 걸림)";
        }
        catch (RateLimitedException ex)
        {
            collectMessage = $"거래소 요청 제한 때문에 멈췄습니다. 받은 것까지는 저장됐어요. {Math.Ceiling(ex.RetryAfter.TotalMinutes):0}분 뒤에 다시 눌러 주세요.";
        }
        catch (OperationCanceledException)
        {
            collectMessage = "받기를 멈췄습니다. 받은 것까지는 저장됐어요.";
        }
        catch (Exception ex)
        {
            Log.Write($"[카카오 시세] 받기 실패: {ex}");
            collectMessage = $"받지 못했습니다: {ex.Message}";
        }
        finally
        {
            collecting = null;
            collectProgress = null;
            UpdateCollectState();
        }
    }

    private string? CollectStatus()
    {
        if (collecting is not null)
        {
            if (collectProgress is not { } progress)
            {
                return "카카오 시세 받기 준비 중...";
            }

            // 지금은 카카오 거래소가 요청마다 15~19초 걸리고, 요청 사이를 6초 띄운다.
            var left = Math.Max(1, (int)Math.Ceiling((progress.Total - progress.Done) * 23 / 60.0));
            return $"받는 중 {Math.Min(progress.Done + 1, progress.Total)}/{progress.Total} · {progress.Current} · 남은 시간 약 {left}분 · 그동안 게임과 시세 확인은 그대로 쓸 수 있어요";
        }

        return collectMessage;
    }

    private void UpdateCollectState() => tableWindow?.SetCollectState(collecting is not null, CollectStatus());

    private void OnKakaoPricesChanged()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (tableWindow is not null)
            {
                _ = RefreshTableAsync();
            }
        });
    }

    /// <summary>거래소 데이터(화폐 이름, 카카오는 한글). 못 받았으면 null이고 영어 이름을 쓴다.</summary>
    private static async Task<TradeCatalog?> CatalogOrNullAsync(TradeDataStore dataStore)
    {
        try
        {
            return await dataStore.GetCatalogAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"[시세표] 화폐 이름을 거래소 데이터에서 찾지 못해 영어 이름을 씁니다: {ex.Message}");
            return null;
        }
    }

    public async Task OnHotkeyAsync()
    {
        if (IsBusy || service is null)
        {
            Log.Write(IsBusy ? "[단축키] 이전 조회가 아직 진행 중이라 무시" : "[단축키] 아직 준비되지 않아 무시(리그 설정 확인)");
            return;
        }

        if (settings.OnlyWhenGameFocused && !GameWindow.IsForeground())
        {
            Log.Write($"[단축키] 앞 창이 POE2가 아니라 무시: {GameWindow.Describe().Summary}");
            return;
        }

        // 요청 제한이 풀리기를 기다리던 이전 시세 확인은 여기서 그만둔다.
        running?.Cancel();
        var mine = checking = new RequestWait();
        try
        {
            var gameHandle = NativeMethods.GetForegroundWindow();
            var copy = await ItemCopier.CopyHoveredItemAsync(settings.AdvancedCopy);
            var popup = ShowWindow(gameHandle);
            UnregisterEnter();
            if (copy.Text is not { } text)
            {
                popup.ShowMessage("아이템을 복사하지 못했습니다", copy.FailureHint ?? "게임 안에서 아이템에 마우스를 올린 채로 단축키를 눌러 주세요.");
                return;
            }

            popup.ShowMessage("아이템을 읽는 중", "거래소 데이터를 준비하고 있습니다...");
            running?.Cancel();
            running = new CancellationTokenSource();
            var token = running.Token;

            PriceCheckPlan plan;
            try
            {
                var planWatch = System.Diagnostics.Stopwatch.StartNew();
                plan = await service.PlanAsync(text, settings.ToOptions(), token);
                Log.Write($"[계획] {plan.Mode}, 걸린 시간 {planWatch.ElapsedMilliseconds}ms, 켠 옵션 {plan.Stats.Count(s => s.Enabled)}개, 못 찾은 옵션 {plan.UnmatchedMods.Count}개");
            }
            catch (ItemParseException ex)
            {
                popup.ShowMessage("시세를 볼 수 없는 아이템입니다", ex.Message);
                return;
            }
            catch (TradeApiException ex)
            {
                popup.ShowMessage("거래소 데이터를 받지 못했습니다", ex.Message);
                return;
            }

            await ShowPlanAsync(popup, plan, token, mine);
        }
        catch (OperationCanceledException)
        {
            // 새 검색이 시작되어 이전 검색을 멈췄다.
        }
        catch (Exception ex)
        {
            Log.Write($"시세 확인 중 오류: {ex}");
            window?.ShowError($"알 수 없는 오류가 났습니다. 기록 폴더의 log.txt를 확인하세요. ({ex.Message})");
        }
        finally
        {
            if (checking == mine)
            {
                checking = null;
            }
        }
    }

    /// <summary>
    /// 시세 확인이 진행 중인지. 이미 보낸 검색은 끝나기를 기다리지만, 요청 제한 때문에 아직 보내지 않은 것은 새 시세 확인으로 바꿔도 된다.
    /// </summary>
    private bool IsBusy => checking is { Until: null };

    /// <summary>빌드 찾기의 "시세 보기". 게임에서 복사하지 않고 이름이나 옵션으로 시세를 찾는다. maxLevel은 찰 수 있는 레벨이다.</summary>
    public async Task ShowBuildPriceAsync(BuildPrice price, int? maxLevel)
    {
        if (IsBusy || service is null)
        {
            return;
        }

        var mine = checking = new RequestWait();
        try
        {
            var popup = ShowWindow(IntPtr.Zero);
            UnregisterEnter();
            var name = price.Item?.NameFor(ServerInfo.For(settings.Server).Language) ?? price.Label;
            popup.ShowMessage(name, "거래소 데이터를 준비하고 있습니다...");
            running?.Cancel();
            running = new CancellationTokenSource();
            var token = running.Token;
            if (string.IsNullOrEmpty(settings.League))
            {
                popup.ShowMessage(name, "먼저 설정에서 서버와 리그를 골라 주세요.");
                return;
            }

            var plan = await service.PlanForAsync(price, maxLevel, settings.ToOptions(), token);
            if (plan is null)
            {
                Log.Write($"[빌드] 거래소 데이터에 '{name}'이 없음");
                popup.ShowMessage(name, "거래소에서 이 아이템을 찾지 못했습니다. 트레이 메뉴의 '거래소 데이터 새로 받기'를 누른 뒤 다시 해 보세요.");
                return;
            }

            await ShowPlanAsync(popup, plan, token, mine);
        }
        catch (TradeApiException ex)
        {
            window?.ShowMessage("거래소 데이터를 받지 못했습니다", ex.Message);
        }
        catch (OperationCanceledException)
        {
            // 새 검색이 시작되어 이전 검색을 멈췄다.
        }
        catch (Exception ex)
        {
            Log.Write($"[빌드] 시세 보기 중 오류: {ex}");
            window?.ShowError($"알 수 없는 오류가 났습니다. 기록 폴더의 log.txt를 확인하세요. ({ex.Message})");
        }
        finally
        {
            if (checking == mine)
            {
                checking = null;
            }
        }
    }

    /// <summary>검색 계획을 시세 창에 보여 주고, 바로 찾을지 Enter를 기다릴지 정한다.</summary>
    private async Task ShowPlanAsync(PriceWindow popup, PriceCheckPlan plan, CancellationToken token, RequestWait wait)
    {
        if (service is null)
        {
            return;
        }

        lastPlan = plan;
        popup.ShowPlan(plan);
        var instant = await service.GetInstantAsync(plan, token);
        var searchNow = PriceCheckService.ShouldSearchImmediately(plan, instant, settings.AutoSearchRareAndMagic);
        Log.Write($"[즉시] 시세표 {(instant.Reference is null ? "없음" : "있음")}, 최근 결과 {(instant.Cached is null ? "없음" : "있음")}, 바로 검색 {(searchNow ? "예" : "아니오")}");

        if (instant.Cached is { } cached)
        {
            popup.ShowResult(cached);
        }
        else if (searchNow)
        {
            await RunAsync(popup, plan, token, useCache: true, wait);
        }
        else
        {
            popup.ShowReady(instant);
            RegisterEnter();
        }
    }

    private async Task RunAsync(PriceWindow popup, PriceCheckPlan plan, CancellationToken token, bool useCache, RequestWait wait)
    {
        if (service is null)
        {
            return;
        }

        UnregisterEnter();
        popup.ShowSearching(wait);
        try
        {
            if (plan.Mode == PriceCheckMode.Search)
            {
                var used = plan.Stats.Where(stat => stat.Enabled).Select(stat => $"{stat.Match.Stat.Id}{(stat.Min is { } min ? $" {min} 이상" : string.Empty)}");
                Log.Write($"[검색 조건] 베이스 {(plan.UseBaseType ? "같게" : "상관없음")}, 아이템 레벨 {(plan.UseItemLevel ? "이상" : "상관없음")}, 옵션: {string.Join(", ", used)}");
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = await service.RunAsync(plan, token, useCache, wait);
            Log.Write($"[검색] 완료 {watch.ElapsedMilliseconds}ms{(result.CachedAt is null ? "" : " (최근 결과 다시 씀)")}");
            popup.ShowResult(result);
        }
        catch (TradeApiException ex)
        {
            Log.Write($"거래소 오류: {ex.Message}");
            popup.ShowError(ex.Message);
        }
    }

    private PriceWindow ShowWindow(IntPtr gameHandle)
    {
        if (window is null || !window.IsLoaded)
        {
            window = new PriceWindow { Allowance = plan => api?.GetAllowance(plan.Mode == PriceCheckMode.Exchange) };
            window.CurrencyTableRequested += () => _ = OpenCurrencyTableAsync();
            window.SearchRequested += async (plan, useCache) =>
            {
                if (window is not { } current)
                {
                    return;
                }

                running?.Cancel();
                running = new CancellationTokenSource();
                try
                {
                    await RunAsync(current, plan, running.Token, useCache, new RequestWait());
                }
                catch (OperationCanceledException)
                {
                }
            };
            window.Closed += (_, _) =>
            {
                running?.Cancel();
                UnregisterEscape();
                UnregisterEnter();
                window = null;
            };
        }

        Place(window, gameHandle);
        if (!window.IsVisible)
        {
            window.Show();
        }

        RegisterEscape();
        return window;
    }

    /// <summary>
    /// 게임 화면에서 인벤토리는 오른쪽, 창고는 왼쪽 패널에 뜬다. 패널 너비는 게임 화면 높이에 비례한다
    /// (800x600에서 370px, Exiled Exchange 2와 같은 계산). 마우스가 인벤토리 위면 패널 왼쪽 가장자리에,
    /// 창고 위면 오른쪽 가장자리에 붙인다. 그 밖이거나 설정이 "커서 옆"이면 마우스 옆에 띄운다.
    /// </summary>
    private void Place(PriceWindow popup, IntPtr gameHandle)
    {
        const double PanelWidthPerHeight = 370.0 / 600.0;
        NativeMethods.GetCursorPos(out var cursor);
        var toDip = hotkeys.Source.CompositionTarget.TransformFromDevice;
        var point = toDip.Transform(new Point(cursor.X, cursor.Y));
        var width = popup.Width;
        var height = double.IsNaN(popup.ActualHeight) || popup.ActualHeight < 100 ? 420 : popup.ActualHeight;

        if (settings.PopupPosition == PopupPosition.Inventory && TryGetGameArea(gameHandle, out var game))
        {
            var topLeft = toDip.Transform(new Point(game.Left, game.Top));
            var bottomRight = toDip.Transform(new Point(game.Right, game.Bottom));
            var panel = (bottomRight.Y - topLeft.Y) * PanelWidthPerHeight;
            double? left = point.X >= bottomRight.X - panel ? bottomRight.X - panel - width
                : point.X <= topLeft.X + panel ? topLeft.X + panel
                : null;

            if (left is { } dockedLeft)
            {
                popup.Left = Math.Max(topLeft.X, dockedLeft);
                popup.TopLimit = topLeft.Y;
                popup.BottomLimit = bottomRight.Y;
                popup.Top = Math.Max(topLeft.Y, Math.Min(point.Y - 60, bottomRight.Y - height));
                return;
            }
        }

        var screen = Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)).WorkingArea;
        var screenTopLeft = toDip.Transform(new Point(screen.Left, screen.Top));
        var screenBottomRight = toDip.Transform(new Point(screen.Right, screen.Bottom));
        var nearLeft = point.X + 24;
        if (nearLeft + width > screenBottomRight.X)
        {
            nearLeft = point.X - width - 24;
        }

        popup.Left = Math.Max(screenTopLeft.X, nearLeft);
        popup.TopLimit = screenTopLeft.Y;
        popup.BottomLimit = screenBottomRight.Y;
        popup.Top = Math.Max(screenTopLeft.Y, Math.Min(point.Y - 40, screenBottomRight.Y - height));
    }

    /// <summary>게임 창의 화면 안쪽(제목 표시줄 제외) 영역을 화면 좌표(픽셀)로 구한다.</summary>
    private static bool TryGetGameArea(IntPtr handle, out NativeMethods.RECT area)
    {
        area = default;
        if (handle == IntPtr.Zero || !GameWindow.IsGameWindow(handle) || !NativeMethods.GetClientRect(handle, out var client))
        {
            return false;
        }

        var origin = new NativeMethods.POINT();
        if (!NativeMethods.ClientToScreen(handle, ref origin) || client.Right <= 0 || client.Bottom <= 0)
        {
            return false;
        }

        area = new NativeMethods.RECT
        {
            Left = origin.X,
            Top = origin.Y,
            Right = origin.X + client.Right,
            Bottom = origin.Y + client.Bottom,
        };
        return true;
    }

    private void RegisterEscape()
    {
        if (escapeHotkeyId is not null)
        {
            return;
        }

        try
        {
            escapeHotkeyId = hotkeys.Register(new Hotkey(ModifierKeys.None, Key.Escape), () =>
            {
                // 시세표를 보고 있으면 시세표부터 닫는다.
                if (tableWindow is { IsActive: true } table)
                {
                    table.Close();
                }
                else if (searchWindow is { IsActive: true } open)
                {
                    open.HandleEscape();
                }
                else
                {
                    window?.Close();
                }
            });
        }
        catch (InvalidOperationException ex)
        {
            Log.Write(ex.Message);
        }
    }

    /// <summary>
    /// 검색을 기다리는 동안만 Enter를 단축키로 잡는다. 시세 창은 게임의 포커스를 뺏지 않아서
    /// 창 안의 키 입력으로는 Enter를 받을 수 없다. 검색을 시작하거나 창이 닫히면 바로 놓아 준다.
    /// </summary>
    private void RegisterEnter()
    {
        if (enterHotkeyId is not null)
        {
            return;
        }

        try
        {
            enterHotkeyId = hotkeys.Register(new Hotkey(ModifierKeys.None, Key.Enter), () =>
            {
                if (searchWindow is { IsActive: true } open)
                {
                    open.HandleEnter();
                }
                else if (window is { } current && tableWindow is not { IsActive: true })
                {
                    _ = current.RequestSearchAsync();
                }
            });
        }
        catch (InvalidOperationException ex)
        {
            Log.Write(ex.Message);
        }
    }

    private void UnregisterEnter()
    {
        if (enterHotkeyId is { } id)
        {
            hotkeys.Unregister(id);
            enterHotkeyId = null;
        }
    }

    private void UnregisterEscape()
    {
        if (escapeHotkeyId is { } id)
        {
            hotkeys.Unregister(id);
            escapeHotkeyId = null;
        }
    }

    private static async Task WarmUpAsync(TradeDataStore dataStore)
    {
        try
        {
            await dataStore.GetCatalogAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"거래소 데이터 미리 받기 실패: {ex.Message}");
        }
    }

    public void Dispose()
    {
        running?.Cancel();
        UnregisterEscape();
        UnregisterEnter();
        collecting?.Cancel();
        tableWindow?.Close();
        searchWindow?.Close();
        api?.Dispose();
        ninja?.Dispose();
    }
}
