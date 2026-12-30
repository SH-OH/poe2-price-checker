using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Search;

/// <summary>어떤 방법으로 사는 매물을 찾을지.</summary>
public enum BuyMethod
{
    /// <summary>지금 살 수 있는 매물 모두.</summary>
    All,

    /// <summary>판매자가 없어도 바로 살 수 있는 매물 (상인 보관함).</summary>
    Instant,

    /// <summary>접속 중인 판매자에게 귓속말을 보내 만나서 사는 매물.</summary>
    InPerson,

    /// <summary>직접 거래 중에서 이 리그에 접속해 있는 판매자만.</summary>
    InPersonSameLeague,

    /// <summary>접속하지 않은 판매자의 매물까지 모두. 시세를 넓게 볼 때 쓴다.</summary>
    IncludeOffline,
}

public enum SearchSort
{
    PriceAscending,
    PriceDescending,
    Newest,
}

/// <summary>검색에 넣은 옵션 조건 하나.</summary>
[method: JsonConstructor]
public sealed record StatCondition(string StatId, double? Min, double? Max = null)
{
    public StatCondition(StatDefinition stat, double? min, double? max = null) : this(stat.Id, min, max)
    {
        SameIds = stat.SameIds;
        Stat = stat;
    }

    /// <summary>이름을 보여 줄 옵션. id만으로 만든 조건이면 null.</summary>
    public StatDefinition? Stat { get; init; }

    /// <summary>이름이 같은 나머지 옵션의 id. StatId나 이 가운데 하나만 맞으면 된다.</summary>
    public IReadOnlyList<string> SameIds { get; init; } = [];

    internal IEnumerable<string> Ids => SameIds.Prepend(StatId);
}

/// <summary>옵션 조건을 묶는 방법. 웹 거래소의 능력치 묶음과 같다.</summary>
public enum StatGroupKind
{
    /// <summary>모두 있어야 한다.</summary>
    And,

    /// <summary>이 중 몇 개만 있으면 된다.</summary>
    Count,

    /// <summary>하나라도 있으면 뺀다.</summary>
    Not,

    /// <summary>없어도 되지만, 있으면 수치가 맞아야 한다.</summary>
    If,
}

/// <summary>
/// 옵션 조건 묶음. 웹 거래소에는 가중치 합 묶음도 있지만, 로그인하지 않은 요청은 거래소가 받지 않아서(2026-12-26 확인) 넣지 않았다.
/// </summary>
/// <param name="Min">Count일 때 맞아야 하는 조건 수.</param>
public sealed record StatGroup(StatGroupKind Kind, IReadOnlyList<StatCondition> Stats, int? Min = null, int? Max = null);

/// <summary>옵션 수치나 장비 수치로 하는 정렬 하나. Stat과 Filter 가운데 하나만 있다.</summary>
/// <param name="Descending">수치가 높은 것부터인지. 거래소는 "38% 감소"를 -38로 다루므로 많이 줄어드는 것부터 보려면 false다.</param>
public sealed record StatSort(StatDefinition? Stat, bool Descending = true)
{
    /// <summary>방어도, 초당 피해 같은 장비 수치. 옵션으로 정렬하면 null.</summary>
    public TradeFilter? Filter { get; init; }

    public static StatSort By(TradeFilter filter, bool descending = true) => new(null, descending) { Filter = filter };

    public string Id => Filter?.Id ?? Stat!.Id;

    public string Name => Filter?.Label ?? Stat!.Name;

    /// <summary>예: "방어도 높은 순".</summary>
    public string Label => $"{Name} {(Descending ? "높은 순" : "낮은 순")}";

    /// <summary>거래소에 보내는 정렬 기준.</summary>
    internal string TradeKey => Filter?.Id ?? $"stat.{Stat!.Id}";

    internal IReadOnlyList<string> SameIds => Stat?.SameIds ?? [];

    /// <summary>거래소가 견주는 이 매물의 수치. 옵션이 붙지 않은 매물이면 null이고, 장비 수치가 없는 매물은 거래소처럼 0으로 본다.</summary>
    internal double? ValueIn(MarketListing listing) =>
        Filter is null ? ModCondition.ValueIn(listing, Stat!) : listing.FilterValues.GetValueOrDefault(Filter.Id);

    /// <summary>이 수치가 value인 매물만 남긴다.</summary>
    internal ItemSearchQuery Narrow(ItemSearchQuery query, double value)
    {
        // 옵션 수치는 매물에 소수 첫째 자리까지만 적히고, 거래소는 그보다 자세한 수치로 찾는다. 장비 수치는 적힌 값으로 찾는데,
        // 홈 수처럼 정수인 수치에 4.996을 보내면 4로 내려 버리므로 정수는 그대로 보낸다.
        var margin = Filter is null ? 0.05 : value == Math.Round(value) ? 0 : 0.004;
        var (min, max) = (Math.Round(value - margin, 4), Math.Round(value + margin, 4));
        return Filter is null
            ? query with { StatGroups = [.. query.StatGroups, new StatGroup(StatGroupKind.And, [new StatCondition(Stat!.Id, min, max)])] }
            : query with { Filters = [.. query.Filters.Where(entry => entry.Filter != Filter), new TradeFilterValue(Filter) { Min = min, Max = max }] };
    }
}

/// <summary>거래소 검색 한 번의 조건.</summary>
public sealed record ItemSearchQuery(SearchTarget Target)
{
    public BuyMethod Method { get; init; } = BuyMethod.All;
    public SearchSort Sort { get; init; } = SearchSort.PriceAscending;

    /// <summary>수치 정렬은 이만큼까지 겹쳐 쓴다.</summary>
    public const int MaxStatSorts = 3;

    /// <summary>옵션 수치나 장비 수치로 하는 정렬. 앞의 것이 먼저고, 모두 같으면 <see cref="Sort"/> 순서다.</summary>
    public IReadOnlyList<StatSort> StatSorts { get; init; } = [];

    /// <summary>전체 매물이 아니라 <see cref="Sort"/> 순서로 앞쪽 50개 안에서만 수치로 정렬할지.</summary>
    public bool SortsFrontOnly { get; init; }

    /// <summary>수치 정렬이 있고, 찾는 대상에 옵션이나 장비 수치가 있는지.</summary>
    public bool SortsByStats => StatSorts.Count > 0 && Target.HasFilters;

    /// <summary>거래소에 보내는 정렬 하나로 순서가 모두 정해지는지. 거래소는 수치가 같으면 싼 것부터 준다(2026-12-28 확인).</summary>
    internal bool IsSortedByTrade => !SortsByStats || (!SortsFrontOnly && StatSorts is [{ SameIds.Count: 0 }] && Sort == SearchSort.PriceAscending);

    /// <summary>매물에 함께 적어 달라고 할 합계 옵션. 달라고 하지 않으면 거래소가 합계를 알려 주지 않는다.</summary>
    internal IReadOnlyList<string> TotalIds => !Target.HasMods ? [] :
        [.. StatGroups.SelectMany(group => group.Stats).Select(stat => stat.StatId).Concat(StatSorts.Select(sort => sort.Id))
            .Where(id => id.StartsWith("pseudo.", StringComparison.Ordinal)).Distinct()];

    /// <summary>거래소 희귀도 값(normal, magic, rare, unique, nonunique). null이면 모두.</summary>
    public string? Rarity { get; init; }

    /// <summary>타락한 것만(true), 타락하지 않은 것만(false). null이면 모두.</summary>
    public bool? Corrupted { get; init; }

    /// <summary>아이템 레벨 최솟값. 젬이면 젬 레벨 최솟값.</summary>
    public int? MinLevel { get; init; }

    /// <summary>아이템 레벨(젬이면 젬 레벨) 최댓값.</summary>
    public int? MaxLevel { get; init; }

    /// <summary>아이템 종류를 좁히는 분류 id. 이름을 글자로 찾거나 이름 없이 찾을 때만 쓴다.</summary>
    public string? Category { get; init; }

    public IReadOnlyList<StatGroup> StatGroups { get; init; } = [];

    /// <summary>그 밖의 필터. 찾는 아이템에 뜻이 없는 것은 보내지 않는다.</summary>
    public IReadOnlyList<TradeFilterValue> Filters { get; init; } = [];

    /// <summary>화폐류에서 필요한 개수. 재고가 이보다 적은 매물은 뺀다.</summary>
    public int Quantity { get; init; } = 1;

    /// <summary>아이템 거래소에 보낼지.</summary>
    public bool UsesItemSearch => Target.Kind != SearchTargetKind.Exchange || (Target.AlsoInItemSearch && Method is not (BuyMethod.InPerson or BuyMethod.InPersonSameLeague));

    /// <summary>화폐 거래소(여러 개 묶음 거래)에 보낼지. 만나서 거래하는 방식이라 즉시 구입만 볼 때는 뺀다.</summary>
    public bool UsesExchange => Target.Kind == SearchTargetKind.Exchange && Method != BuyMethod.Instant;

    /// <summary>값을 좁히는 조건이 하나도 없는지. 이때만 시세표 값이 찾는 것과 맞는다.</summary>
    public bool IsPlain => (MinLevel ?? MaxLevel) is null && Corrupted is null && Quantity == 1 && StatGroups.All(group => group.Stats.Count == 0)
        && Filters.All(filter => filter.IsEmpty);

    /// <summary>받은 매물만 보고도 거를 수 있는 조건과 정렬을 other의 것으로 바꾼다. 나머지가 같은지 견줄 때 쓴다.</summary>
    internal ItemSearchQuery Like(ItemSearchQuery other) => this with
    {
        Method = other.Method,
        Sort = other.Sort,
        StatSorts = other.StatSorts,
        SortsFrontOnly = other.SortsFrontOnly,
        Rarity = other.Rarity,
        Corrupted = other.Corrupted,
        MinLevel = other.MinLevel,
        MaxLevel = other.MaxLevel,
        Quantity = other.Quantity,
    };

    /// <summary>받은 매물만 보고도 거를 수 있는 조건이 모두 wider와 같거나 더 좁은지.</summary>
    internal bool IsWithin(ItemSearchQuery wider)
    {
        // 접속한 리그와 접속하지 않은 판매자는 받은 매물만으로 가릴 수 없다.
        var method = Method == wider.Method || (wider.Method == BuyMethod.All && Method is BuyMethod.Instant or BuyMethod.InPerson);
        var rarity = Rarity == wider.Rarity || (wider.Rarity is null && Rarity is "normal" or "magic" or "rare" or "unique" or "nonunique");
        var corrupted = Corrupted == wider.Corrupted || wider.Corrupted is null;
        // 젬 레벨은 매물에서 따로 읽어 두지 않는다.
        var level = Target.IsGem
            ? MinLevel == wider.MinLevel && MaxLevel == wider.MaxLevel
            : (wider.MinLevel is null || MinLevel >= wider.MinLevel) && (wider.MaxLevel is null || MaxLevel <= wider.MaxLevel);
        return method && rarity && corrupted && level && Quantity >= wider.Quantity;
    }

    /// <summary>받아 둔 매물이 이 검색에도 맞는지. IsWithin이 참인 검색의 매물에만 뜻이 있다.</summary>
    internal bool Accepts(MarketListing listing)
    {
        var method = Method switch
        {
            BuyMethod.Instant => listing.Venue == MarketVenue.Instant,
            BuyMethod.InPerson => listing.Venue != MarketVenue.Instant,
            _ => true,
        };
        if (!method || (listing.Venue == MarketVenue.Bulk && listing.Stock is { } stock && stock < Quantity))
        {
            return false;
        }

        if (Target.HasRarity && Rarity is not null
            && (Rarity == "nonunique" ? listing.Rarity is null or "Unique" : !string.Equals(listing.Rarity, Rarity, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (Target.CanBeCorrupted && Corrupted is { } corrupted && listing.Corrupted != corrupted)
        {
            return false;
        }

        return !Target.HasMods || Target.IsGem || ((MinLevel is null || listing.ItemLevel >= MinLevel) && (MaxLevel is null || listing.ItemLevel <= MaxLevel));
    }

    /// <summary>아이템 거래소(trade2/search) 요청 본문.</summary>
    public JsonObject BuildSearch()
    {
        var query = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = StatusOption() },
        };
        var filters = new JsonObject();
        var category = Target.CanNarrowCategory ? Category : null;

        switch (Target.Kind)
        {
            case SearchTargetKind.Unique:
                // 베이스가 둘인 고유 아이템(룬숙련 등)도 모두 나오게 이름으로만 찾는다.
                query["name"] = Target.Value;
                break;
            case SearchTargetKind.BaseType:
                query["type"] = Target.Value;
                break;
            case SearchTargetKind.Exchange:
                query["type"] = Target.Text;
                break;
            case SearchTargetKind.ItemKind:
                category = Target.Value;
                break;
            case SearchTargetKind.Term:
                query["term"] = Target.Value;
                break;
        }

        if (category is not null)
        {
            Add("type_filters", "category", new JsonObject { ["option"] = category });
        }

        var groups = Target.HasMods ? StatGroups.Where(group => group.Stats.Count > 0).SelectMany(group => StatQuery.ToJson(group, category ?? Target.Category)).ToArray<JsonNode?>() : [];
        query["stats"] = groups.Length > 0 ? new JsonArray(groups) : new JsonArray(new JsonObject { ["type"] = "and", ["filters"] = new JsonArray() });

        if (Target.HasRarity && Rarity is not null)
        {
            Add("type_filters", "rarity", new JsonObject { ["option"] = Rarity });
        }

        if (Target.CanBeCorrupted && Corrupted is { } corrupted)
        {
            Add("misc_filters", "corrupted", new JsonObject { ["option"] = corrupted ? "true" : "false" });
        }

        if ((MinLevel ?? MaxLevel) is not null && (Target.IsGem || Target.HasMods))
        {
            var level = new JsonObject();
            SetRange(level, MinLevel, MaxLevel);
            if (Target.IsGem)
            {
                Add("misc_filters", "gem_level", level);
            }
            else
            {
                Add("type_filters", "ilvl", level);
            }
        }

        if (Target.HasFilters)
        {
            foreach (var value in Filters.Where(value => !value.IsEmpty && value.Filter.Applies(category ?? Target.Category)))
            {
                Add(value.Filter.Group, value.Filter.Id, value.ToJson());
            }
        }

        if (filters.Count > 0)
        {
            query["filters"] = filters;
        }

        void Add(string group, string id, JsonObject value)
        {
            if (filters[group] is null)
            {
                filters[group] = new JsonObject { ["filters"] = new JsonObject() };
            }

            filters[group]!["filters"]![id] = value;
        }

        return new JsonObject
        {
            ["query"] = query,
            // 거래소는 정렬 기준을 하나만 받는다. 나머지 기준은 ItemSearchService가 맞춘다.
            ["sort"] = Sort switch
            {
                _ when SortsByStats && !SortsFrontOnly => new JsonObject { [StatSorts[0].TradeKey] = StatSorts[0].Descending ? "desc" : "asc" },
                SearchSort.PriceDescending => new JsonObject { ["price"] = "desc" },
                SearchSort.Newest => new JsonObject { ["indexed"] = "desc" },
                _ => new JsonObject { ["price"] = "asc" },
            },
        };
    }

    /// <summary>화폐 거래소(trade2/exchange) 요청 본문.</summary>
    public JsonObject BuildExchange()
    {
        var have = new JsonArray();
        foreach (var id in PriceCheckPlanner.DefaultHaveCurrencies.Where(id => id != Target.Value))
        {
            have.Add(id);
        }

        return new JsonObject
        {
            ["query"] = new JsonObject
            {
                ["status"] = new JsonObject { ["option"] = Method is BuyMethod.InPersonSameLeague or BuyMethod.IncludeOffline ? MethodStatus() : ListingStatus.Online },
                ["have"] = have,
                ["want"] = new JsonArray(Target.Value),
            },
            ["sort"] = new JsonObject { ["have"] = "asc" },
            ["engine"] = "new",
        };
    }

    internal static void SetRange(JsonObject target, double? min, double? max)
    {
        if (min is not null)
        {
            target["min"] = min;
        }

        if (max is not null)
        {
            target["max"] = max;
        }
    }

    private string StatusOption()
    {
        if (Target.Kind == SearchTargetKind.Exchange)
        {
            // 만나서 사는 화폐류는 화폐 거래소 쪽에서 묶음 가격까지 정확히 나오므로, 여기서는 즉시 구입만 찾는다.
            return ListingStatus.Securable;
        }

        return MethodStatus();
    }

    private string MethodStatus() =>
        Method switch
        {
            BuyMethod.Instant => ListingStatus.Securable,
            BuyMethod.InPerson => ListingStatus.Online,
            BuyMethod.InPersonSameLeague => "onlineleague",
            BuyMethod.IncludeOffline => "any",
            _ => "available",
        };
}
