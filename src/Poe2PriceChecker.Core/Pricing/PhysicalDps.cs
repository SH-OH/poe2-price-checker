using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>
/// 물리 무기를 옵션 대신 초당 물리 피해로 바꿔 찾을지 정한다.
/// 2026-12-31에 카카오의 활, 석궁, 창, 육척봉, 대형 망치로 견줘 보니, 늘 초당 피해로 찾으면 값이 더 낮게 나오는 무기가 많았다.
/// 옵션으로 찾은 무기들이 내 것보다 훨씬 약할 때만 다시 찾아 더 높은 쪽을 쓰면, 낮아지는 것 없이 좋은 무기의 값이 바로잡혔다.
/// </summary>
internal static class PhysicalDps
{
    public const string FilterId = "pdps";

    /// <summary>내 무기가 견준 무기들의 가운데보다 이만큼 강하면 다시 찾는다.</summary>
    private const double MuchStronger = 1.25;

    /// <summary>값을 견줄 때 보는, 가장 싼 매물의 수.</summary>
    private const int Cheapest = 5;

    /// <summary>초당 물리 피해에 이미 들어 있는 옵션: 물리 피해 %, 물리 피해 추가, 공격 속도(무기).</summary>
    private static readonly string[] Included = ["explicit.stat_1509134228", "explicit.stat_1940865751", "explicit.stat_210067635"];

    public static bool Includes(StatFilter stat) => Included.Any(stat.Match.Stat.Is);

    /// <summary>
    /// 찾은 매물을 보니 초당 물리 피해로 다시 찾아 볼 만한지. 찾은 매물이 하나도 없을 때는 바꾸지 않는다.
    /// 그때는 터무니없이 비싼 매물 한두 개만 나오는 일이 많았다.
    /// </summary>
    public static bool ShouldTry(PriceCheckPlan plan, PriceCheckResult found)
    {
        if (plan.Edited || plan.AllowOneMissing || Filter(plan) is not { Enabled: false, Min: { } mine })
        {
            return false;
        }

        var others = found.Listings.Select(listing => listing.Detail?.FilterValues.GetValueOrDefault(FilterId)).OfType<double>().Where(value => value > 0).ToList();
        return others.Count > 0 && mine >= Median(others) * MuchStronger;
    }

    /// <summary>초당 물리 피해를 켜고, 그 안에 든 옵션은 끈다. 돌려준 것을 부르면 원래대로 돌아간다.</summary>
    public static Action Switch(PriceCheckPlan plan)
    {
        var stats = plan.Stats.Select(stat => stat.Enabled).ToList();
        var leftOut = plan.LeftOut.ToList();
        var conditions = plan.LeftOutConditions.ToList();
        var (here, blocked) = (plan.CheckedHere, plan.MissingBlocked);
        var filter = Filter(plan)!;

        // 거래소가 조건을 다 받지 않아 껐던 옵션도 다시 견줘서 고른다.
        foreach (var stat in plan.Stats)
        {
            stat.Enabled = (stat.Enabled || leftOut.Contains(stat)) && !Includes(stat);
        }

        plan.LeftOut.Clear();
        filter.Enabled = true;
        plan.SwitchedToDps = true;
        return () =>
        {
            for (var i = 0; i < stats.Count; i++)
            {
                plan.Stats[i].Enabled = stats[i];
            }

            filter.Enabled = false;
            plan.SwitchedToDps = false;
            plan.LeftOut.Clear();
            plan.LeftOut.AddRange(leftOut);
            plan.LeftOutConditions.Clear();
            plan.LeftOutConditions.AddRange(conditions);
            plan.CheckedHere = here;
            plan.MissingBlocked = blocked;
        };
    }

    /// <summary>다시 찾은 쪽이 더 비싼지. 환율을 몰라 견줄 수 없으면 처음 찾은 것을 쓴다.</summary>
    public static bool IsBetter(PriceCheckResult second, PriceCheckResult first) =>
        second.Listings.Count > 0 && (first.Listings.Count == 0 || (Value(second) is { } high && Value(first) is { } low && high > low));

    private static ValueFilter? Filter(PriceCheckPlan plan) => plan.Values.Find(value => value.Filter.Id == FilterId);

    private static double? Value(PriceCheckResult result)
    {
        var values = result.Listings.Select(listing => listing.Detail?.ExaltedValue).OfType<double>().Order().Take(Cheapest).ToList();
        return values.Count == 0 ? null : Median(values);
    }

    private static double Median(List<double> values)
    {
        var sorted = values.Order().ToList();
        return (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
    }
}
