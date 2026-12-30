using System.Text.Json.Nodes;

namespace Poe2PriceChecker.Core.Search;

/// <summary>옵션 묶음을 거래소 요청 글로 바꾼다. 시세 창과 거래소 검색 창이 함께 쓴다.</summary>
internal static class StatQuery
{
    /// <summary>
    /// 이름이 같은 옵션은 그중 하나만 붙어 있으면 된다. "모두 있음"에서는 그런 조건마다 "하나 이상" 묶음을 따로 만들고,
    /// 나머지 묶음은 id를 모두 늘어놓아도 뜻이 같다. 한 아이템에는 이름이 같은 옵션 가운데 하나만 붙기 때문이다.
    /// </summary>
    /// <param name="category">거래소 아이템 종류. 알면 이름이 같은 옵션 가운데 그 종류에 붙는 것만 넣는다.</param>
    public static IEnumerable<JsonObject> ToJson(StatGroup group, string? category = null)
    {
        if (group.Kind != StatGroupKind.And)
        {
            // 개수를 적지 않으면 하나만 맞아도 된다.
            yield return Group(group.Kind, group.Stats, category, group.Min ?? (group.Max is null ? 1 : null), group.Max);
            yield break;
        }

        var single = group.Stats.Where(stat => IdsOf(stat, category).Count == 1).ToList();
        if (single.Count > 0)
        {
            yield return Group(StatGroupKind.And, single, category);
        }

        foreach (var stat in group.Stats.Where(stat => IdsOf(stat, category).Count > 1))
        {
            yield return Group(StatGroupKind.Count, [stat], category, 1);
        }
    }

    private static IReadOnlyList<string> IdsOf(StatCondition stat, string? category) => SameNameStats.Narrow([.. stat.Ids], category);

    private static JsonObject Group(StatGroupKind kind, IReadOnlyList<StatCondition> stats, string? category, int? min = null, int? max = null)
    {
        var json = new JsonObject
        {
            ["type"] = kind.ToString().ToLowerInvariant(),
            ["filters"] = new JsonArray([.. stats.SelectMany(stat => IdsOf(stat, category).Select(id => Filter(id, stat)))]),
        };
        if (kind == StatGroupKind.Count)
        {
            var need = new JsonObject();
            if (min is not null)
            {
                need["min"] = min.Value;
            }

            if (max is not null)
            {
                need["max"] = max.Value;
            }

            json["value"] = need;
        }

        return json;
    }

    private static JsonNode Filter(string id, StatCondition stat)
    {
        var filter = new JsonObject { ["id"] = id, ["disabled"] = false };
        if ((stat.Min ?? stat.Max) is not null)
        {
            var value = new JsonObject();
            ItemSearchQuery.SetRange(value, stat.Min, stat.Max);
            filter["value"] = value;
        }

        return filter;
    }
}
