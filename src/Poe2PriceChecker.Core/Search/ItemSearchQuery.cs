using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Pricing;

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
}

public enum SearchSort
{
    PriceAscending,
    PriceDescending,
    Newest,
}

/// <summary>검색에 넣은 옵션 조건 하나.</summary>
public sealed record StatCondition(string StatId, double? Min);

/// <summary>거래소 검색 한 번의 조건.</summary>
public sealed record ItemSearchQuery(SearchTarget Target)
{
    public BuyMethod Method { get; init; } = BuyMethod.All;
    public SearchSort Sort { get; init; } = SearchSort.PriceAscending;

    /// <summary>거래소 희귀도 값(normal, magic, rare, unique, nonunique). null이면 모두.</summary>
    public string? Rarity { get; init; }

    /// <summary>타락한 것만(true), 타락하지 않은 것만(false). null이면 모두.</summary>
    public bool? Corrupted { get; init; }

    /// <summary>아이템 레벨 최솟값. 젬이면 젬 레벨 최솟값.</summary>
    public int? MinLevel { get; init; }

    public IReadOnlyList<StatCondition> Stats { get; init; } = [];

    /// <summary>화폐류에서 필요한 개수. 재고가 이보다 적은 매물은 뺀다.</summary>
    public int Quantity { get; init; } = 1;

    /// <summary>아이템 거래소에 보낼지.</summary>
    public bool UsesItemSearch => Target.Kind != SearchTargetKind.Exchange || (Target.AlsoInItemSearch && Method != BuyMethod.InPerson);

    /// <summary>화폐 거래소(여러 개 묶음 거래)에 보낼지. 만나서 거래하는 방식이라 즉시 구입만 볼 때는 뺀다.</summary>
    public bool UsesExchange => Target.Kind == SearchTargetKind.Exchange && Method != BuyMethod.Instant;

    /// <summary>아이템 거래소(trade2/search) 요청 본문.</summary>
    public JsonObject BuildSearch()
    {
        var query = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = StatusOption() },
        };
        var type = new JsonObject();
        var misc = new JsonObject();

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
                type["category"] = new JsonObject { ["option"] = Target.Value };
                break;
            case SearchTargetKind.Term:
                query["term"] = Target.Value;
                break;
        }

        var stats = new JsonArray();
        if (Target.HasMods)
        {
            foreach (var stat in Stats)
            {
                var filter = new JsonObject { ["id"] = stat.StatId, ["disabled"] = false };
                if (stat.Min is { } min)
                {
                    filter["value"] = new JsonObject { ["min"] = min };
                }

                stats.Add(filter);
            }

            if (Corrupted is { } corrupted)
            {
                misc["corrupted"] = new JsonObject { ["option"] = corrupted ? "true" : "false" };
            }
        }

        query["stats"] = new JsonArray(new JsonObject { ["type"] = "and", ["filters"] = stats });

        if (Target.HasRarity && Rarity is not null)
        {
            type["rarity"] = new JsonObject { ["option"] = Rarity };
        }

        if (MinLevel is { } level)
        {
            if (Target.IsGem)
            {
                misc["gem_level"] = new JsonObject { ["min"] = level };
            }
            else if (Target.HasMods)
            {
                type["ilvl"] = new JsonObject { ["min"] = level };
            }
        }

        var filters = new JsonObject();
        if (type.Count > 0)
        {
            filters["type_filters"] = new JsonObject { ["filters"] = type };
        }

        if (misc.Count > 0)
        {
            filters["misc_filters"] = new JsonObject { ["filters"] = misc };
        }

        if (filters.Count > 0)
        {
            query["filters"] = filters;
        }

        return new JsonObject
        {
            ["query"] = query,
            ["sort"] = Sort switch
            {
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
                ["status"] = new JsonObject { ["option"] = ListingStatus.Online },
                ["have"] = have,
                ["want"] = new JsonArray(Target.Value),
            },
            ["sort"] = new JsonObject { ["have"] = "asc" },
            ["engine"] = "new",
        };
    }

    private string StatusOption()
    {
        if (Target.Kind == SearchTargetKind.Exchange)
        {
            // 만나서 사는 화폐류는 화폐 거래소 쪽에서 묶음 가격까지 정확히 나오므로, 여기서는 즉시 구입만 찾는다.
            return ListingStatus.Securable;
        }

        return Method switch
        {
            BuyMethod.Instant => ListingStatus.Securable,
            BuyMethod.InPerson => ListingStatus.Online,
            _ => "available",
        };
    }
}
