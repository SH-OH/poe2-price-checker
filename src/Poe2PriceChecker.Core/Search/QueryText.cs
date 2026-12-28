using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Search;

/// <summary>검색 조건을 사람이 읽을 글로 바꾼다.</summary>
public static class QueryText
{
    /// <summary>무엇을 찾는지. 예: "헤드헌터", "장갑", "분노 (장갑)".</summary>
    public static string Title(ItemSearchQuery query)
    {
        var category = query.Category is { } id ? ItemKinds.All.FirstOrDefault(kind => kind.Id == id)?.Korean : null;
        return query.Target.Kind == SearchTargetKind.Any ? category ?? query.Target.Text
            : category is null ? query.Target.Text
            : $"{query.Target.Text} ({category})";
    }

    /// <summary>걸어 둔 조건을 한 줄로 이은 글. 조건이 없으면 빈 글이다.</summary>
    public static string Conditions(ItemSearchQuery query)
    {
        var target = query.Target;
        var parts = new List<string?>
        {
            query.Method switch
            {
                BuyMethod.Instant => "즉시 구입만",
                BuyMethod.InPerson => "직접 거래만",
                BuyMethod.InPersonSameLeague => "이 리그 접속자만",
                BuyMethod.IncludeOffline => "오프라인 포함",
                _ => null,
            },
            !target.HasRarity ? null : query.Rarity switch
            {
                "normal" => "일반",
                "magic" => "마법",
                "rare" => "희귀",
                "unique" => "고유",
                "nonunique" => "고유 빼고",
                "uniquefoil" => "고유 (반짝이)",
                _ => null,
            },
            !target.CanBeCorrupted ? null : query.Corrupted switch
            {
                true => "타락만",
                false => "타락 안 됨",
                _ => null,
            },
            TradeFilterValue.RangeText(query.MinLevel, query.MaxLevel) is { } level ? $"{(target.IsGem ? "젬 레벨" : "아이템 레벨")} {level}" : null,
        };
        parts.AddRange(target.HasMods ? query.StatGroups.Where(group => group.Stats.Count > 0).Select(GroupText) : []);
        parts.AddRange(query.Filters.Where(filter => !filter.IsEmpty).Select(filter => filter.Summary));
        parts.Add(query.Quantity > 1 ? $"{query.Quantity}개 이상" : null);
        parts.Add(query.SortsByStats ? $"정렬: {string.Join(" → ", query.StatSorts.Select(sort => $"{sort.Stat.Name} {(sort.Descending ? "높은 순" : "낮은 순")}"))}"
            : query.Sort switch
            {
                SearchSort.PriceDescending => "가장 비싼 순",
                SearchSort.Newest => "최근 올린 순",
                _ => null,
            });
        return string.Join(" · ", parts.Where(part => !string.IsNullOrEmpty(part)));
    }

    private static string GroupText(StatGroup group)
    {
        var stats = string.Join(", ", group.Stats.Select(stat => string.Join(' ', new[] { stat.Stat?.Name ?? stat.StatId, TradeFilterValue.RangeText(stat.Min, stat.Max) }.Where(part => part is not null))));
        return group.Kind switch
        {
            StatGroupKind.Count => $"이 중 {group.Min ?? 1}개: {stats}",
            StatGroupKind.Not => $"없어야 함: {stats}",
            StatGroupKind.If => $"있으면: {stats}",
            _ => stats,
        };
    }
}
