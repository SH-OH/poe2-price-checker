using Poe2PriceChecker.Core.Parsing;

namespace Poe2PriceChecker.Core.Tests;

public class ItemParserTests
{
    [Fact]
    public void ParsesEnglishRare()
    {
        var item = ItemParser.Parse(TestData.EnglishRareRing);

        Assert.Equal(GameLanguage.English, item.Language);
        Assert.Equal("Rings", item.ItemClass);
        Assert.Equal(ItemRarity.Rare, item.Rarity);
        Assert.Equal("Storm Loop", item.Name);
        Assert.Equal("Sapphire Ring", item.TypeLine);
        Assert.Equal(75, item.ItemLevel);
        Assert.True(item.Corrupted);
        Assert.Contains(new ItemModLine("+25% to Cold Resistance", ModKind.Implicit), item.Mods);
        Assert.Contains(new ItemModLine("+42 to maximum Life", ModKind.Explicit), item.Mods);
        Assert.Contains(new ItemModLine("+12% to Chaos Resistance", ModKind.Desecrated), item.Mods);
        Assert.DoesNotContain(item.Mods, mod => mod.Text.StartsWith("Requires", StringComparison.Ordinal));
    }

    [Fact]
    public void ParsesKoreanRare()
    {
        var item = ItemParser.Parse(TestData.KoreanRareRing);

        Assert.Equal(GameLanguage.Korean, item.Language);
        Assert.Equal("반지", item.ItemClass);
        Assert.Equal(ItemRarity.Rare, item.Rarity);
        Assert.Equal("폭풍 고리", item.Name);
        Assert.Equal("사파이어 반지", item.TypeLine);
        Assert.Equal(75, item.ItemLevel);
        Assert.True(item.Corrupted);
        Assert.Contains(new ItemModLine("냉기 저항 +25%", ModKind.Implicit), item.Mods);
        Assert.Contains(new ItemModLine("생명력 최대치 +42", ModKind.Explicit), item.Mods);
        Assert.Equal(3, item.Mods.Count);
    }

    [Fact]
    public void ParsesCurrencyStackSize()
    {
        var item = ItemParser.Parse(TestData.EnglishCurrency);

        Assert.Equal(ItemRarity.Currency, item.Rarity);
        Assert.Null(item.Name);
        Assert.Equal("Exalted Orb", item.TypeLine);
        Assert.Equal(3, item.StackSize);
    }

    [Fact]
    public void ParsesAdvancedCopy()
    {
        var item = ItemParser.Parse(TestData.EnglishAdvancedBelt);

        Assert.Equal(
            [
                ("+20% to Cold Resistance", ModKind.Implicit),
                ("+42 to maximum Life", ModKind.Explicit),
                ("+29% to Fire Resistance", ModKind.Explicit),
            ],
            item.Mods.Select(mod => (mod.Text, mod.Kind)));
        Assert.Equal([new RollRange(15, 25)], item.Mods[0].Ranges!);
        Assert.Equal([new RollRange(40, 49)], item.Mods[1].Ranges!);
    }

    [Fact]
    public void ReadsRangesForEachNumberAndSkipsReminderText()
    {
        var item = ItemParser.Parse("""
            Item Class: One Hand Swords
            Rarity: Rare
            Doom Bite
            Shortsword
            --------
            Item Level: 70
            --------
            { Prefix Modifier "Glinting" (Tier: 6) — Damage, Physical, Attack }
            Adds 5(4-6) to 10(9-11) Physical Damage
            { Suffix Modifier "of Ease" (Tier: 2) — Attack, Speed }
            12(11-13)% increased Attack Speed
            { Suffix Modifier "of Bleeding" — Physical, Attack, Ailment }
            15% chance to cause Bleeding on Hit
            (Bleeding deals Physical Damage over time)
            """);

        Assert.Equal(3, item.Mods.Count);
        Assert.Equal("Adds 5 to 10 Physical Damage", item.Mods[0].Text);
        Assert.Equal([new RollRange(4, 6), new RollRange(9, 11)], item.Mods[0].Ranges!);
        Assert.Equal([new RollRange(11, 13)], item.Mods[1].Ranges!);
        Assert.False(item.Mods[2].HasRanges);
    }

    [Fact]
    public void ShowsRangeTextOnMatchedStats()
    {
        var item = ItemParser.Parse(TestData.EnglishAdvancedBelt);
        var match = TestData.Catalog(korean: false).MatchStat(item.Mods[1], ClientStrings.English, item.ItemClass);

        Assert.Equal("40~49", match?.RangeText);
        Assert.Null(TestData.Catalog(korean: false).MatchStat(new ItemModLine("+42 to maximum Life", ModKind.Explicit), ClientStrings.English)?.RangeText);
    }

    [Fact]
    public void StripsSuperiorPrefixFromNormalItems()
    {
        var item = ItemParser.Parse("""
            Item Class: Belts
            Rarity: Normal
            Superior Heavy Belt
            --------
            Quality: +20% (augmented)
            --------
            Item Level: 60
            """);

        Assert.Equal("Heavy Belt", item.TypeLine);
        Assert.Equal(20, item.Quality);
    }

    [Fact]
    public void HandlesWindowsLineEndings()
    {
        var item = ItemParser.Parse(TestData.KoreanRareRing.Replace("\n", "\r\n"));

        Assert.Equal("사파이어 반지", item.TypeLine);
        Assert.Equal(3, item.Mods.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello world")]
    [InlineData("https://example.com")]
    public void RejectsTextThatIsNotAnItem(string text)
    {
        Assert.Throws<ItemParseException>(() => ItemParser.Parse(text));
    }
}
