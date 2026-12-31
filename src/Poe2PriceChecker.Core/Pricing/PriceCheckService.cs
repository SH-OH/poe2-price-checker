using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;
using Poe2PriceChecker.Core.Valuables;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>매물 하나.</summary>
/// <param name="Detail">거래소 검색 창의 아이템 칸처럼 보여 줄 옵션, 소켓, 판매자.</param>
public sealed record PriceListing(
    double Amount,
    string CurrencyId,
    string CurrencyName,
    string? Seller,
    bool IsOnline,
    bool IsAfk,
    DateTimeOffset? Indexed,
    double? ItemAmount = null,
    int? Stock = null,
    MarketListing? Detail = null)
{
    /// <summary>환전 매물에서 아이템 1개당 가격.</summary>
    public double UnitPrice => ItemAmount is > 0 ? Amount / ItemAmount.Value : Amount;
}

public sealed class PriceCheckResult
{
    public required PriceCheckMode Mode { get; init; }
    public required int Total { get; init; }
    public required IReadOnlyList<PriceListing> Listings { get; init; }
    public Uri? TradePage { get; init; }
    public NinjaReference? Reference { get; init; }
    public string? ReferenceCurrencyName { get; init; }

    /// <summary>최근 같은 검색 결과를 다시 쓴 경우, 그 검색을 한 시각.</summary>
    public DateTimeOffset? CachedAt { get; init; }

    /// <summary>거래소가 로그인하지 않은 사람에게 매물을 보여 주지 않아 시세표 값(Reference)만 있는지.</summary>
    public bool NeedsLogin { get; init; }

    /// <summary>검색한 매물 종류(securable, online, any).</summary>
    public string Status { get; init; } = ListingStatus.Securable;

    /// <summary>"보통 얼마"와 "가장 싼 매물" 결론. 매물이 없으면 null.</summary>
    public PriceSummary? Summary { get; init; }

    /// <summary>팔 때 올릴 만한 가격. 게임에서 복사한 아이템에만 있다. 화폐류는 대신 Reference(화폐 거래소 평균)를 쓴다.</summary>
    public SellPrice? Sell { get; init; }

    /// <summary>
    /// Sell(없으면 Summary)을 다른 화폐로 바꾼 값. 엑잘티드가 아니면 엑잘티드로, 1 디바인이 넘는 엑잘티드는 디바인으로 바꾼다.
    /// 환율을 모르거나 바꿀 필요가 없으면 null.
    /// </summary>
    public NinjaReference? Converted { get; init; }

    /// <summary>Converted의 화폐 이름.</summary>
    public string? ConvertedCurrencyName { get; init; }

    /// <summary>
    /// 추천 판매가를 읽기 쉬운 큰 화폐로 바꾼 값. 1 디바인 이상이면 디바인, 1 카오스 이상이면 카오스다.
    /// 이미 그 화폐이거나, 1 카오스가 안 되거나, 환율을 모르면 null이고 원래 화폐 그대로 보여 준다.
    /// </summary>
    public NinjaReference? Shown { get; init; }

    /// <summary>Shown의 화폐 이름.</summary>
    public string? ShownCurrencyName { get; init; }

    /// <summary>매물은 받았지만 추천 판매가를 정하려고 매물을 더 받는 중인 중간 결과. 곧 완성된 결과가 이어서 온다.</summary>
    public bool SellPending { get; init; }

    /// <summary>Sell의 화폐 이름.</summary>
    public string? SellCurrencyName { get; init; }

    /// <summary>Summary의 보통 가격 화폐 이름.</summary>
    public string? SummaryCurrencyName { get; init; }

    /// <summary>
    /// 거래소는 찾은 매물이 아주 많으면 100,000에서 세기를 멈춘다. 그래서 100,000은 "100,000개 이상"이다.
    /// 예전에는 10,000이었고, 2026-12-31에 카카오에서 늘어난 것을 확인했다.
    /// </summary>
    public const int TotalCap = 100_000;

    public bool TotalIsCapped => Total >= TotalCap;
}

/// <summary>단축키를 누르자마자 보여 줄 수 있는 것. 시세표 가격과 최근 같은 검색 결과.</summary>
public sealed record InstantPrice(NinjaReference? Reference, string? ReferenceCurrencyName, PriceCheckResult? Cached);

/// <summary>거래소가 검색에 답한 것. 거래소 검색 창이 이어받아 같은 검색을 다시 하지 않게 한다.</summary>
public sealed record EarlierSearch(DateTimeOffset At, SearchResponse? Items = null, ExchangeResponse? Exchange = null);

/// <summary>클립보드 텍스트를 받아 검색 계획을 세우고 거래소에서 시세를 가져온다.</summary>
public sealed class PriceCheckService(
    TradeApiClient api,
    TradeDataStore store,
    NinjaPriceClient? ninja = null,
    TimeProvider? clock = null,
    Func<ValuableCatalog>? valuables = null)
{
    public const int ListingsToShow = 10;

    /// <summary>같은 조건의 검색 결과를 다시 쓰는 시간.</summary>
    public static readonly TimeSpan ResultCacheDuration = TimeSpan.FromMinutes(5);

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, (DateTimeOffset At, PriceCheckResult Result)> results = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EarlierSearch> searches = new(StringComparer.Ordinal);
    private readonly Lock resultsGate = new();

    public ServerInfo Server => api.Server;

    /// <param name="memory">마지막에 고른 체크. 없으면 처음 값으로 찾는다.</param>
    /// <param name="seen">방금 본 아이템들의 계획. 같은 아이템이면 그때 고친 옵션 체크를 이어 쓴다.</param>
    public async Task<PriceCheckPlan> PlanAsync(
        string clipboardText, PriceCheckOptions options, CancellationToken cancellationToken = default, FilterMemory? memory = null, IEnumerable<PriceCheckPlan>? seen = null)
    {
        var item = ItemParser.Parse(clipboardText);
        if (item.Language != api.Server.Language)
        {
            throw new ItemParseException(api.Server.Server == GameServer.Kakao
                ? "영어로 된 아이템입니다. 설정에서 '사용하는 게임'을 '해외 (영어)'로 바꾸세요."
                : "한국어로 된 아이템입니다. 설정에서 '사용하는 게임'을 '카카오 (한국어)'로 바꾸세요.");
        }

        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var strings = item.Language == GameLanguage.Korean ? ClientStrings.Korean : ClientStrings.English;
        var plan = PriceCheckPlanner.Create(item, catalog, strings, options, valuables?.Invoke());
        plan.NoteStart();
        memory?.Apply(plan);
        if (seen?.FirstOrDefault(earlier => earlier.Item.RawText == item.RawText) is { } same)
        {
            plan.ReuseOptions(same);
        }

        return Fitted(plan)!;
    }

    /// <summary>비싼 아이템 목록에서 고른 것의 검색 계획. 거래소 데이터에 그 이름이 없으면 null.</summary>
    public async Task<PriceCheckPlan?> PlanForAsync(ValuableItem item, PriceCheckOptions options, CancellationToken cancellationToken = default) =>
        Fitted(PriceCheckPlanner.CreateFor(item, await store.GetCatalogAsync(cancellationToken: cancellationToken), api.Server.Language, options));

    /// <summary>빌드 찾기에서 고른 것의 검색 계획. 거래소 데이터에 그 이름이 없으면 null.</summary>
    public async Task<PriceCheckPlan?> PlanForAsync(BuildPrice price, int? maxLevel, PriceCheckOptions options, CancellationToken cancellationToken = default)
    {
        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var language = api.Server.Language;
        return Fitted(PriceCheckPlanner.CreateFor(price, maxLevel, catalog, language == GameLanguage.Korean ? ClientStrings.Korean : ClientStrings.English, language, options));
    }

    /// <summary>거래소가 받는 조건 수를 이미 알면 처음부터 거기에 맞춘다.</summary>
    private PriceCheckPlan? Fitted(PriceCheckPlan? plan)
    {
        if (plan is not null)
        {
            PlanFitter.Fit(plan, api.QueryLimit);
        }

        return plan;
    }

    /// <summary>
    /// 시세표 가격과 5분 안의 같은 검색 결과를 찾는다. 거래소에 요청하지 않는다.
    /// </summary>
    public async Task<InstantPrice> GetInstantAsync(PriceCheckPlan plan, CancellationToken cancellationToken = default)
    {
        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var reference = FindReference(plan, catalog);
        return new InstantPrice(
            reference,
            reference is null ? null : catalog.CurrencyName(reference.CurrencyId),
            FindCached(plan));
    }

    /// <summary>5분 안의 같은 검색 결과. 초당 물리 피해로도 찾았던 무기면 그때 고른 쪽을 돌려주고 plan도 거기에 맞춘다.</summary>
    private PriceCheckResult? FindCached(PriceCheckPlan plan)
    {
        if (TryGetCached(CacheKey(plan)) is not { } first || !PhysicalDps.ShouldTry(plan, first))
        {
            return TryGetCached(CacheKey(plan));
        }

        var undo = PhysicalDps.Switch(plan);
        PlanFitter.Fit(plan, api.QueryLimit);
        var second = TryGetCached(CacheKey(plan));
        if (second is not null && PhysicalDps.IsBetter(second, first))
        {
            return second;
        }

        undo();
        return second is null ? null : first;
    }

    /// <summary>
    /// 거래소에서 시세를 찾는다. useCache가 true면 5분 안의 같은 검색 결과를 먼저 쓴다.
    /// </summary>
    /// <param name="onListings">
    /// 추천 판매가를 정하는 데 매물이 더 필요하면, 더 받기 전에 먼저 받은 매물로 부른다(SellPending이 true). 필요 없으면 부르지 않는다.
    /// </param>
    public async Task<PriceCheckResult> RunAsync(
        PriceCheckPlan plan, CancellationToken cancellationToken = default, bool useCache = true, RequestWait? wait = null, Action<PriceCheckResult>? onListings = null)
    {
        var first = await RunOnceAsync(plan, cancellationToken, useCache, wait, onListings);
        if (!PhysicalDps.ShouldTry(plan, first))
        {
            return first;
        }

        var undo = PhysicalDps.Switch(plan);
        try
        {
            // 이미 답이 있으므로, 요청 제한에 닿았으면 기다리지 않고 처음 찾은 것을 쓴다.
            var second = await RunOnceAsync(plan, cancellationToken, useCache, null, null);
            if (PhysicalDps.IsBetter(second, first))
            {
                return second;
            }
        }
        catch (TradeApiException) when (!cancellationToken.IsCancellationRequested)
        {
        }

        undo();
        return first;
    }

    private async Task<PriceCheckResult> RunOnceAsync(
        PriceCheckPlan plan, CancellationToken cancellationToken, bool useCache, RequestWait? wait, Action<PriceCheckResult>? onListings)
    {
        PlanFitter.Fit(plan, api.QueryLimit);
        var key = CacheKey(plan);
        if (useCache && TryGetCached(key) is { } cached)
        {
            return cached;
        }

        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var reference = FindReference(plan, catalog);

        int total;
        List<PriceListing> listings;
        Uri? tradePage;
        SellPrice? sell = null;
        if (plan.Mode == PriceCheckMode.Exchange)
        {
            ExchangeResponse response;
            try
            {
                response = await api.ExchangeAsync(plan.League, TradeQueryBuilder.BuildExchange(plan), cancellationToken, wait);
            }
            catch (LoginRequiredException) when (ninja is not null)
            {
                // 매물은 볼 수 없어도 시세표에 있으면 그 값으로 답한다. 시세표를 아직 못 받았으면 받고 다시 찾는다.
                if (reference is null)
                {
                    await ninja.EnsureFreshAsync(cancellationToken);
                    reference = FindReference(plan, catalog);
                }

                if (reference is null)
                {
                    throw;
                }

                return ReferenceOnly(reference);
            }

            Keep(new EarlierSearch(clock.GetUtcNow(), Exchange: response));
            listings = ExchangeListings(response, catalog, ListingsToShow, ninja is null ? null : ninja.ExaltedPerUnit, plan.Item.DisplayName);
            total = response.Total;
            tradePage = string.IsNullOrEmpty(response.Id) ? null : api.Server.ExchangePage(plan.League, response.Id);
        }
        else
        {
            var (search, response) = await SearchFittedAsync(plan, wait, cancellationToken);
            key = CacheKey(plan);
            Keep(new EarlierSearch(clock.GetUtcNow(), Items: response));
            total = response.Total;
            tradePage = api.Server.SearchPage(plan.League, search);
            var seen = 0;
            var matched = new List<PriceListing>();
            do
            {
                matched.AddRange(await FetchListingsAsync(response, seen, wait));
                matched = KeepMatching(plan, matched);
                seen += ListingsToShow;
            }
            while (plan.CheckedHere != LocalChecks.None && matched.Count < ListingsToShow && seen < Math.Min(response.Result.Count, MostToCheck));

            if (plan.CheckedHere != LocalChecks.None && seen >= response.Total)
            {
                total = matched.Count;
            }

            listings = matched.Take(ListingsToShow).ToList();
            if (plan.Item.RawText.Length > 0 && !plan.SearchesWithOneMissing)
            {
                // 싼 매물이 모두 방금 올라온 것이면 더 비싸도 팔린다는 뜻이다. 어디서부터 쌓이는지 다음 매물까지 본다.
                var fresh = listings.Count(listing => clock.GetUtcNow() - listing.Indexed < SellPrice.Fresh);
                var more = matched.Skip(ListingsToShow).ToList();
                if (fresh >= ListingsToShow / 2 && response.Result.Count > seen)
                {
                    onListings?.Invoke(Build(sellPending: true));
                    try
                    {
                        // 매물은 이미 보여 주었으므로, 요청 제한에 닿았으면 오래 기다리지 않고 받은 매물만으로 정한다.
                        more.AddRange(KeepMatching(plan, await FetchListingsAsync(response, seen, null)));
                    }
                    catch (TradeApiException) when (!cancellationToken.IsCancellationRequested)
                    {
                    }
                }

                sell = SellPrice.From([.. listings, .. more], ninja is null ? null : ninja.ExaltedPerUnit, clock.GetUtcNow());
            }

            async Task<List<PriceListing>> FetchListingsAsync(SearchResponse found, int skip, RequestWait? fetchWait) =>
                (await api.FetchAsync(found.Id, found.Result.Skip(skip).Take(ListingsToShow).ToList(), cancellationToken, fetchWait))
                .Where(item => item.Listing?.Price is not null)
                .Select(item => new PriceListing(
                    item.Listing!.Price!.Amount,
                    item.Listing.Price.Currency,
                    catalog.CurrencyName(item.Listing.Price.Currency),
                    item.Listing.Account?.LastCharacterName ?? item.Listing.Account?.Name,
                    item.Listing.Account?.Online is not null,
                    item.Listing.Account?.Online?.Status == "afk",
                    item.Listing.Indexed,
                    Detail: ItemSearchService.ReadListing(item, catalog, plan.Item.TypeLine, plan.Status == ListingStatus.Any, Rate)))
                .ToList();
        }

        var final = Build(sellPending: false);
        lock (resultsGate)
        {
            results[key] = (clock.GetUtcNow(), final);
        }

        return final;

        void Keep(EarlierSearch search)
        {
            lock (resultsGate)
            {
                searches[key] = search;
            }
        }

        // 복사한 화폐류는 화폐 거래소 평균이 추천 판매가다.
        NinjaReference? ShownReference(NinjaReference known) =>
            plan.Item.RawText.Length > 0 ? InBigCurrency(known.Value, known.CurrencyId, plan.ExchangeWant?.Id) : null;

        PriceCheckResult ReferenceOnly(NinjaReference known)
        {
            var shown = ShownReference(known);
            var only = new PriceCheckResult
            {
                Mode = plan.Mode,
                Total = 0,
                Listings = [],
                Reference = known,
                ReferenceCurrencyName = catalog.CurrencyName(known.CurrencyId),
                Shown = shown,
                ShownCurrencyName = shown is null ? null : catalog.CurrencyName(shown.CurrencyId),
                Status = ListingStatus.Online,
                NeedsLogin = true,
            };
            lock (resultsGate)
            {
                results[key] = (clock.GetUtcNow(), only);
            }

            return only;
        }

        PriceCheckResult Build(bool sellPending)
        {
            var summary = PriceSummary.From(listings, ninja is not null && api.Server.HasPoeNinja ? ninja.ExaltedPerUnit : null);
            var converted = sellPending ? null
                : sell is not null ? Convert(sell.Amount, sell.CurrencyId)
                : summary is not null ? Convert(summary.TypicalAmount, summary.TypicalCurrencyId)
                : null;
            var shown = sellPending ? null
                : sell is not null ? InBigCurrency(sell.Amount, sell.CurrencyId)
                : plan.Mode == PriceCheckMode.Exchange && reference is not null && summary is not null ? ShownReference(reference)
                : null;
            return new PriceCheckResult
            {
                Mode = plan.Mode,
                Total = total,
                Listings = listings,
                TradePage = tradePage,
                Reference = reference,
                ReferenceCurrencyName = reference is null ? null : catalog.CurrencyName(reference.CurrencyId),
                Status = plan.Mode == PriceCheckMode.Exchange ? ListingStatus.Online : plan.Status,
                Summary = summary,
                SummaryCurrencyName = summary is null ? null : catalog.CurrencyName(summary.TypicalCurrencyId),
                Sell = sell,
                SellPending = sellPending,
                SellCurrencyName = sell is null ? null : catalog.CurrencyName(sell.CurrencyId),
                Converted = converted,
                ConvertedCurrencyName = converted is null ? null : catalog.CurrencyName(converted.CurrencyId),
                Shown = shown,
                ShownCurrencyName = shown is null ? null : catalog.CurrencyName(shown.CurrencyId),
            };
        }
    }

    /// <summary>
    /// 거래소에서 찾는다. 조건이 많다고 거절당하면 받을 만큼 줄여 바로 다시 찾는다. 줄인 내용은 plan에 남는다.
    /// </summary>
    private async Task<(JsonObject Search, SearchResponse Response)> SearchFittedAsync(PriceCheckPlan plan, RequestWait? wait, CancellationToken cancellationToken)
    {
        for (var left = MostRetries; ;)
        {
            var search = TradeQueryBuilder.BuildSearch(plan);
            try
            {
                return (search, await api.SearchAsync(plan.League, search, cancellationToken, wait));
            }
            catch (QueryTooComplexException ex) when (ex.Member || left > 0)
            {
                // 로그인한 검색은 거절당할 때마다 범위가 반으로 줄어 곧 끝나므로 세지 않는다.
                left -= ex.Member ? 0 : 1;

                // 알던 점수 안인데도 거절당했으면 거래소가 더 줄인 것이다.
                var cost = QueryCost.Of(search);
                if (api.QueryLimit is not { } known || cost <= known)
                {
                    api.LimitQueries(cost - 1);
                }

                PlanFitter.Fit(plan, api.QueryLimit);
                if (ex.Member && QueryCost.Of(TradeQueryBuilder.BuildSearch(plan)) >= cost)
                {
                    // 뺄 수 있는 것을 다 뺐는데도 줄지 않으면 다시 보내도 같다.
                    throw;
                }
            }
        }
    }

    /// <summary>조건이 많다고 거절당했을 때 다시 찾는 횟수.</summary>
    private const int MostRetries = 3;

    /// <summary>받은 매물에서 직접 가릴 때 열어 보는 매물 수. 매물 조회도 횟수 제한이 있어 모두 보지는 않는다.</summary>
    private const int MostToCheck = 40;

    /// <summary>거래소에 보내지 않은 조건에 맞는 매물만 남긴다.</summary>
    private static List<PriceListing> KeepMatching(PriceCheckPlan plan, List<PriceListing> listings)
    {
        var kept = listings.Where(listing => listing.Detail is not { } detail
            || ((!plan.CheckedHere.HasFlag(LocalChecks.Corrupted) || !detail.Corrupted)
                && (!plan.CheckedHere.HasFlag(LocalChecks.Rarity) || detail.Rarity is null || (detail.Rarity == "Unique") == (plan.RarityOption == "unique"))));
        if (plan.CheckedHere.HasFlag(LocalChecks.OnePerSeller))
        {
            kept = kept.DistinctBy(listing => listing.Detail?.Account ?? (object)listing);
        }

        return kept.ToList();
    }

    private double? Rate(string currencyId) => ninja?.ExaltedPerUnit(currencyId);

    /// <summary>익숙한 화폐로 견줄 수 있게 바꾼다.</summary>
    private NinjaReference? Convert(double amount, string currencyId)
    {
        if (ninja?.FetchedAt is not { } at || ninja.ExaltedPerUnit(currencyId) is not { } rate || rate <= 0)
        {
            return null;
        }

        if (currencyId != "exalted")
        {
            return new NinjaReference(amount * rate, "exalted", at);
        }

        return ninja.ExaltedPerUnit("divine") is { } divine && divine > 0 && amount >= divine
            ? new NinjaReference(amount / divine, "divine", at)
            : null;
    }

    /// <summary>
    /// 1 디바인 이상이면 디바인으로, 1 카오스 이상이면 카오스로 바꾼다. 이미 그 화폐이거나 바꿀 수 없으면 null.
    /// itemId는 파는 것이 화폐일 때 그 화폐로, 카오스 오브의 값을 "1 카오스"라고 하지 않으려고 받는다.
    /// </summary>
    private NinjaReference? InBigCurrency(double amount, string currencyId, string? itemId = null)
    {
        if (ninja?.FetchedAt is not { } at || ninja.ExaltedPerUnit(currencyId) is not { } rate || rate <= 0)
        {
            return null;
        }

        foreach (var big in (string[])["divine", "chaos"])
        {
            if (ninja.ExaltedPerUnit(big) is { } bigRate && bigRate > 0 && amount * rate >= bigRate)
            {
                return big == currencyId || big == itemId ? null : new NinjaReference(amount * rate / bigRate, big, at);
            }
        }

        return null;
    }

    /// <summary>매물의 옵션이 수치와 상관없이 내 아이템에도 있는지 가리는 방법. 게임에서 복사한 아이템이 아니면 언제나 false다.</summary>
    public static Func<ListedMod, bool> OnMine(ParsedItem mine)
    {
        var patterns = mine.Mods.Select(mod => StatText.FromItemLine(mod.Text).Pattern).ToHashSet(StringComparer.Ordinal);
        return mod => patterns.Contains(StatText.FromItemLine(mod.Text).Pattern);
    }

    /// <summary>
    /// 화폐 교환 응답을 싼 순서의 매물 목록으로 바꾼다. 거래소는 묶음 매물을 값 순서대로 주지 않으므로 모두 읽어 정렬한다.
    /// 화폐가 섞여 있으면 환율로 바꿔 견주고, 환율을 모르는 화폐의 매물은 뒤에 둔다. 한 묶음도 채우지 못하는 매물은 뺀다.
    /// </summary>
    public static List<PriceListing> ExchangeListings(ExchangeResponse response, TradeCatalog catalog, int max, Func<string, double?>? exaltedPerUnit = null, string? name = null)
    {
        var listings = new List<PriceListing>();
        foreach (var entry in response.GetResults())
        {
            var listing = entry.Listing;
            var offer = listing?.Offers.FirstOrDefault();
            if (offer?.Exchange?.Currency is not { } currency || offer.Item is null || offer.Item.Stock < offer.Item.Amount)
            {
                continue;
            }

            listings.Add(new PriceListing(
                offer.Exchange.Amount,
                currency,
                catalog.CurrencyName(currency),
                listing!.Account?.LastCharacterName ?? listing.Account?.Name,
                listing.Account?.Online is not null,
                listing.Account?.Online?.Status == "afk",
                listing.Indexed,
                offer.Item.Amount,
                offer.Item.Stock,
                ItemSearchService.ReadBulk(listing, offer, name ?? string.Empty, catalog, includesOffline: false, exaltedPerUnit)));
        }

        // 환율을 모르면 거래소가 먼저 보여 준 화폐부터 모으고, 같은 화폐끼리는 싼 순서로 놓는다.
        var currencies = listings.Select(listing => listing.CurrencyId).Distinct().ToList();
        double? Value(PriceListing listing) => exaltedPerUnit?.Invoke(listing.CurrencyId) is { } rate and > 0 ? listing.UnitPrice * rate : null;
        return
        [
            .. listings.OrderBy(listing => Value(listing) is null)
                .ThenBy(Value)
                .ThenBy(listing => currencies.IndexOf(listing.CurrencyId))
                .ThenBy(listing => listing.UnitPrice)
                .Take(max),
        ];
    }

    /// <summary>화폐 id를 화면에 보일 이름으로 바꾼다. 예: exalted → 엑잘티드 오브.</summary>
    public async Task<string> CurrencyNameAsync(string currencyId, CancellationToken cancellationToken = default) =>
        (await store.GetCatalogAsync(cancellationToken: cancellationToken)).CurrencyName(currencyId);

    /// <summary>시세표에서 이 아이템의 가격을 찾는다. 화폐류와 고유 아이템만 있다.</summary>
    private NinjaReference? FindReference(PriceCheckPlan plan, TradeCatalog catalog)
    {
        if (ninja is null)
        {
            return null;
        }

        if (plan.Mode == PriceCheckMode.Exchange && plan.ExchangeWant is not null)
        {
            return ninja.FindExchange(plan.ExchangeWant.Id);
        }

        // 시세표에는 이름만 있어서, 빌드 찾기가 옵션까지 정해 찾는 고유 아이템의 값은 알 수 없다.
        if (plan.Item.RawText.Length == 0 && plan.Valuable is null && plan.Stats.Exists(stat => stat.Enabled))
        {
            return null;
        }

        return plan.Item.Rarity == ItemRarity.Unique && plan.Name is not null && !plan.Item.Unidentified
            ? ninja.FindUnique(plan.Name, plan.Category ?? catalog.FindUnique(plan.Name)?.Category)
            : null;
    }

    /// <summary>같은 서버, 리그, 검색 조건이면 같은 키.</summary>
    public string CacheKey(PriceCheckPlan plan)
    {
        var body = plan.Mode == PriceCheckMode.Exchange ? TradeQueryBuilder.BuildExchange(plan) : TradeQueryBuilder.BuildSearch(plan);
        return $"{api.Server.Host}|{plan.League}|{plan.Mode}|{body.ToJsonString()}";
    }

    /// <summary>이 계획과 똑같은 조건으로 5분 안에 찾은 거래소의 답. 없으면 null.</summary>
    public EarlierSearch? FindEarlierSearch(PriceCheckPlan plan)
    {
        var key = CacheKey(plan);
        lock (resultsGate)
        {
            var now = clock.GetUtcNow();
            foreach (var expired in searches.Where(entry => now - entry.Value.At >= ResultCacheDuration).Select(entry => entry.Key).ToList())
            {
                searches.Remove(expired);
            }

            return searches.GetValueOrDefault(key);
        }
    }

    private PriceCheckResult? TryGetCached(string key)
    {
        lock (resultsGate)
        {
            var now = clock.GetUtcNow();
            foreach (var expired in results.Where(entry => now - entry.Value.At >= ResultCacheDuration).Select(entry => entry.Key).ToList())
            {
                results.Remove(expired);
            }

            if (!results.TryGetValue(key, out var entry))
            {
                return null;
            }

            return new PriceCheckResult
            {
                Mode = entry.Result.Mode,
                Total = entry.Result.Total,
                Listings = entry.Result.Listings,
                TradePage = entry.Result.TradePage,
                Reference = entry.Result.Reference,
                ReferenceCurrencyName = entry.Result.ReferenceCurrencyName,
                CachedAt = entry.At,
                NeedsLogin = entry.Result.NeedsLogin,
                Status = entry.Result.Status,
                Summary = entry.Result.Summary,
                SummaryCurrencyName = entry.Result.SummaryCurrencyName,
                Sell = entry.Result.Sell,
                SellCurrencyName = entry.Result.SellCurrencyName,
                Converted = entry.Result.Converted,
                ConvertedCurrencyName = entry.Result.ConvertedCurrencyName,
                Shown = entry.Result.Shown,
                ShownCurrencyName = entry.Result.ShownCurrencyName,
            };
        }
    }
}
