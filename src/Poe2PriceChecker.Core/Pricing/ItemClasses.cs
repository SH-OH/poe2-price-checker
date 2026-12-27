namespace Poe2PriceChecker.Core.Pricing;

/// <summary>
/// 아이템 종류 이름(영어, 한국어)과 거래소 분류 id의 대응표.
/// 이름은 게임의 아이템 종류 데이터에서, 분류 id는 Sidekick(MIT)의 대응표에서 가져왔다.
/// </summary>
public static class ItemClasses
{
    public sealed record Entry(string TradeCategory, string English, string Korean);

    public static IReadOnlyList<Entry> All { get; } =
    [
        new("accessory.amulet", "Amulets", "목걸이"),
        new("accessory.belt", "Belts", "허리띠"),
        new("accessory.ring", "Rings", "반지"),
        new("armour.chest", "Body Armours", "갑옷"),
        new("armour.boots", "Boots", "장화"),
        new("armour.gloves", "Gloves", "장갑"),
        new("armour.helmet", "Helmets", "투구"),
        new("armour.quiver", "Quivers", "화살통"),
        new("armour.shield", "Shields", "방패"),
        new("armour.towershield", "Tower Shields", "거대 방패"),
        new("armour.crestshield", "Crest Shields", "문양 방패"),
        new("armour.targe", "Targes", "타지"),
        new("armour.focus", "Foci", "집중구"),
        new("armour.buckler", "Bucklers", "버클러"),
        new("flask.life", "Life Flasks", "생명력 플라스크"),
        new("flask.mana", "Mana Flasks", "마나 플라스크"),
        new("jewel", "Jewels", "주얼"),
        new("map.tablet", "Tablet", "서판"),
        new("map.waystone", "Waystones", "경로석"),
        new("weapon.bow", "Bows", "활"),
        new("weapon.crossbow", "Crossbows", "쇠뇌"),
        new("weapon.crossbow", "Crossbows", "석궁"),
        new("weapon.claw", "Claws", "클로"),
        new("weapon.dagger", "Daggers", "단검"),
        new("weapon.oneaxe", "One Hand Axes", "한손 도끼"),
        new("weapon.onemace", "One Hand Maces", "한손 철퇴"),
        new("weapon.onesword", "One Hand Swords", "한손 검"),
        new("weapon.flail", "Flails", "도리깨"),
        new("weapon.sceptre", "Sceptres", "셉터"),
        new("weapon.staff", "Staves", "지팡이"),
        new("weapon.rod", "Fishing Rods", "낚싯대"),
        new("weapon.talisman", "Talismans", "부적"),
        new("weapon.twoaxe", "Two Hand Axes", "양손 도끼"),
        new("weapon.twomace", "Two Hand Maces", "양손 철퇴"),
        new("weapon.twosword", "Two Hand Swords", "양손 검"),
        new("weapon.wand", "Wands", "마법봉"),
        new("weapon.warstaff", "Quarterstaves", "육척봉"),
        new("weapon.spear", "Spears", "창"),
        new("sanctum.relic", "Relics", "유물"),
        new("sanctum.relic", "Sanctified Relics", "축성된 유물"),
        new("sanctum.relic", "Small Relics", "소형 유물"),
        new("sanctum.relic", "Medium Relics", "중형 유물"),
        new("sanctum.relic", "Large Relics", "대형 유물"),
        new("gem.activegem", "Skill Gems", "스킬 젬"),
        new("gem.supportgem", "Support Gems", "보조 젬"),
        new("map.logbook", "Expedition Logbooks", "탐험 일지"),
        new("weapon.trap", "Traps", "덫"),
    ];

    private static readonly Dictionary<string, string> CategoryByName = BuildLookup();

    /// <summary>"Rings"나 "반지"를 "accessory.ring"으로 바꾼다. 모르는 종류면 null.</summary>
    public static string? TradeCategory(string? itemClass) =>
        itemClass is null ? null : CategoryByName.GetValueOrDefault(itemClass.Trim());

    private static readonly HashSet<string> TwoHanded =
    [
        "weapon.bow", "weapon.crossbow", "weapon.staff", "weapon.warstaff", "weapon.talisman",
        "weapon.twoaxe", "weapon.twomace", "weapon.twosword",
    ];

    /// <summary>
    /// 이만큼 홈이 있으면 원래보다 많은(특출난) 장비다. 갑옷과 양손 무기는 3개, 나머지는 2개. 홈이 없는 종류면 null.
    /// </summary>
    public static int? ExtraSockets(string? category) => category switch
    {
        null or "armour.quiver" => null,
        "armour.chest" => 3,
        _ when TwoHanded.Contains(category) => 3,
        _ when category.StartsWith("weapon.", StringComparison.Ordinal) || category.StartsWith("armour.", StringComparison.Ordinal) => 2,
        _ => null,
    };

    /// <summary>아이템을 만들 때 바탕으로 쓰는 종류(장비, 플라스크, 주얼)인지. 이런 것은 아이템 레벨이 값을 정한다.</summary>
    public static bool IsGear(string? category) =>
        category is not null && (category.Split('.')[0] is "weapon" or "armour" or "accessory" or "flask" or "jewel");

    private static Dictionary<string, string> BuildLookup()
    {
        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in All)
        {
            lookup.TryAdd(entry.English, entry.TradeCategory);
            lookup.TryAdd(entry.Korean, entry.TradeCategory);
        }

        return lookup;
    }
}
