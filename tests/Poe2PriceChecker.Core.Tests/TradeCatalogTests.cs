using Poe2PriceChecker.Core.Parsing;

namespace Poe2PriceChecker.Core.Tests;

public class TradeCatalogTests
{
    private static readonly Trade.TradeCatalog English = TestData.Catalog(korean: false);
    private static readonly Trade.TradeCatalog Korean = TestData.Catalog(korean: true);

    [Theory]
    [InlineData("+42 to maximum Life", ModKind.Explicit, "explicit.stat_3299347043", 42)]
    [InlineData("+31% to Fire Resistance", ModKind.Explicit, "explicit.stat_3372524247", 31)]
    [InlineData("+25% to Cold Resistance", ModKind.Implicit, "implicit.stat_4220027924", 25)]
    [InlineData("-10% to Cold Resistance", ModKind.Explicit, "explicit.stat_4220027924", -10)]
    [InlineData("+12% to Chaos Resistance", ModKind.Desecrated, "desecrated.stat_2923486259", 12)]
    [InlineData("10% reduced Movement Speed", ModKind.Explicit, "explicit.stat_2250533757", -10)]
    [InlineData("12% increased Cold Damage if you've collected a Cold Infusion in the past 8 seconds", ModKind.Crafted, "crafted.stat_1002535626", 12)]
    public void MatchesEnglishLines(string text, ModKind kind, string expectedId, double expectedValue)
    {
        var match = English.MatchStat(new ItemModLine(text, kind), ClientStrings.English);

        Assert.NotNull(match);
        Assert.Equal(expectedId, match.Stat.Id);
        Assert.Equal(expectedValue, match.SearchValue);
    }

    [Theory]
    [InlineData("생명력 최대치 +42", ModKind.Explicit, "explicit.stat_3299347043", 42)]
    [InlineData("화염 저항 +31%", ModKind.Explicit, "explicit.stat_3372524247", 31)]
    [InlineData("냉기 저항 +25%", ModKind.Implicit, "implicit.stat_4220027924", 25)]
    [InlineData("이동 속도 10% 감소", ModKind.Explicit, "explicit.stat_2250533757", -10)]
    [InlineData("지난 8초 이내 냉기 주입을 획득한 경우 냉기 피해 12% 증가", ModKind.Crafted, "crafted.stat_1002535626", 12)]
    public void MatchesKoreanLines(string text, ModKind kind, string expectedId, double expectedValue)
    {
        var match = Korean.MatchStat(new ItemModLine(text, kind), ClientStrings.Korean);

        Assert.NotNull(match);
        Assert.Equal(expectedId, match.Stat.Id);
        Assert.Equal(expectedValue, match.SearchValue);
    }

    [Fact]
    public void UsesAverageForDamageRanges()
    {
        var english = English.MatchStat(new ItemModLine("Adds 3 to 7 Physical Damage to Attacks", ModKind.Explicit), ClientStrings.English);
        var korean = Korean.MatchStat(new ItemModLine("공격 시 물리 피해 3~7 추가", ModKind.Explicit), ClientStrings.Korean);

        Assert.Equal([3.0, 7.0], english!.Values);
        Assert.Equal(5, english.SearchValue);
        Assert.Equal(5, korean!.SearchValue);
    }

    [Theory]
    [InlineData("12% increased Attack Speed", "One Hand Swords", "explicit.stat_210067635")]
    [InlineData("12% increased Attack Speed", "Gloves", "explicit.stat_681332047")]
    [InlineData("12% increased Attack Speed", "Rings", "explicit.stat_681332047")]
    [InlineData("+120 to Armour", "Body Armours", "explicit.stat_3484657501")]
    [InlineData("+120 to Armour", "Amulets", "explicit.stat_809229260")]
    [InlineData("Recover 3% of Mana on Kill", "Jewels", "explicit.stat_1604736568")]
    [InlineData("Recover 3% of Mana on Kill", "Rings", "explicit.stat_1030153674")]
    public void PicksLocalStatsByItemClass(string text, string itemClass, string expectedId)
    {
        var match = English.MatchStat(new ItemModLine(text, ModKind.Explicit), ClientStrings.English, itemClass);

        Assert.Equal(expectedId, match?.Stat.Id);
    }

    [Theory]
    [InlineData("공격 속도 12% 증가", "한손 검", "explicit.stat_210067635")]
    [InlineData("공격 속도 12% 증가", "장갑", "explicit.stat_681332047")]
    [InlineData("방어도 +120", "갑옷", "explicit.stat_3484657501")]
    [InlineData("방어도 +120", "목걸이", "explicit.stat_809229260")]
    [InlineData("처치 시 마나 3% 회복", "주얼", "explicit.stat_1604736568")]
    public void PicksKoreanLocalStatsWithoutKnowingTheTag(string text, string itemClass, string expectedId)
    {
        var match = Korean.MatchStat(new ItemModLine(text, ModKind.Explicit), ClientStrings.Korean, itemClass);

        Assert.Equal(expectedId, match?.Stat.Id);
        Assert.Contains("국지", Korean.LocalQualifiers);
    }

    [Fact]
    public void IgnoresPseudoStatsAndUnknownLines()
    {
        Assert.Null(English.MatchStat(new ItemModLine("+42 total maximum Life", ModKind.Explicit), ClientStrings.English));
        Assert.Null(English.MatchStat(new ItemModLine("A line the trade site does not know", ModKind.Explicit), ClientStrings.English));
    }

    [Fact]
    public void ResolvesMagicBaseTypeByLongestName()
    {
        var item = ItemParser.Parse(TestData.EnglishMagicRing);

        Assert.Equal("Sapphire Ring", English.ResolveBaseType(item));
    }

    [Fact]
    public void FindsUniquesAndExchangeItems()
    {
        Assert.Equal("무거운 허리띠", Korean.FindUnique("헤드헌터")?.Type);
        Assert.Equal("divine", Korean.FindExchangeItem("신성한 오브")?.Id);
        Assert.Equal("Exalted Orb", English.CurrencyName("exalted"));
        Assert.Equal("엑잘티드 오브", Korean.CurrencyName("exalted"));
        Assert.Equal("mirror", Korean.CurrencyName("mirror"));
    }
}
