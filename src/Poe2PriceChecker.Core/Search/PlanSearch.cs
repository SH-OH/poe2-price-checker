using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.Core.Search;

/// <summary>시세 창의 검색 계획을 거래소 검색 창의 조건으로 옮긴다. 그래서 두 창이 같은 매물을 보여 준다.</summary>
public static class PlanSearch
{
    public static ItemSearchQuery From(PriceCheckPlan plan, ItemSearchIndex index)
    {
        var target = TargetOf(plan, index);
        if (target.Kind == SearchTargetKind.Exchange)
        {
            return new ItemSearchQuery(target);
        }

        return new ItemSearchQuery(target)
        {
            Method = plan.Status switch
            {
                ListingStatus.Securable => BuyMethod.Instant,
                ListingStatus.Online => BuyMethod.InPerson,
                _ => BuyMethod.IncludeOffline,
            },
            Rarity = target.HasRarity && !plan.CheckedHere.HasFlag(LocalChecks.Rarity) ? plan.RarityOption : null,
            Corrupted = plan.ExcludeCorrupted && !plan.CheckedHere.HasFlag(LocalChecks.Corrupted) && target.CanBeCorrupted ? false : null,
            MinLevel = target.IsGem ? plan.Item.GemLevel : plan.UseItemLevel ? plan.MinItemLevel : null,
            StatGroups = target.HasMods ? plan.StatGroups() : [],
            Filters = [.. FiltersOf(plan).Where(value => value.Filter.Applies(target.Category))],
        };
    }

    private static SearchTarget TargetOf(PriceCheckPlan plan, ItemSearchIndex index)
    {
        if (plan.ExchangeWant is { } want)
        {
            return Known(SearchTargetKind.Exchange, want.Id) ?? new SearchTarget(SearchTargetKind.Exchange, want.Text, "묶음 판매", want.Id);
        }

        if (plan.Name is { Length: > 0 } name)
        {
            return Known(SearchTargetKind.Unique, name) ?? new SearchTarget(SearchTargetKind.Unique, name, "고유", name, plan.Category?.Split('.')[0]);
        }

        var gem = plan.Item.Rarity == ItemRarity.Gem;
        if (plan.BaseType is { } type && (plan.UseBaseType || gem))
        {
            // 경로석처럼 화폐 거래소에서도 파는 베이스는 목록에 화폐류로만 있다. 장비로 찾던 것이므로 베이스 유형으로 만든다.
            var group = gem ? "gem" : plan.Category?.Split('.')[0];
            return Known(SearchTargetKind.BaseType, type) ?? new SearchTarget(SearchTargetKind.BaseType, type, ItemKinds.GroupLabel(group ?? string.Empty), type, group);
        }

        if (plan.Category is { } category)
        {
            var label = ItemClasses.All.FirstOrDefault(entry => entry.TradeCategory == category)?.Korean ?? category;
            return Known(SearchTargetKind.ItemKind, category) ?? new SearchTarget(SearchTargetKind.ItemKind, label, "종류 전체", category);
        }

        return SearchTarget.Anything;

        SearchTarget? Known(SearchTargetKind kind, string value) => index.FindTarget(kind, value);
    }

    private static IEnumerable<TradeFilterValue> FiltersOf(PriceCheckPlan plan)
    {
        if (plan.UseSockets && plan.MinSockets is { } sockets)
        {
            yield return new TradeFilterValue(Filter("rune_sockets")) { Min = sockets };
        }

        if (plan.UseWearLevel && (plan.MinWearLevel ?? plan.MaxWearLevel) is not null)
        {
            yield return new TradeFilterValue(Filter("lvl")) { Min = plan.MinWearLevel, Max = plan.MaxWearLevel };
        }

        if (plan.OnePerSeller && !plan.CheckedHere.HasFlag(LocalChecks.OnePerSeller))
        {
            yield return new TradeFilterValue(Filter("collapse")) { Option = "true" };
        }

        foreach (var value in plan.Values.Where(value => value.Enabled))
        {
            yield return new TradeFilterValue(value.Filter) { Min = value.Min };
        }

        static TradeFilter Filter(string id) => TradeFilters.Get(id);
    }
}
