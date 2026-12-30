using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Search;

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

        var groups = plan.StatGroups().SelectMany(group => StatQuery.ToJson(group, plan.Category)).ToArray<JsonNode?>();
        query["stats"] = groups.Length > 0 ? new JsonArray(groups) : new JsonArray(new JsonObject { ["type"] = "and", ["filters"] = new JsonArray() });

        var typeFilters = new JsonObject();
        if (plan.RarityOption is not null && !plan.CheckedHere.HasFlag(LocalChecks.Rarity))
        {
            typeFilters["rarity"] = new JsonObject { ["option"] = plan.RarityOption };
        }

        if (plan.Category is not null && !useType)
        {
            typeFilters["category"] = new JsonObject { ["option"] = plan.Category };
        }

        if (plan.UseItemLevel && plan.MinItemLevel is { } itemLevel)
        {
            typeFilters["ilvl"] = new JsonObject { ["min"] = itemLevel };
        }

        var miscFilters = new JsonObject();
        if (plan.Item.Rarity == ItemRarity.Gem && plan.Item.GemLevel is { } gemLevel)
        {
            miscFilters["gem_level"] = new JsonObject { ["min"] = gemLevel };
        }

        if (plan.ExcludeCorrupted && !plan.CheckedHere.HasFlag(LocalChecks.Corrupted))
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

        if (plan.OnePerSeller && !plan.CheckedHere.HasFlag(LocalChecks.OnePerSeller))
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

        foreach (var value in plan.Values.Where(value => value.Enabled))
        {
            if (allFilters[value.Filter.Group] is not JsonObject group)
            {
                allFilters[value.Filter.Group] = group = new JsonObject { ["filters"] = new JsonObject() };
            }

            group["filters"]![value.Filter.Id] = new TradeFilterValue(value.Filter) { Min = value.Min }.ToJson();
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
