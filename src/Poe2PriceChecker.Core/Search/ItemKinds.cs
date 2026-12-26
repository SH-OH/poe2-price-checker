namespace Poe2PriceChecker.Core.Search;

/// <summary>거래소의 아이템 종류 하나. 이름 없이 "반지"처럼 종류로 찾을 때 쓴다.</summary>
/// <param name="Id">거래소 분류 id. 예: accessory.ring.</param>
public sealed record ItemKind(string Id, string Korean, string English)
{
    /// <summary>옵션이 붙는 장비인지. 화폐류에는 옵션 조건이 뜻이 없다.</summary>
    public bool HasMods => !Id.StartsWith("currency", StringComparison.Ordinal) && !Id.StartsWith("gem", StringComparison.Ordinal);
}

/// <summary>
/// 거래소 data/filters의 "아이템 유형" 목록(2026-12-26 확인). 한국어 이름은 카카오 거래소가 쓰는 이름이다.
/// 카카오 거래소에서도 영어로 나오는 종류(방패)는 게임 안의 이름을 썼다.
/// </summary>
public static class ItemKinds
{
    public static IReadOnlyList<ItemKind> All { get; } =
    [
        new("accessory", "모든 액세서리", "Any Accessory"),
        new("accessory.amulet", "목걸이", "Amulet"),
        new("accessory.belt", "허리띠", "Belt"),
        new("accessory.ring", "반지", "Ring"),
        new("armour", "모든 방어구", "Any Armour"),
        new("armour.helmet", "투구", "Helmet"),
        new("armour.chest", "갑옷", "Body Armour"),
        new("armour.gloves", "장갑", "Gloves"),
        new("armour.boots", "장화", "Boots"),
        new("armour.quiver", "화살통", "Quiver"),
        new("armour.shield", "방패", "Shield"),
        new("armour.towershield", "거대 방패", "Tower Shield"),
        new("armour.crestshield", "문양 방패", "Crest Shield"),
        new("armour.targe", "타지", "Targe"),
        new("armour.focus", "집중구", "Focus"),
        new("armour.buckler", "버클러", "Buckler"),
        new("weapon", "모든 무기", "Any Weapon"),
        new("weapon.onemelee", "모든 한손 근접 무기", "Any One-Handed Melee Weapon"),
        new("weapon.twomelee", "모든 양손 근접 무기", "Any Two-Handed Melee Weapon"),
        new("weapon.ranged", "모든 원거리 무기", "Any Ranged Weapon"),
        new("weapon.caster", "모든 시전자 무기", "Any Caster Weapon"),
        new("weapon.claw", "클로", "Claw"),
        new("weapon.dagger", "단검", "Dagger"),
        new("weapon.onesword", "한손검", "One-Handed Sword"),
        new("weapon.oneaxe", "한손 도끼", "One-Handed Axe"),
        new("weapon.onemace", "한손 철퇴", "One-Handed Mace"),
        new("weapon.spear", "창", "Spear"),
        new("weapon.flail", "도리깨", "Flail"),
        new("weapon.twosword", "양손검", "Two-Handed Sword"),
        new("weapon.twoaxe", "양손 도끼", "Two-Handed Axe"),
        new("weapon.twomace", "양손 철퇴", "Two-Handed Mace"),
        new("weapon.warstaff", "육척봉", "Quarterstaff"),
        new("weapon.talisman", "부적", "Talisman"),
        new("weapon.bow", "활", "Bow"),
        new("weapon.crossbow", "석궁", "Crossbow"),
        new("weapon.wand", "마법봉", "Wand"),
        new("weapon.sceptre", "셉터", "Sceptre"),
        new("weapon.staff", "지팡이", "Staff"),
        new("jewel", "주얼", "Jewel"),
        new("flask", "모든 플라스크", "Any Flask"),
        new("flask.life", "생명력 플라스크", "Life Flask"),
        new("flask.mana", "마나 플라스크", "Mana Flask"),
        new("flask.charm", "호신부", "Charm"),
        new("gem", "모든 젬", "Any Gem"),
        new("gem.activegem", "스킬 젬", "Skill Gem"),
        new("gem.supportgem", "보조 젬", "Support Gem"),
        new("gem.metagem", "메타 젬", "Meta Gem"),
        new("map", "모든 엔드게임 아이템", "Any Endgame Item"),
        new("map.waystone", "경로석", "Waystone"),
        new("map.tablet", "서판", "Tablet"),
        new("map.fragment", "지도 조각", "Map Fragment"),
        new("map.logbook", "일지", "Logbook"),
        new("map.barya", "바리야", "Barya"),
        new("map.ultimatum", "결전 열쇠", "Ultimatum Key"),
        new("map.breachstone", "균열석", "Breachstone"),
        new("map.bosskey", "최종 열쇠", "Pinnacle Key"),
        new("sanctum.relic", "유물", "Relic"),
        new("currency", "모든 화폐", "Any Currency"),
        new("currency.omen", "징조", "Omen"),
        new("currency.socketable", "모든 증강물", "Any Augment"),
        new("currency.rune", "룬", "Rune"),
        new("currency.soulcore", "영혼 핵", "Soul Core"),
        new("currency.idol", "우상", "Idol"),
    ];

    /// <summary>베이스 유형의 큰 분류(data/items의 id)를 화면에 보일 이름으로 바꾼다.</summary>
    public static string GroupLabel(string group) => group switch
    {
        "accessory" => "장신구",
        "armour" => "방어구",
        "currency" => "화폐류",
        "flask" => "플라스크",
        "gem" => "젬",
        "jewel" => "주얼",
        "map" => "엔드게임",
        "weapon" => "무기",
        "sanctum" => "유물",
        _ => "아이템",
    };
}
