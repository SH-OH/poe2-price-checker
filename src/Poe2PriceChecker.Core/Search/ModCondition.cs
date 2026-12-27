using System.Globalization;
using System.Text.RegularExpressions;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Search;

/// <summary>매물에 적힌 옵션으로 만든 검색 조건.</summary>
/// <param name="Min">채워 둘 최소. 이 매물만큼 좋거나 더 좋은 것을 찾는다. 없으면 비워 둔다.</param>
/// <param name="Max">채워 둘 최대. 줄어들수록 좋은 옵션에만 있다.</param>
/// <param name="RangeText">조건 옆에 보여 줄 범위. 최소와 최대 칸에 적는 값과 같은 부호다. 모르면 null.</param>
public sealed partial record ModCondition(StatDefinition Stat, double? Min, double? Max, string? RangeText)
{
    /// <summary>붙은 방법이 달라도 "일반"으로 찾으면 함께 나오는 분류. 2026-12-27 카카오 거래소에서 확인했다.</summary>
    private static readonly HashSet<string> FoundAsExplicit = ["fractured", "desecrated", "crafted"];

    /// <summary>검색 조건으로 쓸 수 없는 옵션이면 null.</summary>
    public static ModCondition? From(ListedMod mod, ItemSearchIndex index)
    {
        if (mod.SearchId is not { } id || id.IndexOf('.') is not (> 0 and var dot))
        {
            return null;
        }

        // 사는 사람에게는 옵션이 어떻게 붙었는지보다 무엇이 붙었는지가 중요하므로 일반 옵션으로 넓게 찾는다.
        var wide = FoundAsExplicit.Contains(id[..dot]) ? index.FindStat("explicit" + id[dot..]) : null;
        if ((wide ?? index.FindStat(id)) is not { } stat)
        {
            return null;
        }

        var value = ValueOf(mod, stat.Text);
        var range = Rolls(mod.Ranges) ? $"{Number(mod.Ranges!.Average(one => one.Min))}~{Number(mod.Ranges!.Average(one => one.Max))}" : null;
        return value switch
        {
            null => new ModCondition(stat, null, null, null),
            // "-14%"처럼 음수로 적힌 수치는 클수록 좋다.
            >= 0 => new ModCondition(stat, value, null, range),
            _ when HasMinus(mod.Text) => new ModCondition(stat, value, null, range),
            // "57% 감소"는 단계가 있으면 장비에 붙는 좋은 옵션이라 많이 줄수록 좋다. 고유 아이템에서는 어느 쪽이 좋은지 알 수 없어 비워 둔다.
            _ => new ModCondition(stat, null, mod.Tier is null ? null : value, range),
        };
    }

    /// <summary>거래소가 이 옵션을 찾을 때 견주는 값. 수치가 둘이면("5~20 피해 추가") 평균이다. 수치가 없는 옵션이면 null.</summary>
    internal static double? ValueOf(ListedMod mod, string statText)
    {
        var (pattern, numbers) = StatText.FromItemLine(mod.Text);
        var bare = StatText.SplitQualifier(statText)?.Text ?? statText;
        var (statPattern, slots) = StatText.FromTradeText(bare);
        if (slots.Length != numbers.Count)
        {
            return null;
        }

        var values = numbers.Where((_, at) => slots[at]).ToList();
        if (values.Count == 0)
        {
            return null;
        }

        // 거래소는 "13% 감소"를 "#% 증가"의 -13으로 다룬다. 범위의 부호가 그것을 알려 준다. 범위가 없으면 문구가 같은지로 가린다.
        var average = values.Average();
        var negative = mod.Category == "pseudo" ? average < 0
            : mod.Ranges is { } ranges && ranges.All(range => range.Max <= 0) ? true
            : mod.Ranges is { } positive && positive.All(range => range.Min >= 0) ? false
            : pattern == statPattern ? average < 0
            : average > 0;
        return Math.Round(negative ? -Math.Abs(average) : Math.Abs(average), 2);
    }

    /// <summary>거래소가 이 옵션으로 정렬할 때 견주는 매물의 수치. 옵션이 붙지 않았으면 null.</summary>
    internal static double? ValueIn(MarketListing listing, StatDefinition stat)
    {
        var values = listing.Mods.Concat(listing.Totals).Where(mod => mod.SearchId is { } id
                && (id == stat.Id || (stat.Category == "explicit" && id.IndexOf('.') is > 0 and var dot && FoundAsExplicit.Contains(id[..dot]) && "explicit" + id[dot..] == stat.Id)))
            .Select(mod => ValueOf(mod, stat.Text) ?? 0).ToList();
        return values.Count > 0 ? values.Sum() : null;
    }

    private static bool Rolls(IReadOnlyList<Parsing.RollRange>? ranges) => ranges is { Count: > 0 } && ranges.Any(range => range.Min != range.Max);

    internal static bool HasMinus(string text) => MinusNumber().IsMatch(text);

    public static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"(?<![\d~])-\d")]
    private static partial Regex MinusNumber();
}
