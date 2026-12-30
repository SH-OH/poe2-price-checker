using System.Text.Json;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>시세 창의 매물 옵션 보기, 다른 화폐로 바꾼 값, 묶음 매물 순서, 옵션 하나를 뺀 검색.</summary>
public sealed class ListingDetailTests : IDisposable
{
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private static PriceCheckPlan RareRing() => PriceCheckPlanner.Create(
        ItemParser.Parse(TestData.KoreanRareRing), TestData.Catalog(true), ClientStrings.Korean, new PriceCheckOptions("Standard"));

    [Fact]
    public void OneMissingSearchesWithCountAndIsOffAtFirst()
    {
        var plan = RareRing();
        foreach (var stat in plan.Stats)
        {
            stat.Enabled = true;
        }

        var used = plan.Stats.Count(stat => stat.Others.Count == 0);
        Assert.True(used >= PriceCheckPlan.MinStatsForMissing);
        Assert.False(plan.AllowOneMissing);
        var strict = TradeQueryBuilder.BuildSearch(plan)["query"]!["stats"]![0]!;
        Assert.Equal("and", strict["type"]!.GetValue<string>());

        plan.AllowOneMissing = true;
        var loose = TradeQueryBuilder.BuildSearch(plan)["query"]!["stats"]![0]!;
        Assert.Equal("count", loose["type"]!.GetValue<string>());
        Assert.Equal(used - 1, loose["value"]!["min"]!.GetValue<int>());
        Assert.Equal(used, loose["filters"]!.AsArray().Count);
    }

    [Fact]
    public void OneMissingIsIgnoredWithFewStats()
    {
        var plan = RareRing();
        plan.AllowOneMissing = true;
        for (var index = 0; index < plan.Stats.Count; index++)
        {
            plan.Stats[index].Enabled = index < PriceCheckPlan.MinStatsForMissing - 1;
        }

        Assert.False(plan.SearchesWithOneMissing);
        Assert.Equal("and", TradeQueryBuilder.BuildSearch(plan)["query"]!["stats"]![0]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void LooseningIsOfferedOnlyWhenFewListingsMatch()
    {
        var plan = RareRing();
        foreach (var stat in plan.Stats)
        {
            stat.Enabled = true;
        }

        Assert.True(plan.CanLoosen(0));
        Assert.True(plan.CanLoosen(PriceCheckPlan.FewListings - 1));
        Assert.False(plan.CanLoosen(PriceCheckPlan.FewListings));
        plan.AllowOneMissing = true;
        Assert.False(plan.CanLoosen(0));
    }

    [Fact]
    public void OptionsAlsoOnMineAreMarked()
    {
        var onMine = PriceCheckService.OnMine(RareRing().Item);

        Assert.True(onMine(new ListedMod("explicit", "생명력 최대치 +99")));
        Assert.True(onMine(new ListedMod("explicit", "화염 저항 +12%")));
        Assert.False(onMine(new ListedMod("explicit", "처치 시 마나 2% 회복")));
    }

    /// <summary>시세 창의 매물도 거래소 검색 창과 똑같이 읽어, 소켓과 즉시 구입 정보까지 보여 줄 수 있어야 한다.</summary>
    [Fact]
    public async Task ListingCarriesWhatTheSearchWindowShows()
    {
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(true))
            .On(HttpMethod.Post, "search/", """{"id":"Q","result":["r1"],"total":1}""")
            .On(HttpMethod.Get, "fetch/", """
                {"result":[{"id":"r1","listing":{"account":{"name":"seller#1"},"fee":1200,"price":{"amount":5,"currency":"exalted"}},
                 "item":{"name":"불길한 고리","typeLine":"사파이어 반지","rarity":"Rare","ilvl":81,"corrupted":true,
                         "explicitMods":["[Resistances|화염] 저항 +12%"]}}]}
                """);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test-agent", handler);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));

        var detail = (await service.RunAsync(RareRing())).Listings.Single().Detail!;

        Assert.Equal(("불길한 고리", "사파이어 반지", 81), (detail.Name, detail.TypeLine, detail.ItemLevel!.Value));
        Assert.Equal(["타락"], detail.States);
        Assert.Equal("화염 저항 +12%", detail.Mods.Single().Text);
        Assert.Equal((MarketVenue.Instant, 1200.0), (detail.Venue, detail.GoldFee!.Value));
        Assert.NotNull(ListingSearch.For(detail));
    }

    /// <summary>거래소는 묶음 매물을 값 순서대로 주지 않는다. 화폐가 섞여도 환율로 견줘 싼 순서로 놓는다.</summary>
    [Fact]
    public void ExchangeListingsAreSortedByConvertedPrice()
    {
        static string Offer(string id, string currency, double amount, int item, int stock) =>
            $$$"""
            "{{{id}}}":{"id":"{{{id}}}","listing":{"account":{"name":"{{{id}}}"},"offers":[{"exchange":{"currency":"{{{currency}}}","amount":{{{amount}}}},"item":{"currency":"divine","amount":{{{item}}},"stock":{{{stock}}}}}]}}
            """;
        string[] offers =
        [
            Offer("a", "exalted", 300, 1, 9), Offer("b", "chaos", 10, 1, 9), Offer("c", "exalted", 1000, 5, 9),
            Offer("d", "exalted", 10, 5, 2), Offer("e", "mystery", 1, 1, 9),
        ];
        var response = JsonSerializer.Deserialize<ExchangeResponse>(
            """{"id":"X","total":5,"result":{""" + string.Join(',', offers) + "}}",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        double? Rate(string id) => id switch { "exalted" => 1, "chaos" => 15, _ => null };

        var listings = PriceCheckService.ExchangeListings(response, TestData.Catalog(false), 10, Rate);

        // b 150, c 200, a 300 엑잘티드. d는 재고 2개로 5개 묶음을 채우지 못하고, e는 환율을 모른다.
        Assert.Equal(["b", "c", "a", "e"], listings.Select(listing => listing.Seller));
        Assert.Equal((MarketVenue.Bulk, 5.0, 200.0), (listings[1].Detail!.Venue, listings[1].Detail!.ItemAmount, listings[1].Detail!.ExaltedValue!.Value));
        Assert.Equal(["b"], PriceCheckService.ExchangeListings(response, TestData.Catalog(false), 1, Rate).Select(listing => listing.Seller));
    }

    [Theory]
    [InlineData("chaos", 7, "exalted", 87.5, null, 0)]
    [InlineData("chaos", 30, "exalted", 375, "divine", 1.5)]
    [InlineData("exalted", 500, "divine", 2, "divine", 2)]
    [InlineData("exalted", 250, "divine", 1, "divine", 1)]
    [InlineData("exalted", 249, null, 0, "chaos", 19.92)]
    [InlineData("exalted", 100, null, 0, "chaos", 8)]
    [InlineData("exalted", 12, null, 0, null, 0)]
    [InlineData("divine", 2, "exalted", 500, null, 0)]
    public async Task ResultCarriesPriceInAnotherCurrency(string currency, double amount, string? converted, double value, string? shown, double shownValue)
    {
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(true))
            .On(HttpMethod.Post, "search/", """{"id":"Q","result":["r1"],"total":1}""")
            .On(HttpMethod.Get, "fetch/", $$$"""{"result":[{"id":"r1","listing":{"indexed":"{{{DateTimeOffset.UtcNow.AddHours(-2):O}}}","account":{"name":"s"},"price":{"amount":{{{amount}}},"currency":"{{{currency}}}"}},"item":{}}]}""");
        var prices = new FakeHandler().On(HttpMethod.Get, "type=Currency", """
            {"core":{"items":[],"rates":{"exalted":250,"chaos":20},"primary":"divine","secondary":"chaos"},
             "lines":[{"id":"exalted","primaryValue":0.004},{"id":"chaos","primaryValue":0.05},{"id":"divine","primaryValue":1}],"items":[]}
            """);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test-agent", handler);
        using var ninja = new NinjaPriceClient("test-agent", cacheRoot, prices);
        ninja.Use("Standard");
        await ninja.EnsureFreshAsync(CancellationToken.None);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot), ninja);

        var plan = await service.PlanAsync(TestData.KoreanRareRing, new PriceCheckOptions("Standard"));
        var result = await service.RunAsync(plan);

        Assert.Equal((amount, currency), (result.Sell!.Amount, result.Sell.CurrencyId));
        Assert.Equal(converted, result.Converted?.CurrencyId);
        Assert.Equal(value, result.Converted?.Value ?? 0, 3);
        Assert.Equal(converted is null, result.ConvertedCurrencyName is null);

        // 추천 판매가는 1 디바인부터 디바인으로, 1 카오스부터 카오스로 보여 준다. 저장해 둔 결과를 다시 보여 줄 때도 같다.
        foreach (var each in new[] { result, await service.RunAsync(plan) })
        {
            Assert.Equal(shown, each.Shown?.CurrencyId);
            Assert.Equal(shownValue, each.Shown?.Value ?? 0, 3);
            Assert.Equal(shown is null, each.ShownCurrencyName is null);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }
}
