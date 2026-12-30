using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.Core.Tests;

public class PlannerAndQueryTests
{
    private static readonly PriceCheckOptions Options = new("Standard");

    private static PriceCheckPlan Plan(string text, bool korean) =>
        PriceCheckPlanner.Create(
            ItemParser.Parse(text),
            TestData.Catalog(korean),
            korean ? ClientStrings.Korean : ClientStrings.English,
            Options);

    [Fact]
    public void RareItemSearchesCategoryWithExplicitStats()
    {
        var plan = Plan(TestData.EnglishRareRing, korean: false);

        Assert.Equal(PriceCheckMode.Search, plan.Mode);
        Assert.Equal("accessory.ring", plan.Category);
        Assert.Equal("nonunique", plan.RarityOption);
        Assert.False(plan.UseBaseType);
        Assert.Single(plan.UnmatchedMods);

        var life = plan.Stats.Single(stat => stat.Match.Stat.Id == "explicit.stat_3299347043");
        Assert.True(life.Enabled);
        Assert.Equal(37, life.Min); // 42의 90%를 내림

        var implicitCold = plan.Stats.Single(stat => stat.Kind == ModKind.Implicit);
        Assert.False(implicitCold.Enabled);

        var body = TradeQueryBuilder.BuildSearch(plan);
        var query = body["query"]!;
        Assert.Equal("securable", query["status"]!["option"]!.GetValue<string>());
        Assert.Null(query["type"]);
        Assert.Equal("accessory.ring", query["filters"]!["type_filters"]!["filters"]!["category"]!["option"]!.GetValue<string>());
        var filters = query["stats"]![0]!["filters"]!.AsArray();
        Assert.Equal(3, filters.Count);
        Assert.Contains(filters, filter => filter!["id"]!.GetValue<string>() == "explicit.stat_3299347043"
            && filter["value"]!["min"]!.GetValue<double>() == 37);
        Assert.Equal("asc", body["sort"]!["price"]!.GetValue<string>());
    }

    [Fact]
    public void KoreanRareUsesKoreanCatalog()
    {
        var plan = Plan(TestData.KoreanRareRing, korean: true);

        Assert.Equal("accessory.ring", plan.Category);
        Assert.Equal(3, plan.Stats.Count);
        Assert.Empty(plan.UnmatchedMods);
        Assert.Equal(2, plan.Stats.Count(stat => stat.Enabled));
    }

    [Fact]
    public void UniqueSearchesByNameAndType()
    {
        var plan = Plan(TestData.KoreanUniqueBelt, korean: true);

        Assert.Equal("헤드헌터", plan.Name);
        Assert.Equal("무거운 허리띠", plan.BaseType);
        Assert.Equal("unique", plan.RarityOption);
        Assert.All(plan.Stats, stat => Assert.False(stat.Enabled));

        var query = TradeQueryBuilder.BuildSearch(plan)["query"]!;
        Assert.Equal("헤드헌터", query["name"]!.GetValue<string>());
        Assert.Equal("무거운 허리띠", query["type"]!.GetValue<string>());
        Assert.Empty(query["stats"]![0]!["filters"]!.AsArray());
    }

    [Fact]
    public void CurrencyUsesExchange()
    {
        var plan = Plan(TestData.KoreanCurrency, korean: true);

        Assert.Equal(PriceCheckMode.Exchange, plan.Mode);
        Assert.Equal("divine", plan.ExchangeWant!.Id);
        Assert.Equal(["exalted", "chaos"], plan.ExchangeHave);

        var body = TradeQueryBuilder.BuildExchange(plan);
        Assert.Equal("online", body["query"]!["status"]!["option"]!.GetValue<string>());
        Assert.Equal("divine", body["query"]!["want"]![0]!.GetValue<string>());
        Assert.Equal("new", body["engine"]!.GetValue<string>());
    }

    [Fact]
    public void MagicItemWithoutStatsUsesBaseType()
    {
        var item = ItemParser.Parse("""
            Item Class: Rings
            Rarity: Magic
            Glinting Ruby Ring
            --------
            Item Level: 10
            --------
            Some unknown magic modifier
            """);
        var plan = PriceCheckPlanner.Create(item, TestData.Catalog(false), ClientStrings.English, Options);

        Assert.Equal("Ruby Ring", plan.BaseType);
        Assert.True(plan.UseBaseType);
        Assert.Equal("Ruby Ring", TradeQueryBuilder.BuildSearch(plan)["query"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void ItemLevelFilterIsOptional()
    {
        var plan = Plan(TestData.EnglishRareRing, korean: false);
        Assert.Null(TradeQueryBuilder.BuildSearch(plan)["query"]!["filters"]!["type_filters"]!["filters"]!["ilvl"]);

        plan.UseItemLevel = true;
        var type = TradeQueryBuilder.BuildSearch(plan)["query"]!["filters"]!["type_filters"]!;
        Assert.Equal(75, type["filters"]!["ilvl"]!["min"]!.GetValue<int>());
    }
}
