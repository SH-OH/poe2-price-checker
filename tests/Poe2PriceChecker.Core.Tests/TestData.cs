using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>
/// 거래소 data/stats, data/items, data/static 응답을 흉내 낸 작은 자료.
/// 옵션 id와 문구는 실제 거래소 응답에 있는 것을 골라 썼다.
/// </summary>
internal static class TestData
{
    /// <summary>거래소 페이지 주소(?q=)에 담긴 검색 요청 본문.</summary>
    public static JsonNode? SearchIn(Uri page) => JsonNode.Parse(Uri.UnescapeDataString(page.Query["?q=".Length..]));

    private static readonly (string Id, string English, string Korean)[] Stats =
    [
        ("explicit.stat_3299347043", "# to maximum Life", "생명력 최대치 #"),
        ("explicit.stat_3372524247", "#% to Fire Resistance", "화염 저항 #%"),
        ("explicit.stat_4220027924", "#% to Cold Resistance", "냉기 저항 #%"),
        ("explicit.stat_2250533757", "#% increased Movement Speed", "이동 속도 #% 증가"),
        ("explicit.stat_3032590688", "Adds # to # Physical Damage to Attacks", "공격 시 물리 피해 #~# 추가"),
        ("implicit.stat_4220027924", "#% to Cold Resistance", "냉기 저항 #%"),
        ("desecrated.stat_2923486259", "#% to Chaos Resistance", "카오스 저항 #%"),
        ("explicit.stat_2923486259", "#% to Chaos Resistance", "카오스 저항 #%"),
        ("crafted.stat_1002535626", "#% increased Cold Damage if you've collected a Cold Infusion in the past 8 seconds", "지난 8초 이내 냉기 주입을 획득한 경우 냉기 피해 #% 증가"),
        // 국지 옵션과 꼬리표 옵션. 한국어 꼬리표 "(국지)"는 시험용으로 정한 글자다(실제 글자는 거래소 자료에서 읽는다).
        ("explicit.stat_681332047", "#% increased Attack Speed", "공격 속도 #% 증가"),
        ("explicit.stat_210067635", "#% increased Attack Speed (Local)", "공격 속도 #% 증가 (국지)"),
        ("explicit.stat_809229260", "# to Armour", "방어도 #"),
        ("explicit.stat_3484657501", "# to Armour (Local)", "방어도 # (국지)"),
        ("explicit.stat_1030153674", "Recover #% of Mana on Kill", "처치 시 마나 #% 회복"),
        ("explicit.stat_1604736568", "Recover #% of Mana on Kill (Jewel)", "처치 시 마나 #% 회복 (주얼)"),
        ("explicit.stat_1509134228", "#% increased Physical Damage", "물리 피해 #% 증가"),
        ("explicit.stat_9187492", "# to Level of all Melee Skills", "모든 근접 스킬 레벨 #"),
        // 거래소가 이름은 똑같이, 아이템 종류마다 따로 등록해 둔 옵션. 차례대로 지팡이, 마법봉, 집중구용이다.
        ("explicit.stat_2886964002", "#% more Spell Damage", "주문 피해 #% 증폭"),
        ("explicit.stat_586295982", "#% more Spell Damage", "주문 피해 #% 증폭"),
        ("explicit.stat_3217704906", "#% more Spell Damage", "주문 피해 #% 증폭"),
        ("explicit.stat_3981240776", "# to Spirit", "정신력 #"),
        ("explicit.stat_1416406066", "#% increased Spirit", "정신력 #% 증가"),
        ("implicit.stat_3981240776", "# to Spirit", "정신력 #"),
        ("pseudo.pseudo_total_life", "+# total maximum Life", "최대 생명력 총 +#"),
    ];

    public static string StatsJson(bool korean)
    {
        var groups = new JsonArray();
        foreach (var category in Stats.Select(stat => stat.Id.Split('.')[0]).Distinct())
        {
            var entries = new JsonArray();
            foreach (var stat in Stats.Where(stat => stat.Id.StartsWith(category + ".", StringComparison.Ordinal)))
            {
                entries.Add(new JsonObject
                {
                    ["id"] = stat.Id,
                    ["text"] = korean ? stat.Korean : stat.English,
                    ["type"] = category,
                });
            }

            groups.Add(new JsonObject { ["id"] = category, ["label"] = category, ["entries"] = entries });
        }

        return new JsonObject { ["result"] = groups }.ToJsonString();
    }

    public static string ItemsJson(bool korean)
    {
        JsonObject Base(string en, string ko) => new() { ["type"] = korean ? ko : en };
        JsonObject Unique(string nameEn, string nameKo, string en, string ko) => new()
        {
            ["name"] = korean ? nameKo : nameEn,
            ["type"] = korean ? ko : en,
            ["text"] = korean ? $"{nameKo} {ko}" : $"{nameEn} {en}",
            ["flags"] = new JsonObject { ["unique"] = true },
        };

        return new JsonObject
        {
            ["result"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "accessory",
                    ["label"] = korean ? "장신구" : "Accessories",
                    ["entries"] = new JsonArray(
                        Base("Sapphire Ring", "사파이어 반지"),
                        Base("Ruby Ring", "루비 반지"),
                        Base("Ring", "반지"),
                        Base("Heavy Belt", "무거운 허리띠"),
                        Base("Utility Belt", "특수 허리띠"),
                        Unique("Headhunter", "헤드헌터", "Heavy Belt", "무거운 허리띠")),
                }),
        }.ToJsonString();
    }

    public static string StaticJson(bool korean)
    {
        JsonObject Entry(string id, string en, string ko) => new() { ["id"] = id, ["text"] = korean ? ko : en };
        return new JsonObject
        {
            ["result"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "Currency",
                    ["label"] = korean ? "화폐" : "Currency",
                    ["entries"] = new JsonArray(
                        Entry("exalted", "Exalted Orb", "엑잘티드 오브"),
                        Entry("divine", "Divine Orb", "신성한 오브"),
                        Entry("chaos", "Chaos Orb", "카오스 오브"),
                        new JsonObject { ["id"] = "sep", ["text"] = "" }),
                }),
        }.ToJsonString();
    }

    public static TradeCatalog Catalog(bool korean) =>
        TradeCatalog.Load(StatsJson(korean), ItemsJson(korean), StaticJson(korean));

    public const string EnglishRareRing = """
        Item Class: Rings
        Rarity: Rare
        Storm Loop
        Sapphire Ring
        --------
        Requires: Level 40
        --------
        Item Level: 75
        --------
        +25% to Cold Resistance (implicit)
        --------
        +42 to maximum Life
        +31% to Fire Resistance
        +12% to Chaos Resistance (desecrated)
        A line the trade site does not know
        --------
        Corrupted
        """;

    public const string KoreanRareRing = """
        아이템 종류: 반지
        아이템 희귀도: 희귀
        폭풍 고리
        사파이어 반지
        --------
        요구 사항: 레벨 40
        --------
        아이템 레벨: 75
        --------
        냉기 저항 +25% (implicit)
        --------
        생명력 최대치 +42
        화염 저항 +31%
        --------
        타락
        """;

    public const string KoreanUniqueBelt = """
        아이템 종류: 허리띠
        아이템 희귀도: 고유
        헤드헌터
        무거운 허리띠
        --------
        요구 사항: 레벨 50
        --------
        아이템 레벨: 82
        --------
        생명력 최대치 +55
        --------
        "사냥꾼은 사냥감의 힘을 취한다."
        """;

    public const string EnglishCurrency = """
        Item Class: Stackable Currency
        Rarity: Currency
        Exalted Orb
        --------
        Stack Size: 3/20
        --------
        Augments a Magic or Rare item with a new random modifier
        """;

    public const string KoreanCurrency = """
        아이템 종류: 중첩 가능 화폐
        아이템 희귀도: 화폐
        신성한 오브
        --------
        중첩 개수: 1/20
        """;

    public const string EnglishAdvancedBelt = """
        Item Class: Belts
        Rarity: Rare
        Gloom Lash
        Utility Belt
        --------
        Item Level: 81
        --------
        { Implicit Modifier }
        +20(15-25)% to Cold Resistance
        --------
        { Prefix Modifier "Healthy" (Tier: 3) — Life }
        +42(40-49) to maximum Life
        { Suffix Modifier "of the Furnace" (Tier: 4) — Elemental, Fire, Resistance }
        +29(26-30)% to Fire Resistance
        """;

    public const string EnglishMagicRing = """
        Item Class: Rings
        Rarity: Magic
        Healthy Sapphire Ring of the Furnace
        --------
        Item Level: 40
        --------
        +20 to maximum Life
        +15% to Fire Resistance
        """;
}
