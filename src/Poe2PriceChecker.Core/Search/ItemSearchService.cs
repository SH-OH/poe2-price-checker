using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Search;

/// <summary>매물을 사는 곳.</summary>
public enum MarketVenue
{
    /// <summary>즉시 구입. 판매자가 접속하지 않아도 된다.</summary>
    Instant,

    /// <summary>판매자에게 귓속말을 보내 만나서 산다.</summary>
    InPerson,

    /// <summary>화폐류를 묶음으로 파는 판매자. 귓속말을 보내 만나서 산다.</summary>
    Bulk,

    /// <summary>게임 안 화폐 거래소(골드 수수료). 매물이 아니라 최근 평균 비율이다.</summary>
    InGameExchange,
}

/// <summary>매물에 적힌 옵션 한 줄. Category는 implicit, explicit 등.</summary>
public sealed record ListedMod(string Category, string Text)
{
    /// <summary>옵션 번호. 예: stat_3299347043. 거래소가 알려 주지 않았으면 null.</summary>
    public string? StatId { get; init; }

    /// <summary>옵션 단계. 1이 가장 좋다. 고유 아이템처럼 단계가 없으면 null.</summary>
    public int? Tier { get; init; }

    /// <summary>옵션 수치가 나올 수 있는 범위에서 얼마나 높은지(0~1). 수치가 정해져 있거나 범위를 모르면 null.</summary>
    public double? Roll { get; init; }

    /// <summary>증강물의 "결속됨" 효과. 샤먼 전직의 "마지의 지혜"를 찍은 캐릭터만 받는다.</summary>
    public bool Bonded { get; init; }

    /// <summary>바알 고유 아이템이 함양되면서 바뀐 옵션.</summary>
    public bool Mutated { get; init; }

    /// <summary>옵션 앞에 붙일 분류. 일반 옵션과, 글에 "스킬 부여"라고 적힌 스킬에는 붙이지 않아 null이다.</summary>
    public string? Label => Mutated ? "함양" : Category switch
    {
        "explicit" or "skill" => null,
        UtilityCategory => "효과",
        NotableCategory => "할당한 패시브",
        VeiledCategory => "드러나지 않음",
        _ => ItemSearchIndex.StatCategoryLabel(Category) ?? Category,
    };

    /// <summary>호신부를 쓸 때 받는 효과. 예: "카오스 저항 +18%".</summary>
    internal const string UtilityCategory = "utility";

    /// <summary>인챈트로 할당한 패시브가 주는 효과. 인챈트에는 패시브의 이름만 적혀 있다.</summary>
    internal const string NotableCategory = "notable";

    /// <summary>아직 드러나지 않은 훼손 옵션.</summary>
    internal const string VeiledCategory = "veiled";

    /// <summary>글에 적힌 첫 번째 수치.</summary>
    public double? Value { get; init; }

    /// <summary>거래소에서 이 옵션을 찾을 때 쓰는 id. 예: explicit.stat_3299347043. 훼손, 분열, 제작 옵션은 앞부분이 그 분류다. 모르면 null.</summary>
    public string? SearchId { get; init; }

    /// <summary>
    /// 수치마다 나올 수 있는 범위. 단계가 있으면 그 단계의 범위다. 거래소가 옵션을 찾을 때 쓰는 값이라, "13% 감소"의 범위는 -15~-10처럼 음수일 수 있다.
    /// </summary>
    public IReadOnlyList<RollRange>? Ranges { get; init; }

    /// <summary>글 옆에 보여 줄 범위. 예: "150~200", "8~13, 19~25". 글의 부호를 따르므로 "13% 감소"는 "10~15"다. 수치가 정해져 있거나 범위를 모르면 null.</summary>
    public string? RangeText
    {
        get
        {
            if (Ranges is not { } ranges || ranges.All(range => range.Min == range.Max))
            {
                return null;
            }

            var signed = ModCondition.HasMinus(Text);
            return string.Join(", ", ranges.Select(range => range.Max <= 0 && !signed ? new RollRange(-range.Max, -range.Min) : range)
                .Select(range => range.Min == range.Max ? ModCondition.Number(range.Min) : $"{ModCondition.Number(range.Min)}~{ModCondition.Number(range.Max)}"));
        }
    }
}

/// <summary>옵션이 아니라 아이템 자체의 수치. 매물끼리 견줄 때 쓴다.</summary>
public sealed record ListedStats
{
    /// <summary>초당 피해. 최대 퀄리티 기준이다.</summary>
    public double DamagePerSecond { get; init; }

    /// <summary>방어도, 회피, 에너지 보호막의 합. 최대 퀄리티 기준이다.</summary>
    public double Defence { get; init; }

    /// <summary>젬 레벨. 젬이 아니면 0.</summary>
    public int GemLevel { get; init; }
    public int Quality { get; init; }
    public int Sockets { get; init; }
}

/// <summary>매물 하나.</summary>
/// <param name="Amount">낼 화폐 개수. 묶음 거래면 묶음 전체 값이다.</param>
/// <param name="ItemAmount">받는 개수. 묶음 거래가 아니면 1.</param>
public sealed record MarketListing(
    MarketVenue Venue,
    double Amount,
    string CurrencyId,
    string CurrencyName,
    double ItemAmount = 1)
{
    public string Name { get; init; } = string.Empty;

    /// <summary>베이스 유형. 이름과 같으면 null.</summary>
    public string? TypeLine { get; init; }
    public string? Rarity { get; init; }
    public int? ItemLevel { get; init; }
    public bool Corrupted { get; init; }

    /// <summary>옵션이 보이지 않는 미확인 아이템.</summary>
    public bool Unidentified { get; init; }

    /// <summary>복제된 아이템. 더 고칠 수 없다.</summary>
    public bool Mirrored { get; init; }

    /// <summary>축성된 아이템. 고치는 방법이 거의 다 막힌다.</summary>
    public bool Sanctified { get; init; }

    /// <summary>살 때 알아야 할 아이템의 상태. 예: "두 번 타락", "복제됨". 없으면 비어 있다.</summary>
    public IReadOnlyList<string> States { get; init; } = [];

    /// <summary>아이템이 주는 스킬. Mods에도 "skill" 분류로 들어 있다.</summary>
    public IReadOnlyList<GrantedSkill> Skills { get; init; } = [];

    /// <summary>옵션 이름이 붙지 않은 베이스 유형.</summary>
    public string? BaseType { get; init; }

    /// <summary>장비 부위의 거래소 분류. 예: accessory.ring. 알아내지 못했으면 null.</summary>
    public string? Slot { get; init; }

    public ListedStats Stats { get; init; } = new();

    /// <summary>거래소가 장비 수치 필터에서 견주는 값. 열쇠는 필터 id다. 예: 방어도는 ar.</summary>
    public IReadOnlyDictionary<string, double> FilterValues { get; init; } = new Dictionary<string, double>();

    /// <summary>증강물 홈과 박힌 룬. 홈이 없거나 젬이면 null.</summary>
    public ItemSockets? Sockets { get; init; }

    /// <summary>피해, 방어도, 요구치처럼 옵션 위에 적힌 수치를 한 줄로 이은 글. 없으면 null.</summary>
    public string? Properties { get; init; }
    public string? Icon { get; init; }
    public IReadOnlyList<ListedMod> Mods { get; init; } = [];

    /// <summary>검색 조건이나 정렬에 쓴 합계 옵션. Mods를 더한 값이라 따로 둔다.</summary>
    public IReadOnlyList<ListedMod> Totals { get; init; } = [];

    /// <summary>거래소가 매긴 매물 번호. 묶음 매물에는 없다.</summary>
    public string? Id { get; init; }
    public string? Seller { get; init; }

    /// <summary>판매자 계정. 예: 이름#1234. Seller는 접속한 캐릭터 이름일 수 있다.</summary>
    public string? Account { get; init; }
    public bool IsAfk { get; init; }

    /// <summary>판매자가 접속해 있지 않다. 지금은 살 수 없다.</summary>
    public bool IsOffline { get; init; }

    /// <summary>판매자가 값을 정하지 않은 매물. 물어봐야 한다.</summary>
    public bool HasPrice => CurrencyId.Length > 0;

    /// <summary>판매자가 "참고 가격"으로 올린 매물. 그 값에 바로 살 수 있는 것은 아니다.</summary>
    public bool IsPriceHint { get; init; }
    public DateTimeOffset? Indexed { get; init; }
    public double? GoldFee { get; init; }
    public int? Stock { get; init; }
    public string? Whisper { get; init; }

    /// <summary>1개 값을 엑잘티드 오브로 바꾼 값. 환율을 모르면 null.</summary>
    public double? ExaltedValue { get; init; }

    public double UnitPrice => ItemAmount > 0 ? Amount / ItemAmount : Amount;
}

/// <summary>검색 결과. "더 보기"를 누르면 같은 검색의 다음 매물이 Listings에 더해진다.</summary>
public sealed class ItemSearchResult
{
    internal ItemSearchResult(ItemSearchQuery query, DateTimeOffset foundAt)
    {
        Query = query;
        FoundAt = foundAt;
    }

    public ItemSearchQuery Query { get; }

    /// <summary>거래소에서 받은 시각. 받아 둔 매물을 다시 쓴 결과면 처음 받은 시각이다.</summary>
    public DateTimeOffset FoundAt { get; }

    /// <summary>받아 둔 매물을 이 프로그램이 다시 정렬했는지. 화폐가 섞여 있으면 거래소가 아니라 poe.ninja 환율로 환산한 순서다.</summary>
    public bool SortedHere { get; internal set; }

    public IReadOnlyList<MarketListing> Listings { get; internal set; } = [];

    /// <summary>거래소가 찾은 매물 수. 아이템 거래소는 100,000에서 세기를 멈춘다.</summary>
    public int Total { get; internal set; }

    public Uri? SearchPage { get; internal set; }
    public Uri? ExchangePage { get; internal set; }

    /// <summary>두 거래소 중 한쪽만 실패했을 때의 안내. 모두 성공했으면 null.</summary>
    public string? Warning { get; internal set; }

    public bool HasMore => PendingIds.Count > 0;

    /// <summary>받은 매물 전부. 묶음 매물은 많아서 Listings에는 앞의 일부만 보여 준다.</summary>
    internal IReadOnlyList<MarketListing> All { get; set; } = [];

    /// <summary>거래소가 찾은 매물의 번호를 빠짐없이 받았는지. 그래야 다시 정렬하거나 좁혀도 빠진 매물이 없다.</summary>
    internal bool HasEveryId { get; set; }

    internal string QueryId { get; set; } = string.Empty;
    internal Queue<string> PendingIds { get; } = new();

    /// <summary>매물이 아직 있는 것을 마지막으로 확인한 시각. 없으면 FoundAt이다.</summary>
    internal Dictionary<string, DateTimeOffset> SeenAt { get; } = new(StringComparer.Ordinal);

    /// <summary>다시 쓰려고 기억해 둔 결과의 열쇠. 매물을 더 받으면 저장한 것도 고쳐 쓴다. 기억하지 않는 결과면 null.</summary>
    internal string? Key { get; set; }

    internal void Show(IReadOnlyList<MarketListing> all)
    {
        All = all;
        var bulk = 0;
        Listings = all.Where(listing => listing.Venue != MarketVenue.Bulk || ++bulk <= ItemSearchService.MaxBulkListings).ToList();
    }
}

/// <summary>
/// 이름이나 종류로 거래소 매물을 찾는다. 장비는 아이템 거래소(즉시 구입 + 직접 거래)에서,
/// 화폐류는 화폐 거래소와 즉시 구입, 게임 안 화폐 거래소 평균까지 모아 한 목록으로 보여 준다.
/// 거래소는 검색을 5분에 30번까지만 받으므로, 똑같은 검색은 새로 찾아 달라고 할 때까지 받아 둔 매물을 보여 준다.
/// </summary>
/// <param name="saved">받은 매물을 남길 곳. 없으면 프로그램을 끌 때 사라진다.</param>
public sealed partial class ItemSearchService(TradeApiClient api, TradeDataStore store, NinjaPriceClient? rates = null, Action<string>? log = null, TimeProvider? clock = null, SavedResults? saved = null)
{
    /// <summary>거래소가 한 번에 자세히 알려 주는 매물 수.</summary>
    public const int PageSize = 10;

    /// <summary>묶음 거래 매물은 한 번에 모두 오므로 싼 것부터 이만큼만 보여 준다.</summary>
    public const int MaxBulkListings = 40;

    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>
    /// 받은 매물을 새것으로 치는 시간. 이 안에는 정렬이나 조건을 바꾼 다른 검색에도 받은 매물로 답한다.
    /// 똑같은 검색은 이 시간이 지나도 받아 둔 매물을 보여 준다.
    /// </summary>
    public static readonly TimeSpan ReuseFor = PriceCheckService.ResultCacheDuration;

    /// <summary>방금 받은 것과 똑같은 검색은 새로 찾아 달라고 해도 이 시간 동안은 받은 것을 쓴다.</summary>
    public static readonly TimeSpan MinRefresh = TimeSpan.FromSeconds(10);

    /// <summary>추천하기 전에, 받은 지 이만큼 지난 매물은 아직 있는지 다시 확인한다.</summary>
    public static readonly TimeSpan RecheckAfter = TimeSpan.FromMinutes(1);

    private readonly Action<string> log = log ?? (_ => { });
    private readonly List<(string Key, ItemSearchResult Result)> recent = [];

    public GameServer Server => api.Server.Server;

    /// <summary>찾을 대상에 맞는 거래소에서 몇 번 더 찾을 수 있는지. 아직 모르면 null.</summary>
    public RequestAllowance? GetAllowance(SearchTarget? target) => api.GetAllowance(exchange: target?.Kind == SearchTargetKind.Exchange);

    /// <summary>시세표에 있는 값. 거래소에 묻지 않는다. 화폐류와 고유 아이템만 있고, 없으면 null.</summary>
    public async Task<InstantPrice?> GetReferenceAsync(SearchTarget target, CancellationToken cancellationToken = default)
    {
        var reference = target.Kind switch
        {
            SearchTargetKind.Exchange => rates?.FindExchange(target.Value),
            SearchTargetKind.Unique => rates?.FindUnique(target.Value, target.Group),
            _ => null,
        };
        return reference is null
            ? null
            : new InstantPrice(reference, (await store.GetCatalogAsync(cancellationToken: cancellationToken)).CurrencyName(reference.CurrencyId), null);
    }

    /// <summary>웹 거래소에서 이 매물 하나만 바로 보여 주는 페이지. 웹에서 사는 즉시 구입 매물에만 있다.</summary>
    public Uri? ListingPage(MarketListing listing, string league) =>
        ListingSearch.For(listing) is { } search ? api.Server.SearchPage(league, search) : null;

    /// <summary>받아 둔 매물로 이 검색에 답할 수 있는지.</summary>
    /// <param name="fresh">5분 안에 받은 매물만 칠지.</param>
    public bool CanReuse(ItemSearchQuery query, string league, bool fresh = false) =>
        (FindExact(query, league) is { } exact && (!fresh || IsFresh(exact))) || FindBase(query, league) is not null
        || (query is { SortsByStats: true, SortsFrontOnly: true } && CanReuse(FrontOf(query), league, fresh));

    /// <summary>자동 완성에 쓸 목록을 만든다.</summary>
    public async Task<ItemSearchIndex> CreateIndexAsync(CancellationToken cancellationToken = default)
    {
        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var english = (rates?.CurrencyRows() ?? []).GroupBy(row => row.Id).ToDictionary(group => group.Key, group => group.First().EnglishName);
        return new ItemSearchIndex(catalog, english);
    }

    /// <param name="refresh">받아 둔 매물이 있어도 거래소에서 새로 찾는다.</param>
    /// <param name="wait">요청 제한에 닿아 기다리는 동안 남은 시간을 보려고 넘긴다. 넘기지 않아도 기다리기는 한다.</param>
    /// <param name="earlier">시세 창이 같은 조건으로 방금 받은 응답. 있으면 거래소에 다시 검색하지 않고 매물 내용만 받는다.</param>
    public async Task<ItemSearchResult> SearchAsync(
        ItemSearchQuery query, string league, CancellationToken cancellationToken = default, bool refresh = false, RequestWait? wait = null, EarlierSearch? earlier = null)
    {
        wait ??= new RequestWait();
        // 받은 지 오래된 매물은 더 새것으로 답할 수 없을 때만 쓴다.
        if (FindExact(query, league) is { } exact
            && (IsFresh(exact) ? !refresh || clock.GetUtcNow() - exact.FoundAt < MinRefresh : !refresh && earlier is null && FindBase(query, league) is null))
        {
            log("[거래소 검색] 받아 둔 결과를 다시 씀");
            return exact;
        }

        if (!refresh && FindBase(query, league) is { } known)
        {
            await LoadMoreAsync(known, cancellationToken, wait);
            if (Reuse(known, query, league) is { } reused)
            {
                log("[거래소 검색] 받아 둔 매물 안에서 다시 정렬하거나 좁힘");
                Remember(reused, league);
                return reused;
            }
        }

        if (query is { SortsByStats: true, SortsFrontOnly: true })
        {
            return await SortFrontAsync(query, league, refresh, wait, cancellationToken);
        }

        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        if (!query.IsSortedByTrade)
        {
            var ranked = await RankSameNamesAsync(query, league, catalog, wait, cancellationToken);
            if (ranked.Warning is null)
            {
                Remember(ranked, league);
            }

            return ranked;
        }

        var result = new ItemSearchResult(query, earlier?.At ?? clock.GetUtcNow()) { HasEveryId = true };
        var listings = new List<MarketListing>();
        TradeApiException? failure = null;

        if (query.UsesExchange)
        {
            await RefreshRatesAsync(cancellationToken);
            if (InGameExchange(query, catalog) is { } average)
            {
                listings.Add(average);
            }

            try
            {
                var response = earlier?.Exchange ?? await api.ExchangeAsync(league, query.BuildExchange(), cancellationToken, wait);
                listings.AddRange(BulkListings(response, query, catalog));
                result.Total += response.Total;
                result.HasEveryId &= response.GetResults().Count >= response.Total;
                result.ExchangePage = string.IsNullOrEmpty(response.Id) ? null : api.Server.ExchangePage(league, response.Id);
            }
            catch (LoginRequiredException ex) when (query.UsesItemSearch || listings.Count > 0)
            {
                // 묶음 매물은 볼 수 없어도 시세표 값은 보여 준다. 안내를 남기면 이 결과는 저장하지 않아 다음에 다시 물어본다.
                failure = ex;
                result.Warning = "판매자와 직접 거래하는 묶음 매물은 거래소가 로그인 없이는 보여 주지 않아 뺐습니다.";
            }
            catch (TradeApiException ex) when (query.UsesItemSearch)
            {
                failure = ex;
                result.Warning = $"묶음 판매 매물은 받지 못했습니다. {ex.Message}";
            }
        }

        if (query.UsesItemSearch)
        {
            try
            {
                var response = earlier?.Items ?? await api.SearchAsync(league, query.BuildSearch(), cancellationToken, wait);
                result.QueryId = response.Id;
                foreach (var id in response.Result)
                {
                    result.PendingIds.Enqueue(id);
                }

                result.Total += response.Total;
                result.HasEveryId &= response.Result.Count >= response.Total;
                result.SearchPage = api.Server.SearchPage(league, query.BuildSearch());
                listings.AddRange(await FetchNextAsync(result, catalog, wait, cancellationToken));
            }
            catch (TradeApiException ex) when (query.UsesExchange && failure is null)
            {
                result.Warning = $"즉시 구입 매물은 받지 못했습니다. {ex.Message}";
            }
        }

        result.Show(Arrange(listings, query));
        if (result.Warning is null)
        {
            Remember(result, league);
        }

        return result;
    }

    /// <summary>수치 정렬로 이만큼 순서를 가렸으면, 남은 매물의 순서를 가리려고 거래소에서 더 찾지 않는다.</summary>
    public const int EnoughRanked = 20;

    /// <summary>수치 정렬을 뺀 원래 순서의 검색.</summary>
    private static ItemSearchQuery FrontOf(ItemSearchQuery query) => query with { StatSorts = [], SortsFrontOnly = false };

    /// <summary>원래 순서로 찾은 앞쪽 매물을 모두 받아 그 안에서 수치로 정렬한다. 정렬만 바꾸면 거래소에서 다시 찾지 않는다.</summary>
    private async Task<ItemSearchResult> SortFrontAsync(ItemSearchQuery query, string league, bool refresh, RequestWait wait, CancellationToken cancellationToken)
    {
        var front = await SearchAsync(FrontOf(query), league, cancellationToken, refresh, wait);
        while (front.HasMore)
        {
            await LoadMoreAsync(front, cancellationToken, wait);
        }

        var result = new ItemSearchResult(query, front.FoundAt)
        {
            Total = front.Total,
            HasEveryId = front.HasEveryId,
            SortedHere = front.SortedHere,
            SearchPage = front.SearchPage,
            Warning = front.Warning,
        };
        result.Show(SortByStats(front.All, query.StatSorts));
        return result;
    }

    /// <summary>
    /// 전체 매물을 수치로 정렬한다. 거래소는 옵션 id 하나로만 정렬하므로, 이름이 같은 옵션이 여럿이면 id마다 따로 정렬해 합친다.
    /// 대개 아이템 종류마다 한 가지 id만 붙어 있어서 나머지 검색은 비어 있다.
    /// </summary>
    private async Task<ItemSearchResult> RankSameNamesAsync(ItemSearchQuery query, string league, TradeCatalog catalog, RequestWait wait, CancellationToken cancellationToken)
    {
        var at = query.StatSorts.TakeWhile(sort => sort.SameIds.Count == 0).Count();
        if (at == query.StatSorts.Count)
        {
            return await RankAsync(query, league, catalog, wait, cancellationToken);
        }

        var stat = query.StatSorts[at].Stat!;
        // 이 옵션이 없는 매물도 맨 뒤에 나올 수 있게 첫 검색에는 조건을 더하지 않는다.
        var first = await RankSameNamesAsync(By(stat.Id), league, catalog, wait, cancellationToken);
        var warning = first.Warning;
        var others = new List<ItemSearchResult>();
        if (!first.HasEveryId)
        {
            foreach (var id in stat.SameIds)
            {
                try
                {
                    var only = By(id) with { StatGroups = [.. query.StatGroups, new StatGroup(StatGroupKind.And, [new StatCondition(id, null)])] };
                    var found = await RankSameNamesAsync(only, league, catalog, wait, cancellationToken);
                    warning ??= found.Warning;
                    if (found.All.Count > 0)
                    {
                        others.Add(found);
                    }
                }
                catch (TradeApiException ex)
                {
                    warning ??= $"이름이 같은 옵션 가운데 일부는 정렬에 넣지 못했습니다. {ex.Message}";
                    break;
                }
            }
        }

        // 한 가지 id만 붙어 있으면 거래소가 준 순서 그대로다. "더 보기"도 이어서 할 수 있다.
        var own = Single(stat.Id);
        var whole = first.HasEveryId ? null
            : others.Count == 0 ? first
            : others.Count == 1 && at == 0 && first.All.All(listing => ModCondition.ValueIn(listing, own) is null) ? others[0]
            : null;
        if (whole is not null)
        {
            var same = Copy(whole);
            same.QueryId = whole.QueryId;
            foreach (var id in whole.PendingIds)
            {
                same.PendingIds.Enqueue(id);
            }

            same.Show(whole.All);
            return same;
        }

        foreach (var list in others.Prepend(first))
        {
            while (list.HasMore)
            {
                await LoadMoreAsync(list, cancellationToken, wait);
            }
        }

        // 첫 검색의 뒤쪽에는 다른 id가 붙은 매물이 정렬되지 않은 채 섞여 있다. 그것은 그 id로 찾은 목록에 제대로 있다.
        var mine = others.Count == 0 ? first.All
            : first.All.Where(listing => ModCondition.ValueIn(listing, own) is not null || ModCondition.ValueIn(listing, stat) is null);
        var all = SortByStats(Sort([.. mine.Concat(others.SelectMany(list => list.All)).DistinctBy(listing => listing.Id ?? (object)listing)], query.Sort), query.StatSorts);
        // 다 받지 못한 목록은 그 마지막 매물까지만 순서를 안다.
        foreach (var list in others.Prepend(first).Where(list => !list.HasEveryId && list.All.Count > 0))
        {
            var last = all.FindIndex(listing => ReferenceEquals(listing, list.All[^1]));
            if (last >= 0)
            {
                all.RemoveRange(last + 1, all.Count - last - 1);
            }
        }

        var result = Copy(first);
        result.Show(all);
        return result;

        StatDefinition Single(string id) => stat with { Id = id, SameIds = [] };

        ItemSearchQuery By(string id) => query with
        {
            StatSorts = [.. query.StatSorts.Select((sort, index) => index == at ? sort with { Stat = Single(id) } : sort)],
        };

        ItemSearchResult Copy(ItemSearchResult source) => new(query, first.FoundAt)
        {
            SortedHere = true,
            Total = first.Total,
            HasEveryId = first.HasEveryId,
            SearchPage = source.SearchPage,
            Warning = warning,
        };
    }

    /// <summary>
    /// 전체 매물을 여러 기준으로 정렬한다. 거래소는 기준을 하나만 받고 앞쪽 50개만 알려 주므로, 첫 기준으로 찾은 뒤
    /// 마지막 매물과 수치가 같아 순서를 다 알 수 없는 매물만 그 수치로 좁혀 다음 기준으로 다시 찾는다.
    /// </summary>
    private async Task<ItemSearchResult> RankAsync(ItemSearchQuery query, string league, TradeCatalog catalog, RequestWait wait, CancellationToken cancellationToken)
    {
        var result = new ItemSearchResult(query, clock.GetUtcNow()) { SortedHere = true };
        var ranked = new List<MarketListing>();
        List<MarketListing>? ties = null;
        var step = query;
        while (true)
        {
            SearchResponse response;
            try
            {
                response = await api.SearchAsync(league, step.BuildSearch(), cancellationToken, wait);
            }
            catch (TradeApiException ex) when (ties is not null)
            {
                result.Warning = $"수치가 같은 매물의 순서는 다 가리지 못했습니다. {ex.Message}";
                ranked.AddRange(Order(ties));
                break;
            }

            var complete = response.Result.Count >= response.Total;
            if (ties is null)
            {
                result.Total = response.Total;
                result.HasEveryId = complete;
                result.SearchPage = api.Server.SearchPage(league, query.BuildSearch());
            }
            else if (response.Result.Count == 0)
            {
                // 그 사이에 팔렸거나, 화면에 적힌 수치가 거래소의 수치와 조금 다르다.
                ranked.AddRange(Order(ties));
                break;
            }

            result.QueryId = response.Id;
            foreach (var id in response.Result)
            {
                result.PendingIds.Enqueue(id);
            }

            if (step.IsSortedByTrade)
            {
                // 나머지는 "더 보기"를 누를 때 거래소가 준 순서대로 받으면 된다.
                ranked.AddRange(await FetchNextAsync(result, catalog, wait, cancellationToken));
                break;
            }

            var key = step.StatSorts[0];
            var found = await FetchNextAsync(result, catalog, wait, cancellationToken);
            if (!complete && result.PendingIds.Count > PageSize)
            {
                // 마지막 매물까지 수치가 같으면 가운데 매물은 어차피 다시 찾으므로 받지 않는다.
                var rest = result.PendingIds.ToList();
                var tail = await FetchAsync(result, rest[^PageSize..], catalog, wait, cancellationToken);
                result.PendingIds.Clear();
                if (found.Count == 0 || tail.Count == 0 || key.ValueIn(found[0]) != key.ValueIn(tail[^1]))
                {
                    foreach (var id in rest[..^PageSize])
                    {
                        result.PendingIds.Enqueue(id);
                    }
                }

                await FetchRestAsync();
                found.AddRange(tail);
            }

            await FetchRestAsync();
            if (complete || found.Count == 0 || key.ValueIn(found[^1]) is not { } edge)
            {
                ranked.AddRange(Order(found));
                break;
            }

            ranked.AddRange(Order(found.Where(listing => key.ValueIn(listing) != edge)));
            if (ranked.Count >= EnoughRanked)
            {
                break;
            }

            ties = found.Where(listing => key.ValueIn(listing) == edge).ToList();
            step = key.Narrow(step, edge) with { StatSorts = [.. step.StatSorts.Skip(1)] };

            async Task FetchRestAsync()
            {
                while (result.HasMore)
                {
                    found.AddRange(await FetchNextAsync(result, catalog, wait, cancellationToken));
                }
            }
        }

        result.Show(ranked);
        return result;

        IEnumerable<MarketListing> Order(IEnumerable<MarketListing> listings) => SortByStats(Sort([.. listings], query.Sort), query.StatSorts);
    }

    /// <summary>수치로 정렬한다. 수치가 모두 같으면 원래 순서를 지키고, 그 수치가 없는 매물은 맨 뒤에 둔다.</summary>
    private static List<MarketListing> SortByStats(IReadOnlyList<MarketListing> listings, IReadOnlyList<StatSort> sorts)
    {
        var ordered = listings.OrderBy(_ => 0);
        foreach (var sort in sorts)
        {
            ordered = ordered.ThenBy(listing => sort.ValueIn(listing) is { } value ? (sort.Descending ? -value : value) : double.PositiveInfinity);
        }

        return [.. ordered];
    }

    private void Remember(ItemSearchResult result, string league)
    {
        var key = Key(result.Query, league);
        result.Key = key;
        Keep(key, result);
        Save(result);
    }

    private void Keep(string key, ItemSearchResult result)
    {
        lock (recent)
        {
            recent.RemoveAll(entry => entry.Key == key);
            recent.Add((key, result));
            if (recent.Count > SavedResults.Max)
            {
                recent.RemoveAt(0);
            }
        }
    }

    private void Save(ItemSearchResult result)
    {
        if (result.Key is { } key)
        {
            saved?.Save(key, result);
        }
    }

    private bool IsFresh(ItemSearchResult result) => clock.GetUtcNow() - result.FoundAt < ReuseFor;

    private List<(string Key, ItemSearchResult Result)> Recent()
    {
        lock (recent)
        {
            recent.RemoveAll(entry => entry.Result.All.Count == 0 && !IsFresh(entry.Result));
            return [.. recent];
        }
    }

    private ItemSearchResult? FindExact(ItemSearchQuery query, string league)
    {
        var key = Key(query, league);
        if (Recent().LastOrDefault(entry => entry.Key == key).Result is { } known)
        {
            return known;
        }

        if (saved?.Load(key, query) is not { } loaded)
        {
            return null;
        }

        loaded.Key = key;
        Keep(key, loaded);
        return loaded;
    }

    /// <summary>
    /// 정렬만 다르거나 이 검색보다 넓은 조건으로 받아 둔, 빠진 매물이 없는 결과. 덜 받은 매물은 한 번만 더 받으면 되는 것까지 쓴다.
    /// </summary>
    private ItemSearchResult? FindBase(ItemSearchQuery query, string league) =>
        Recent().LastOrDefault(entry => entry.Result is { HasEveryId: true, PendingIds.Count: <= PageSize } && IsFresh(entry.Result)
            && query.IsWithin(entry.Result.Query)
            && Key(query.Like(entry.Result.Query), league) == entry.Key
            && Reuse(entry.Result, query, league) is not null).Result;

    /// <summary>받아 둔 매물을 이 검색에 맞게 거르고 정렬한다. 환율을 몰라 값을 견줄 수 없으면 null.</summary>
    private ItemSearchResult? Reuse(ItemSearchResult known, ItemSearchQuery query, string league)
    {
        var kept = known.All.Where(query.Accepts).ToList();
        var sameStats = query.StatSorts.SequenceEqual(known.Query.StatSorts);
        var resort = query.Sort != known.Query.Sort || (known.Query.SortsByStats && !sameStats);
        if (resort && query.Sort != SearchSort.Newest && query.Target.Kind != SearchTargetKind.Exchange && kept.Any(listing => listing.HasPrice && listing.ExaltedValue is null))
        {
            return null;
        }

        var result = new ItemSearchResult(query, known.FoundAt)
        {
            // 거래소는 묶음 매물을 판매자 수로 센다. 걸러진 것이 없으면 거래소가 센 수를 그대로 쓴다.
            Total = kept.Count == known.All.Count ? known.Total : kept.Count(listing => listing.Venue != MarketVenue.InGameExchange),
            HasEveryId = true,
            SortedHere = known.SortedHere || (resort && query.Sort != SearchSort.Newest),
            // 받아 둔 매물이 더 넓은 조건의 것이어도, 웹에서는 지금 조건으로 찾는다.
            SearchPage = query.UsesItemSearch ? api.Server.SearchPage(league, query.BuildSearch()) : null,
            ExchangePage = query.UsesExchange ? known.ExchangePage : null,
        };
        var ordered = resort ? Sort(kept, query.Sort) : kept;
        result.Show(query.SortsByStats && (resort || !sameStats) ? SortByStats(ordered, query.StatSorts) : ordered);
        return result;
    }

    /// <summary>거래소에 보내는 내용이 같은 검색인지.</summary>
    public static bool IsSame(ItemSearchQuery one, ItemSearchQuery other) => Key(one, string.Empty) == Key(other, string.Empty);

    /// <summary>리그와 요청 본문이 같으면 같은 검색이다.</summary>
    private static string Key(ItemSearchQuery query, string league) =>
        string.Join('|', league, query.Target.Kind, query.Target.Value, query.Method, query.Sort, query.Quantity,
            query.SortsByStats ? $"{query.SortsFrontOnly}:{string.Join(',', query.StatSorts.Select(sort => $"{sort.Id} {sort.Descending}"))}" : null,
            query.UsesItemSearch ? query.BuildSearch().ToJsonString() : null, query.UsesExchange ? query.BuildExchange().ToJsonString() : null);

    /// <summary>같은 검색의 다음 매물을 받아 목록에 더한다.</summary>
    public async Task LoadMoreAsync(ItemSearchResult result, CancellationToken cancellationToken = default, RequestWait? wait = null)
    {
        if (!result.HasMore)
        {
            return;
        }

        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var next = await FetchNextAsync(result, catalog, wait ?? new RequestWait(), cancellationToken);
        result.Show(Arrange([.. result.All, .. next], result.Query));
        Save(result);
    }

    /// <summary>같은 검색의 매물을 count개가 될 때까지 이어서 받는다. 검색은 다시 하지 않는다. 묶음 판매는 이미 다 받았으므로 세지 않는다.</summary>
    public async Task LoadAsync(ItemSearchResult result, int count, CancellationToken cancellationToken = default, RequestWait? wait = null)
    {
        while (result.HasMore && result.Listings.Count(listing => listing.Venue is MarketVenue.Instant or MarketVenue.InPerson) < count)
        {
            await LoadMoreAsync(result, cancellationToken, wait);
        }
    }

    /// <summary>
    /// 받은 지 1분이 넘은 매물 가운데 앞의 BuyPicker.MaxListings개를 다시 조회해, 그 사이 팔렸거나 내려간 것을 목록에서 뺀다.
    /// 조회만 하므로 검색 횟수는 쓰지 않는다. 뺀 매물 수를 돌려준다.
    /// </summary>
    public async Task<int> RemoveGoneAsync(ItemSearchResult result, CancellationToken cancellationToken = default, RequestWait? wait = null)
    {
        var now = clock.GetUtcNow();
        var ids = result.Listings.Where(listing => listing.Venue is MarketVenue.Instant or MarketVenue.InPerson).Take(BuyPicker.MaxListings)
            .Select(listing => listing.Id).OfType<string>().Where(id => now - result.SeenAt.GetValueOrDefault(id, result.FoundAt) >= RecheckAfter).ToList();
        var removed = 0;
        foreach (var page in ids.Chunk(PageSize))
        {
            var alive = (await api.FetchAsync(result.QueryId, page, cancellationToken, wait ?? new RequestWait())).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var id in alive)
            {
                result.SeenAt[id] = now;
            }

            var gone = page.Where(id => !alive.Contains(id)).ToHashSet(StringComparer.Ordinal);
            if (gone.Count > 0)
            {
                removed += gone.Count;
                result.Show([.. result.All.Where(listing => listing.Id is not { } id || !gone.Contains(id))]);
                Save(result);
            }
        }

        return removed;
    }

    /// <summary>
    /// 매물이 거래소에 아직 있는지 확인하고 지금 가격을 받는다. 조회만 하므로 검색 횟수는 쓰지 않는다.
    /// </summary>
    /// <param name="onChecked">10개씩 받을 때마다 부른다. 매물 번호와 지금 매물이고, 팔렸거나 내려갔으면 null이다.</param>
    public async Task CheckAsync(IReadOnlyList<MarketListing> listings, Action<IReadOnlyDictionary<string, MarketListing?>> onChecked, CancellationToken cancellationToken = default, RequestWait? wait = null)
    {
        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        foreach (var page in listings.Where(listing => listing.Id is not null).Chunk(PageSize))
        {
            var found = await api.FetchAsync(string.Empty, [.. page.Select(listing => listing.Id!)], cancellationToken, wait ?? new RequestWait());
            cancellationToken.ThrowIfCancellationRequested();
            onChecked(page.ToDictionary(listing => listing.Id!, listing =>
                found.FirstOrDefault(item => item.Id == listing.Id) is { } item ? ReadListing(item, catalog, listing.Name, includesOffline: true, ExaltedPerUnit) : null));
        }
    }

    /// <summary>한 쪽이 모두 팔린 매물이면 살 수 있는 매물이 나올 때까지 다음 쪽을 이어서 받는다.</summary>
    private async Task<List<MarketListing>> FetchNextAsync(ItemSearchResult result, TradeCatalog catalog, RequestWait wait, CancellationToken cancellationToken)
    {
        var fetched = new List<MarketListing>();
        while (fetched.Count == 0 && result.HasMore)
        {
            var ids = result.PendingIds.Take(PageSize).ToList();
            fetched = await FetchAsync(result, ids, catalog, wait, cancellationToken);
            // 조회에 성공한 뒤에 뺀다. 실패하면 "더 보기"를 다시 눌러 같은 매물부터 받을 수 있다.
            foreach (var _ in ids)
            {
                result.PendingIds.Dequeue();
            }

            foreach (var id in fetched.Select(listing => listing.Id).OfType<string>())
            {
                result.SeenAt[id] = clock.GetUtcNow();
            }
        }

        return fetched;
    }

    private async Task<List<MarketListing>> FetchAsync(ItemSearchResult result, IReadOnlyList<string> ids, TradeCatalog catalog, RequestWait wait, CancellationToken cancellationToken) =>
        (await api.FetchAsync(result.QueryId, ids, cancellationToken, wait, result.Query.TotalIds))
            .Select(item => ToListing(item, catalog, result.Query)).OfType<MarketListing>().ToList();

    /// <summary>환율과 화폐 영어 이름을 미리 받아 둔다. 실패하면 있는 것을 쓴다.</summary>
    public Task WarmUpAsync(CancellationToken cancellationToken = default) => RefreshRatesAsync(cancellationToken);

    private async Task RefreshRatesAsync(CancellationToken cancellationToken)
    {
        if (rates is null)
        {
            return;
        }

        try
        {
            await rates.EnsureFreshAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            log($"[거래소 검색] 환율을 새로 받지 못함: {ex.Message}");
        }
    }

    /// <summary>
    /// 아이템 거래소 결과는 거래소가 화폐를 환산해 정렬해 주므로 순서를 지킨다.
    /// 화폐류는 여러 곳의 매물을 합쳤으므로 엑잘티드로 바꾼 1개 값으로 다시 정렬한다.
    /// </summary>
    private static List<MarketListing> Arrange(IReadOnlyList<MarketListing> listings, ItemSearchQuery query)
    {
        if (query.Target.Kind != SearchTargetKind.Exchange)
        {
            return [.. listings];
        }

        return Sort(listings, query.Sort);
    }

    /// <summary>엑잘티드로 바꾼 1개 값(또는 올린 때)으로 정렬한다. 환율을 모르는 매물은 맨 뒤에 화폐별로 모은다.</summary>
    private static List<MarketListing> Sort(IReadOnlyList<MarketListing> listings, SearchSort sort) =>
        sort switch
        {
            SearchSort.PriceDescending => [.. listings.OrderBy(entry => entry.ExaltedValue is null).ThenByDescending(entry => entry.ExaltedValue)
                .ThenBy(entry => entry.CurrencyId, StringComparer.Ordinal).ThenByDescending(entry => entry.UnitPrice)],
            SearchSort.Newest => [.. listings.OrderByDescending(entry => entry.Indexed ?? DateTimeOffset.MinValue)],
            _ => [.. listings.OrderBy(entry => entry.ExaltedValue is null).ThenBy(entry => entry.ExaltedValue)
                .ThenBy(entry => entry.CurrencyId, StringComparer.Ordinal).ThenBy(entry => entry.UnitPrice)],
        };

    private MarketListing? InGameExchange(ItemSearchQuery query, TradeCatalog catalog)
    {
        if (rates?.ExaltedPerUnit("divine") is not { } exaltedPerDivine || exaltedPerDivine <= 0)
        {
            return null;
        }

        if (query.Target.Value == "exalted")
        {
            // 엑잘티드 자체는 디바인 1개로 몇 개를 사는지로 보여 준다.
            return new MarketListing(MarketVenue.InGameExchange, 1, "divine", catalog.CurrencyName("divine"), exaltedPerDivine)
            {
                Name = query.Target.Text,
                ExaltedValue = 1,
                Indexed = rates.FetchedAt,
            };
        }

        return rates.FindExchange(query.Target.Value) is { } reference
            ? new MarketListing(MarketVenue.InGameExchange, reference.Value, reference.CurrencyId, catalog.CurrencyName(reference.CurrencyId))
            {
                Name = query.Target.Text,
                ExaltedValue = rates.ExaltedPerUnit(reference.CurrencyId) is { } rate ? reference.Value * rate : null,
                Indexed = reference.FetchedAt,
            }
            : null;
    }

    private IEnumerable<MarketListing> BulkListings(ExchangeResponse response, ItemSearchQuery query, TradeCatalog catalog)
    {
        // 거래소는 묶음 매물을 값 순서대로 주지 않는다. 모두 읽어 정렬한 뒤 앞에서부터 보여 준다.
        var all = new List<MarketListing>();
        foreach (var entry in response.GetResults())
        {
            foreach (var offer in entry.Listing?.Offers ?? [])
            {
                // 한 묶음도 채우지 못하거나 필요한 개수보다 적은 매물은 뺀다.
                if (offer.Item?.Stock is { } stock && (stock < offer.Item.Amount || stock < query.Quantity))
                {
                    continue;
                }

                if (ReadBulk(entry.Listing!, offer, query.Target.Text, catalog, query.Method == BuyMethod.IncludeOffline, ExaltedPerUnit) is { } listing)
                {
                    all.Add(listing);
                }
            }
        }

        return all;
    }

    private double? ExaltedPerUnit(string currencyId) => rates?.ExaltedPerUnit(currencyId);

    /// <summary>묶음 매물 하나를 읽는다. 값이나 개수가 비어 있으면 null.</summary>
    /// <param name="name">파는 물건의 이름. 거래소는 번호만 준다.</param>
    internal static MarketListing? ReadBulk(ExchangeListing listing, ExchangeOffer offer, string name, TradeCatalog catalog, bool includesOffline, Func<string, double?>? exaltedPerUnit)
    {
        if (offer.Exchange is not { Currency: { } currency, Amount: > 0 } price || offer.Item is not { Amount: > 0 } item)
        {
            return null;
        }

        var read = new MarketListing(MarketVenue.Bulk, price.Amount, currency, catalog.CurrencyName(currency), item.Amount)
        {
            Name = name,
            Seller = listing.Account?.LastCharacterName ?? listing.Account?.Name,
            IsAfk = listing.Account?.Online?.Status == "afk",
            IsOffline = includesOffline && listing.Account?.Online is null,
            Indexed = listing.Indexed,
            Stock = item.Stock,
            Whisper = BulkWhisper(listing.Whisper, offer),
        };
        return read with { ExaltedValue = exaltedPerUnit?.Invoke(currency) is { } rate ? read.UnitPrice * rate : null };
    }

    private static string? BulkWhisper(string? template, ExchangeOffer offer)
    {
        if (template is null || offer.Item?.Whisper is not { } item || offer.Exchange?.Whisper is not { } price)
        {
            return null;
        }

        return template
            .Replace("{0}", item.Replace("{0}", Plain(offer.Item.Amount), StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("{1}", price.Replace("{0}", Plain(offer.Exchange.Amount), StringComparison.Ordinal), StringComparison.Ordinal);

        static string Plain(double value) => value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
    }

    private MarketListing? ToListing(FetchResult fetched, TradeCatalog catalog, ItemSearchQuery query) =>
        ReadListing(fetched, catalog, query.Target.Text, query.Method == BuyMethod.IncludeOffline, ExaltedPerUnit);

    /// <summary>거래소가 준 매물 하나를 화면에 보일 내용으로 읽는다. 시세 창도 같은 것을 쓴다. 아이템이 없으면 null.</summary>
    /// <param name="fallbackName">거래소가 이름을 주지 않았을 때 쓸 이름.</param>
    /// <param name="includesOffline">접속하지 않은 판매자의 직접 거래 매물까지 찾았는지.</param>
    internal static MarketListing? ReadListing(FetchResult fetched, TradeCatalog catalog, string fallbackName, bool includesOffline, Func<string, double?>? exaltedPerUnit)
    {
        if (fetched.Listing is not { } listing || fetched.Item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var price = listing.Price ?? new ListingPrice();

        var item = fetched.Item;
        var skills = GrantedSkill.Read(item);
        List<ListedMod> mods = [.. skills.Select(skill => skill.Mod), .. ReadMods(item)];
        var name = Text(item, "name");
        var type = Text(item, "typeLine");
        // 즉시 구입 매물에만 골드 수수료가 있다. 접속하지 않은 판매자의 직접 거래 매물은 그것까지 찾아 달라고 했을 때만 나온다.
        var offline = listing.GoldFee is null && listing.Account?.Online is null && (includesOffline || listing.Price is null);
        var instant = !offline && (listing.GoldFee is not null || listing.Account?.Online is null);
        return new MarketListing(instant ? MarketVenue.Instant : MarketVenue.InPerson, price.Amount, price.Currency, catalog.CurrencyName(price.Currency))
        {
            Name = string.IsNullOrEmpty(name) ? type ?? fallbackName : name,
            TypeLine = string.IsNullOrEmpty(name) ? null : type,
            Rarity = Text(item, "rarity"),
            ItemLevel = item.TryGetProperty("ilvl", out var level) && level.TryGetInt32(out var number) && number > 0 ? number : null,
            Corrupted = Is(item, "corrupted"),
            Unidentified = item.TryGetProperty("identified", out var identified) && identified.ValueKind == JsonValueKind.False,
            Mirrored = Is(item, "duplicated"),
            Sanctified = Is(item, "sanctified"),
            States = ReadStates(item),
            Skills = skills,
            BaseType = Text(item, "baseType"),
            Slot = ItemSlots.FromIcon(Text(item, "icon")),
            Stats = ReadStats(item),
            FilterValues = FilterValues.Read(item),
            Sockets = ItemSockets.Read(item, mods),
            Properties = ReadProperties(item),
            Icon = Text(item, "icon"),
            Mods = mods,
            Totals = ReadMods(item, TotalLists),
            Id = fetched.Id.Length > 0 ? fetched.Id : null,
            Seller = listing.Account?.LastCharacterName ?? listing.Account?.Name,
            Account = listing.Account?.Name,
            IsAfk = listing.Account?.Online?.Status == "afk",
            IsOffline = offline,
            IsPriceHint = price.Type == "~info",
            Indexed = listing.Indexed,
            GoldFee = listing.GoldFee,
            Stock = item.TryGetProperty("stackSize", out var stack) && stack.TryGetInt32(out var count) ? count : null,
            Whisper = instant ? null : listing.Whisper,
            ExaltedValue = exaltedPerUnit?.Invoke(price.Currency) is { } rate ? price.Amount * rate : null,
        };
    }

    private static string? Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Is(JsonElement item, string property) => item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>아이템에 켜져 있는 상태를 거래소의 "기타" 필터와 같은 말로 적는다. 분열과 훼손은 옵션마다 표시하므로 뺀다.</summary>
    private static List<string> ReadStates(JsonElement item)
    {
        var states = new List<string>();
        if (item.TryGetProperty("identified", out var identified) && identified.ValueKind == JsonValueKind.False)
        {
            states.Add(item.TryGetProperty("unidentifiedTier", out var tier) && tier.TryGetInt32(out var number) && number > 0 ? $"미확인 (등급 {number})" : "미확인");
        }

        // 두 번 타락한 아이템에는 두 표시가 모두 있다.
        Add(Is(item, "doubleCorrupted") ? "doubleCorrupted" : "corrupted", Is(item, "doubleCorrupted") ? "두 번 타락" : "타락");
        Add("duplicated", "복제됨");
        Add("sanctified", "축성됨");
        Add("mutated", "함양된 바알 고유");
        Add("foreseeing", "예견");
        return states;

        void Add(string property, string text)
        {
            if (Is(item, property))
            {
                states.Add(text);
            }
        }
    }

    /// <summary>젬에서 보여 줄 수치(레벨, 퀄리티)의 번호. 나머지는 스킬 설명이라 길기만 하다.</summary>
    private static readonly HashSet<int> GemProperties = [5, 6];

    /// <summary>거래소가 젬에 붙이는 테두리 번호(frameType).</summary>
    private const int GemFrame = 4;

    internal static bool IsGem(JsonElement item) => item.TryGetProperty("frameType", out var frame) && frame.TryGetInt32(out var kind) && kind == GemFrame;

    /// <summary>아이템의 수치와 초당 피해, 착용 요구치, 젬이면 홈까지 읽는다. 장비의 홈은 ItemSockets가 읽는다.</summary>
    public static string? ReadProperties(JsonElement item)
    {
        var lines = new List<string>();
        Add(ReadValues(item, "properties", IsGem(item) ? GemProperties : null));

        if (item.TryGetProperty("extended", out var extended) && extended.ValueKind == JsonValueKind.Object && Number("dps") is { } dps)
        {
            var parts = new[] { Number("pdps") is > 0 and var physical ? $"물리 {physical:0.#}" : null, Number("edps") is > 0 and var elemental ? $"원소 {elemental:0.#}" : null };
            Add([$"초당 피해 {dps:0.#} ({string.Join(", ", parts.Where(part => part is not null))})"]);
        }

        if (IsGem(item) && item.TryGetProperty("sockets", out var sockets) && sockets.ValueKind == JsonValueKind.Array && sockets.GetArrayLength() is > 0 and var count)
        {
            Add([$"홈 {count}개"]);
        }

        // 이름은 비어 있고 값에 무기 종류만 있다.
        if (IsGem(item) && ReadValues(item, "weaponRequirements", null) is { Count: > 0 } weapons)
        {
            lines.Add($"쓸 수 있는 무기: {string.Join(", ", weapons.Select(weapon => weapon.Trim()))}");
        }

        if (ReadValues(item, "requirements", null) is { Count: > 0 } needs)
        {
            lines.Add($"요구치: {string.Join(", ", needs)}");
        }

        return lines.Count == 0 ? null : string.Join(" · ", lines);

        void Add(IReadOnlyList<string> values) => lines.AddRange(values);

        double? Number(string name) => extended.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : null;
    }

    /// <param name="types">이 번호의 수치만 읽는다. null이면 모두 읽는다.</param>
    /// <param name="except">읽지 않을 수치의 번호.</param>
    /// <param name="separator">이름과 값 사이에 넣을 글.</param>
    internal static List<string> ReadValues(JsonElement item, string property, HashSet<int>? types, int? except = null, string separator = " ")
    {
        var lines = new List<string>();
        if (!item.TryGetProperty(property, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return lines;
        }

        foreach (var entry in list.EnumerateArray())
        {
            if (Text(entry, "name") is not { } name || !entry.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array
                || (types is not null && !(TypeOf(entry) is { } id && types.Contains(id)))
                || (except is not null && TypeOf(entry) == except))
            {
                continue;
            }

            // 값은 ["181-421", 색 번호] 모양이다. 이름에 {0}이 있으면 그 자리에 넣는다.
            var texts = values.EnumerateArray()
                .Where(value => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 && value[0].ValueKind == JsonValueKind.String)
                .Select(value => StripMarkup(value[0].GetString()!)).ToList();
            if (texts.Count == 0)
            {
                continue;
            }

            name = StripMarkup(name);
            var atMax = entry.TryGetProperty("type", out var kind) && kind.ValueKind == JsonValueKind.Number && kind.TryGetInt32(out var kindId) ? FilterValues.AtMaxQualityText(item, kindId) : null;
            lines.Add((name.Contains("{0}", StringComparison.Ordinal)
                ? texts.Select((text, index) => (text, index)).Aggregate(name, (line, value) => line.Replace($"{{{value.index}}}", value.text, StringComparison.Ordinal))
                : $"{name}{separator}{string.Join(", ", texts)}") + atMax);
        }

        return lines;

        static int? TypeOf(JsonElement entry) => entry.TryGetProperty("type", out var type) && type.TryGetInt32(out var id) ? id : null;
    }

    private static readonly (string Property, string Category)[] ModLists =
    [
        ("enchantMods", "enchant"),
        ("runeMods", "rune"),
        ("utilityMods", ListedMod.UtilityCategory),
        ("implicitMods", "implicit"),
        ("fracturedMods", "fractured"),
        ("explicitMods", "explicit"),
        ("desecratedMods", "desecrated"),
        ("craftedMods", "crafted"),
        ("veiledMods", ListedMod.VeiledCategory),
    ];

    private static readonly (string Property, string Category)[] TotalLists = [("pseudoMods", "pseudo")];

    /// <summary>"결속됨" 효과에 붙는 도움말 표시. 서버의 언어와 상관없이 같다.</summary>
    private const string BondedMark = "[ShamanOnlyMods";

    /// <summary>옵션 목록을 읽는다. 거래소는 옵션을 글자 하나로 주기도 하고 { description } 객체로 주기도 한다.</summary>
    public static IReadOnlyList<ListedMod> ReadMods(JsonElement item)
    {
        var mods = ReadMods(item, ModLists);
        // 할당한 패시브의 효과는 그 이름이 적힌 인챈트 바로 뒤에 둔다. 모양: { name: "연마한 칼날", values: [["정확도 15% 증가", 0]] }.
        mods.InsertRange(mods.FindLastIndex(mod => mod.Category == "enchant") + 1,
            ReadValues(item, "notableProperties", null, separator: ": ").Select(text => new ListedMod(ListedMod.NotableCategory, text)));
        return mods;
    }

    /// <summary>거래소가 explicitMods에 섞어 주는 옵션의 분류. 유물처럼 종류가 하나뿐이면 가릴 것이 없어 넣지 않는다.</summary>
    private static readonly HashSet<string> MixedIntoExplicit = ["fractured", "desecrated", "crafted"];

    private static List<ListedMod> ReadMods(JsonElement item, (string Property, string Category)[] lists)
    {
        var mods = new List<ListedMod>();
        foreach (var (property, category) in lists)
        {
            if (!item.TryGetProperty(property, out var list) || list.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var mod in list.EnumerateArray())
            {
                var text = mod.ValueKind == JsonValueKind.String ? mod.GetString()
                    : mod.ValueKind == JsonValueKind.Object ? Text(mod, "description")
                    : null;
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var isObject = mod.ValueKind == JsonValueKind.Object;
                var own = isObject && category == "explicit" && Text(mod, "domain") is { } domain && MixedIntoExplicit.Contains(domain) ? domain : category;
                var line = new ListedMod(own, StripMarkup(text))
                {
                    Bonded = text.Contains(BondedMark, StringComparison.Ordinal),
                    Mutated = isObject && mod.TryGetProperty("flags", out var flags) && flags.ValueKind == JsonValueKind.Object && Is(flags, "mutated"),
                };
                mods.Add(isObject ? WithDetail(line, mod) : line);
            }
        }

        return mods;
    }

    /// <summary>
    /// 옵션의 번호와 단계, 수치 범위를 읽는다. 모양: { hash: "stat.explicit.stat_1", mods: [{ tier: "P1", magnitudes: [{ min: "35", max: "40" }] }] }.
    /// 단계의 P와 S는 접두어와 접미어고, 뒤의 숫자는 1이 가장 좋다.
    /// </summary>
    private static ListedMod WithDetail(ListedMod line, JsonElement mod)
    {
        int? tier = null;
        var ranges = new List<(double Min, double Max)>();
        List<RollRange>? sums = null;
        var summable = true;
        if (mod.TryGetProperty("mods", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in parts.EnumerateArray().Where(part => part.ValueKind == JsonValueKind.Object))
            {
                // 옵션 둘이 한 줄로 합쳐졌으면 더 좋은 쪽의 단계를 쓴다.
                if (Text(part, "tier") is { Length: > 1 } text && int.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
                {
                    tier = Math.Min(tier ?? number, number);
                }

                if (part.TryGetProperty("magnitudes", out var magnitudes) && magnitudes.ValueKind == JsonValueKind.Array)
                {
                    var own = magnitudes.EnumerateArray().Select(range => (Min: Number(range, "min"), Max: Number(range, "max")))
                        .Where(range => range is { Min: not null, Max: not null }).Select(range => (Min: range.Min!.Value, Max: range.Max!.Value)).ToList();
                    ranges.AddRange(own);

                    // 합쳐진 옵션의 글에는 더한 수치가 적히므로 범위도 더한다. 거래소는 큰 쪽을 앞에 적을 때도 있다.
                    var ordered = own.Select(range => new RollRange(Math.Min(range.Min, range.Max), Math.Max(range.Min, range.Max))).ToList();
                    summable &= sums is null || sums.Count == ordered.Count;
                    sums = sums is null || !summable ? ordered : [.. sums.Zip(ordered, (one, other) => new RollRange(one.Min + other.Min, one.Max + other.Max))];
                }
            }
        }

        var values = Numbers().Matches(line.Text).Select(match => double.Parse(match.Value, CultureInfo.InvariantCulture)).ToList();
        var hash = Text(mod, "hash");
        var id = hash?[(hash.LastIndexOf('.') + 1)..];
        return line with
        {
            StatId = id,
            Tier = tier,
            Roll = RollQuality.Of(line.Text, id, ranges),
            Value = id is not null && values.Count > 0 ? values[0] : null,
            // "stat.explicit.stat_1"에서 앞의 "stat."을 떼면 거래소 옵션 목록의 id와 같다.
            SearchId = hash is not null && hash.StartsWith("stat.", StringComparison.Ordinal) ? hash["stat.".Length..] : hash,
            Ranges = summable && sums is { Count: > 0 } ? sums : null,
        };
    }

    private static double? Number(JsonElement element, string property) =>
        !element.TryGetProperty(property, out var value) ? null
        : value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number
        : value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) ? number
        : null;

    /// <summary>아이템 자체의 수치를 읽는다. properties의 번호는 젬 레벨 5, 퀄리티 6이다.</summary>
    private static ListedStats ReadStats(JsonElement item)
    {
        var extended = item.TryGetProperty("extended", out var found) && found.ValueKind == JsonValueKind.Object ? found : default;
        double Extended(string name) => extended.ValueKind == JsonValueKind.Object ? Number(extended, name) ?? 0 : 0;
        return new ListedStats
        {
            DamagePerSecond = Extended("dps"),
            Defence = Extended("ar") + Extended("ev") + Extended("es"),
            GemLevel = Property(5),
            Quality = Property(6),
            Sockets = Count("sockets"),
        };

        int Count(string name) => item.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : 0;

        int Property(int type)
        {
            if (!item.TryGetProperty("properties", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return 0;
            }

            foreach (var entry in list.EnumerateArray())
            {
                if (entry.TryGetProperty("type", out var id) && id.TryGetInt32(out var number) && number == type
                    && entry.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array && values.GetArrayLength() > 0
                    && values[0].ValueKind == JsonValueKind.Array && values[0].GetArrayLength() > 0 && values[0][0].ValueKind == JsonValueKind.String
                    && Numbers().Match(values[0][0].GetString()!) is { Success: true } match)
                {
                    return (int)double.Parse(match.Value, CultureInfo.InvariantCulture);
                }
            }

            return 0;
        }
    }

    /// <summary>"[Resistances|화염] 저항"처럼 도움말 표시가 든 글을 "화염 저항"으로 바꾼다.</summary>
    public static string StripMarkup(string text) => Markup().Replace(text, "$1").ReplaceLineEndings(" ");

    [GeneratedRegex(@"\[(?:[^\]|]*\|)?([^\]|]*)\]")]
    private static partial Regex Markup();

    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex Numbers();
}
