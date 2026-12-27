using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Parsing;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>검색 계획을 거래소 요청 본문(JSON)으로 바꾼다.</summary>
public static class TradeQueryBuilder
{
    public static JsonObject BuildSearch(PriceCheckPlan plan)
    {
        var query = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = plan.Status },
        };

        if (!string.IsNullOrEmpty(plan.Name))
        {
            query["name"] = plan.Name;
        }

        var useType = plan.BaseType is not null && (plan.UseBaseType || plan.Name is not null || plan.Item.Rarity == ItemRarity.Gem);
        if (useType)
        {
            query["type"] = plan.BaseType;
        }

        var filters = new JsonArray();
        var group = new JsonObject
        {
            ["type"] = "and",
            ["filters"] = filters,
        };
        var groups = new JsonArray(group);
        foreach (var stat in plan.Stats.Where(stat => stat.Enabled))
        {
            if (stat.Others.Count == 0)
            {
                filters.Add(StatFilterNode(stat.Match.Stat.Id, stat.Min));
                continue;
            }

            groups.Add(new JsonObject
            {
                ["type"] = "count",
                ["value"] = new JsonObject { ["min"] = 1 },
                ["filters"] = new JsonArray([.. stat.Others.Prepend(stat.Match.Stat.Id).Select(id => StatFilterNode(id, stat.Min))]),
            });
        }

        if (plan.SearchesWithOneMissing)
        {
            group["type"] = "count";
            group["value"] = new JsonObject { ["min"] = filters.Count - 1 };
        }

        query["stats"] = groups;

        var typeFilters = new JsonObject();
        if (plan.RarityOption is not null)
        {
            typeFilters["rarity"] = new JsonObject { ["option"] = plan.RarityOption };
        }

        if (plan.Category is not null && !useType)
        {
            typeFilters["category"] = new JsonObject { ["option"] = plan.Category };
        }

        var miscFilters = new JsonObject();
        if (plan.UseItemLevel && plan.MinItemLevel is { } itemLevel)
        {
            miscFilters["ilvl"] = new JsonObject { ["min"] = itemLevel };
        }

        if (plan.Item.Rarity == ItemRarity.Gem && plan.Item.GemLevel is { } gemLevel)
        {
            miscFilters["gem_level"] = new JsonObject { ["min"] = gemLevel };
        }

        if (plan.ExcludeCorrupted)
        {
            miscFilters["corrupted"] = new JsonObject { ["option"] = "false" };
        }

        var allFilters = new JsonObject();
        if (plan.UseSockets && plan.MinSockets is { } sockets)
        {
            allFilters["equipment_filters"] = new JsonObject
            {
                ["filters"] = new JsonObject { ["rune_sockets"] = new JsonObject { ["min"] = sockets } },
            };
        }

        if (plan.OnePerSeller)
        {
            allFilters["trade_filters"] = new JsonObject
            {
                ["filters"] = new JsonObject { ["collapse"] = new JsonObject { ["option"] = "true" } },
            };
        }

        if (typeFilters.Count > 0)
        {
            allFilters["type_filters"] = new JsonObject { ["filters"] = typeFilters };
        }

        if (miscFilters.Count > 0)
        {
            allFilters["misc_filters"] = new JsonObject { ["filters"] = miscFilters };
        }

        if (plan.UseWearLevel && (plan.MinWearLevel ?? plan.MaxWearLevel) is not null)
        {
            var level = new JsonObject();
            if (plan.MinWearLevel is { } from)
            {
                level["min"] = from;
            }

            if (plan.MaxWearLevel is { } to)
            {
                level["max"] = to;
            }

            allFilters["req_filters"] = new JsonObject { ["filters"] = new JsonObject { ["lvl"] = level } };
        }

        if (allFilters.Count > 0)
        {
            query["filters"] = allFilters;
        }

        return new JsonObject
        {
            ["query"] = query,
            ["sort"] = new JsonObject { ["price"] = "asc" },
        };
    }

    private static JsonObject StatFilterNode(string id, double? min)
    {
        var filter = new JsonObject
        {
            ["id"] = id,
            ["disabled"] = false,
        };
        if (min is { } value)
        {
            filter["value"] = new JsonObject { ["min"] = value };
        }

        return filter;
    }

    public static JsonObject BuildExchange(PriceCheckPlan plan)
    {
        if (plan.ExchangeWant is null)
        {
            throw new InvalidOperationException("환전 검색할 아이템이 없습니다.");
        }

        var have = new JsonArray();
        foreach (var id in plan.ExchangeHave)
        {
            have.Add(id);
        }

        return new JsonObject
        {
            ["query"] = new JsonObject
            {
                // 환전 검색은 즉시 구매(securable)를 지원하지 않아 접속 중(online)으로 찾는다.
                ["status"] = new JsonObject { ["option"] = plan.Status == ListingStatus.Securable ? ListingStatus.Online : plan.Status },
                ["have"] = have,
                ["want"] = new JsonArray(plan.ExchangeWant.Id),
            },
            ["sort"] = new JsonObject { ["have"] = "asc" },
            ["engine"] = "new",
        };
    }
}
