namespace Poe2PriceChecker.Core.Search;

/// <summary>
/// 희귀·마법 장비의 옵션에 매기는 점수. 부위마다 찾는 사람이 많은 옵션(핵심)과 있으면 좋은 옵션(보조)을 정해 두고, 단계가 좋을수록 많이 준다.
/// 2026-12-27 카카오 거래소 매물로 비싼 가격대일수록 점수가 높은지 확인했다. 가격을 맞히는 점수가 아니라 매물끼리 견주는 점수다.
/// </summary>
public static class GearScore
{
    private const string Life = "stat_3299347043";
    private const string Mana = "stat_1050105434";
    private const string Spirit = "stat_3981240776";
    private const string LocalEnergyShield = "stat_4052037485";
    private const string Rarity = "stat_3917489142";
    private const string AllAttributes = "stat_1379411836";
    private const string CastSpeed = "stat_2891184298";
    private const string MovementSpeed = "stat_2250533757";
    private const string CriticalChance = "stat_587431675";
    private const string CriticalDamage = "stat_3556824919";
    private const string SpellDamage = "stat_2974417149";
    private const string MinionLevel = "stat_2162097452";
    private const string MeleeLevel = "stat_9187492";
    private const string ProjectileLevel = "stat_1202301673";
    private const string AttackLevel = "stat_3035140377";

    private static readonly string[] ElementalResistances =
        ["stat_3372524247", "stat_4220027924", "stat_1671376347", "stat_2901986750", "stat_378817135", "stat_3393628375", "stat_3465022881"];

    private static readonly string[] ChaosResistances = ["stat_2923486259", "stat_378817135", "stat_3393628375", "stat_3465022881"];
    private static readonly string[] Resistances = [.. ElementalResistances.Union(ChaosResistances)];

    /// <summary>힘, 민첩, 지능.</summary>
    private static readonly string[] Attributes = ["stat_4080418644", "stat_3261801346", "stat_328541901"];

    /// <summary>방어구 자체의 방어도, 회피, 에너지 보호막 % 증가.</summary>
    private static readonly string[] LocalDefences =
        ["stat_1062208444", "stat_124859000", "stat_4015621042", "stat_2451402625", "stat_3321629045", "stat_1999113824", "stat_3523867985"];

    /// <summary>"공격 시 ... 피해 추가".</summary>
    private static readonly string[] AddedAttackDamage = ["stat_3032590688", "stat_1573130764", "stat_4067062424", "stat_1754445556"];

    /// <summary>모든 주문, 원소·카오스·물리 주문 스킬 레벨.</summary>
    private static readonly string[] SpellLevels =
        ["stat_124131830", "stat_591105508", "stat_2254480358", "stat_1545858329", "stat_4226189338", "stat_1600707273"];

    private static readonly string[] CasterCore =
    [
        SpellDamage, "stat_586295982", CastSpeed, "stat_737908626", "stat_274716455",
        // 피해의 일부를 추가 냉기, 번개, 화염 피해로 획득
        "stat_2505884597", "stat_3278136794", "stat_3015669065",
        .. SpellLevels,
    ];

    private static readonly (HashSet<string>, HashSet<string>) Caster = ([.. CasterCore], [Mana, LocalEnergyShield, "stat_4015621042"]);

    private static readonly Dictionary<string, (HashSet<string> Core, HashSet<string> Support)> Slots = new()
    {
        [ItemSlots.Boots] = ([MovementSpeed, Life, LocalEnergyShield, .. Resistances], [.. LocalDefences, .. Attributes]),
        [ItemSlots.BodyArmour] = ([Life, Spirit, .. Resistances, .. LocalDefences], [.. Attributes]),
        [ItemSlots.Gloves] = ([Life, "stat_681332047", MeleeLevel, .. Resistances, .. AddedAttackDamage], [.. LocalDefences, .. Attributes, CriticalChance, CriticalDamage]),
        [ItemSlots.Helmet] = ([Life, LocalEnergyShield, MinionLevel, .. Resistances], [.. Attributes, Mana, CriticalChance, CriticalDamage]),
        [ItemSlots.Belt] = ([Life, .. Resistances],
        [
            // 힘, 방어도, 플라스크, 호신부
            "stat_4080418644", "stat_809229260",
            "stat_51994685", "stat_1412217137", "stat_1836676211", "stat_644456512", "stat_731781020",
            "stat_1570770415", "stat_1389754388", "stat_3585532255", "stat_554899692",
        ]),
        [ItemSlots.Ring] = (
        [
            Life, Rarity, AllAttributes, CastSpeed, .. Resistances, .. AddedAttackDamage,
            // 화염, 냉기, 번개, 카오스 피해 % 증가
            "stat_3962278098", "stat_3291658075", "stat_2231156303", "stat_736967255",
        ], [.. Attributes, Mana]),
        [ItemSlots.Amulet] = (
        [
            Spirit, Life, "stat_983749596", "stat_3489782002", "stat_2482852589", CriticalChance, CriticalDamage, SpellDamage, CastSpeed, Rarity, AllAttributes,
            MeleeLevel, ProjectileLevel, MinionLevel, .. SpellLevels, .. Resistances,
        ], [.. Attributes, Mana]),
        [ItemSlots.AttackWeapon] = (
        [
            // 물리 피해 %, 추가 피해(물리, 화염, 냉기, 번개, 카오스), 공격 속도, 치명타 확률과 피해, 스킬 레벨, 추가 화살
            "stat_1509134228", "stat_1940865751", "stat_709508406", "stat_1037193709", "stat_3336890334", "stat_2223678961",
            "stat_210067635", "stat_2375316951", "stat_518292764", "stat_2694482655", ProjectileLevel, MeleeLevel, AttackLevel, "stat_2463230181",
        ], ["stat_387439868"]),
        [ItemSlots.Wand] = Caster,
        [ItemSlots.Staff] = Caster,
        [ItemSlots.Focus] = Caster,
        // 정신력 %, 접근해 있는 동료가 주는 피해 / 동료 공격 속도, 소환수 생명력
        [ItemSlots.Sceptre] = ([MinionLevel, "stat_3984865854", "stat_1798257884"], ["stat_1998951374", "stat_770672621"]),
    };

    /// <summary>합계 옵션으로 찾았을 때, 그 합계에 드는 옵션들.</summary>
    private static readonly Dictionary<string, string[]> Totals = new()
    {
        ["pseudo_total_life"] = [Life],
        ["pseudo_total_mana"] = [Mana],
        ["pseudo_total_energy_shield"] = [LocalEnergyShield, "stat_3489782002"],
        ["pseudo_increased_energy_shield"] = ["stat_2482852589"],
        ["pseudo_increased_movement_speed"] = [MovementSpeed],
        ["pseudo_total_fire_resistance"] = ["stat_3372524247", "stat_2901986750", "stat_378817135"],
        ["pseudo_total_cold_resistance"] = ["stat_4220027924", "stat_2901986750", "stat_3393628375"],
        ["pseudo_total_lightning_resistance"] = ["stat_1671376347", "stat_2901986750", "stat_3465022881"],
        ["pseudo_total_chaos_resistance"] = ChaosResistances,
        ["pseudo_total_elemental_resistance"] = ElementalResistances,
        ["pseudo_total_all_elemental_resistances"] = ["stat_2901986750"],
        ["pseudo_total_resistance"] = Resistances,
        ["pseudo_total_strength"] = ["stat_4080418644", AllAttributes],
        ["pseudo_total_dexterity"] = ["stat_3261801346", AllAttributes],
        ["pseudo_total_intelligence"] = ["stat_328541901", AllAttributes],
        ["pseudo_total_all_attributes"] = [AllAttributes],
        ["pseudo_total_attributes"] = [.. Attributes, AllAttributes],
    };

    /// <summary>옵션 기준이 있는 부위인지. 주얼, 플라스크, 방패 등은 없다.</summary>
    public static bool Knows(string? slot) => slot is not null && Slots.ContainsKey(slot);

    /// <summary>검색 조건에 넣은 옵션의 번호. 뺄 옵션(Not)은 원하는 것이 아니므로 넣지 않는다.</summary>
    public static IReadOnlySet<string> Wanted(ItemSearchQuery query)
    {
        var wanted = new HashSet<string>();
        foreach (var stat in query.Target.HasMods ? query.StatGroups.Where(group => group.Kind != StatGroupKind.Not).SelectMany(group => group.Stats) : [])
        {
            foreach (var full in stat.Ids)
            {
                // 거래소의 옵션 id는 "explicit.stat_3299347043"처럼 분류가 앞에 붙는다.
                var id = full[(full.IndexOf('.') + 1)..];
                wanted.UnionWith(Totals.TryGetValue(id, out var parts) ? parts : [id]);
            }
        }

        return wanted;
    }

    /// <summary>옵션 하나의 점수. 핵심 옵션은 1~3단계에 3~1점, 보조 옵션은 1~2단계에 1점이다. 찾는 옵션은 핵심으로 보고 두 배를 준다.</summary>
    public static int Of(ListedMod mod, string slot, IReadOnlySet<string> wanted)
    {
        if (mod is not { StatId: { } id, Tier: { } tier } || mod.Category is "implicit" or "enchant" or "rune" || !Slots.TryGetValue(slot, out var stats))
        {
            return 0;
        }

        var core = Math.Max(0, 4 - tier);
        return wanted.Contains(id) ? core * 2
            : stats.Core.Contains(id) ? core
            : stats.Support.Contains(id) && tier <= 2 ? 1
            : 0;
    }
}
