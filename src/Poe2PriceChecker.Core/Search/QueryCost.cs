using System.Text.Json.Nodes;

namespace Poe2PriceChecker.Core.Search;

/// <summary>
/// 거래소가 "쿼리가 너무 복잡합니다"라고 거절할지 어림하는 점수.
/// 거래소는 2026-12-30 낮에 로그인하지 않은 검색이 쓸 수 있는 조건 수를 크게 줄였다. 계산법은 공개되어 있지 않아서,
/// 그날 카카오 거래소에 여러 가지로 물어본 결과와 맞는 식을 만들었다. 다시 바뀔 수 있으므로 거절당했을 때만 쓴다.
/// </summary>
public static class QueryCost
{
    /// <summary>2026-12-30에 잰, 로그인하지 않은 검색이 쓸 수 있는 점수. 예: 아이템 종류(2점)와 옵션 3개.</summary>
    public const int GuestLimit = 5;

    /// <summary>판매자 필터는 이것 하나와 베이스 유형만으로도 거절당했다.</summary>
    private const int AccountCost = 4;

    /// <summary>
    /// 옵션은 하나에 1점이다. 옵션 묶음은 둘째부터 1점씩이고, "모두 있음"이 아닌 묶음은 1점이 더 붙는다.
    /// 필터는 하나에 1점에 필터 묶음마다 1점이 더 붙고, 필터가 있으면 이름과 베이스 유형도 1점씩이다.
    /// </summary>
    public static int Of(JsonObject body)
    {
        if (body["query"] is not JsonObject query)
        {
            return 0;
        }

        var groups = (query["stats"] as JsonArray ?? []).Select(group => (Kind: (string?)group!["type"], Count: (group["filters"] as JsonArray)?.Count ?? 0))
            .Where(group => group.Count > 0).ToList();
        var cost = groups.Sum(group => group.Count + (group.Kind == "and" ? 0 : 1)) + Math.Max(0, groups.Count - 1);

        var filters = (query["filters"] as JsonObject ?? []).Select(group => group.Value?["filters"] as JsonObject ?? []).Where(group => group.Count > 0).ToList();
        cost += filters.Sum(group => 1 + group.Sum(filter => filter.Key == "account" ? AccountCost : 1));
        return filters.Count == 0 ? cost : cost + (query.ContainsKey("name") ? 1 : 0) + (query.ContainsKey("type") ? 1 : 0);
    }
}
