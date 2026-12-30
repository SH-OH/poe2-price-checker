namespace Poe2PriceChecker.Core.Search;

/// <summary>
/// 이름이 같은 거래소 옵션 가운데 아이템 종류에 실제로 붙는 것을 고른다. 하나로 정해지면 "이 중 하나" 묶음이 필요 없어 조건 수를 아낀다.
/// 어느 종류에 어느 것이 붙는지는 2026-12-30 카카오 거래소의 매물 수로 확인했다. 확인하지 못한 종류에는 전처럼 모두 넣는다.
/// </summary>
internal static class SameNameStats
{
    private const string Staff = "stat_2886964002";
    private const string Wand = "stat_586295982";
    private const string Focus = "stat_3217704906";

    /// <summary>무기로 직접 때리는 종류. 치명타 확률과 흡수가 그 무기에만 적용되는 옵션으로 붙는다.</summary>
    private static readonly HashSet<string> Martial =
    [
        "weapon.bow", "weapon.crossbow", "weapon.claw", "weapon.dagger", "weapon.oneaxe", "weapon.onemace", "weapon.onesword", "weapon.flail",
        "weapon.twoaxe", "weapon.twomace", "weapon.twosword", "weapon.warstaff", "weapon.spear", "weapon.talisman",
    ];

    /// <summary>(전체 적용, 그 무기에만 적용)</summary>
    private static readonly (string Global, string Local)[] Pairs =
    [
        ("stat_587431675", "stat_2375316951"), // 치명타 확률 증가
        ("stat_2557965901", "stat_55876295"), // 물리 공격 피해를 생명력으로 흡수
        ("stat_707457662", "stat_669069897"), // 물리 공격 피해를 마나로 흡수
    ];

    public static IReadOnlyList<string> Narrow(IReadOnlyList<string> ids, string? category)
    {
        if (ids.Count < 2 || Wanted(ids, category) is not { } number)
        {
            return ids;
        }

        var one = ids.Where(id => id.EndsWith('.' + number, StringComparison.Ordinal)).ToList();
        return one.Count == 1 ? one : ids;
    }

    private static string? Wanted(IReadOnlyList<string> ids, string? category)
    {
        if (category is null)
        {
            return null;
        }

        bool Has(string number) => ids.Any(id => id.EndsWith('.' + number, StringComparison.Ordinal));
        if (Has(Staff) && Has(Wand))
        {
            return category switch
            {
                "weapon.staff" => Staff,
                "weapon.wand" => Wand,
                "armour.focus" => Focus,
                _ => null,
            };
        }

        var pair = Pairs.FirstOrDefault(pair => Has(pair.Global) && Has(pair.Local));
        return pair.Global is null ? null
            : Martial.Contains(category) ? pair.Local
            : category.StartsWith("accessory.", StringComparison.Ordinal) || category == "armour.gloves" ? pair.Global
            : null;
    }
}
