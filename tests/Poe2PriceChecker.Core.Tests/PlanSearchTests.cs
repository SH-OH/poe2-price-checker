using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>"인게임 거래소에서 보기": 시세 창의 조건을 거래소 검색 창으로 옮기기.</summary>
public sealed class PlanSearchTests : IDisposable
{
    private static readonly PriceCheckOptions Options = new("Standard");
    private static readonly TradeCatalog Catalog = TestData.Catalog(korean: true);
    private static readonly ItemSearchIndex Index = new(Catalog);
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private static PriceCheckPlan Plan(string text) => PriceCheckPlanner.Create(ItemParser.Parse(text), Catalog, ClientStrings.Korean, Options);

    private static PriceCheckPlan Plan(BuildPrice price, int? maxLevel = null) =>
        PriceCheckPlanner.CreateFor(price, maxLevel, Catalog, ClientStrings.Korean, GameLanguage.Korean, Options)!;

    /// <summary>두 창이 거래소에 보내는 글은 자리만 조금 다르다. 뜻이 같은지 견줄 수 있게 모양을 맞춘다.</summary>
    private static string Shape(JsonObject body)
    {
        var query = body["query"]!.AsObject();
        var filters = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (_, group) in query["filters"]?.AsObject() ?? [])
        {
            foreach (var (id, value) in group!["filters"]!.AsObject())
            {
                filters[id] = value!.ToJsonString();
            }
        }

        var stats = query["stats"]!.AsArray().Where(group => group!["filters"]!.AsArray().Count > 0).Select(group => $"{group!["type"]} {group["value"]?.ToJsonString()} {group["filters"]!.ToJsonString()}");
        return string.Join("\n", [$"{query["status"]!["option"]} {query["name"]} {query["type"]}", .. filters.Select(filter => $"{filter.Key} {filter.Value}"), .. stats]);
    }

    private static ItemSearchQuery AssertSameSearch(PriceCheckPlan plan)
    {
        var query = PlanSearch.From(plan, Index);
        Assert.Equal(Shape(TradeQueryBuilder.BuildSearch(plan)), Shape(query.BuildSearch()));
        return query;
    }

    [Fact]
    public void RareGearKeepsKindStatsAndEditedConditions()
    {
        var plan = Plan(TestData.KoreanRareRing);
        var query = AssertSameSearch(plan);
        Assert.Equal("반지", query.Target.Text);
        Assert.Equal(BuyMethod.Instant, query.Method);
        Assert.Equal(2, query.StatGroups.Single().Stats.Count);

        plan.Stats[0].Enabled = true;
        plan.Stats[0].Min = null;
        plan.Stats[1].Enabled = plan.Stats[2].Enabled = true;
        plan.AllowOneMissing = true;
        plan.UseItemLevel = true;
        plan.ExcludeCorrupted = true;
        plan.Status = ListingStatus.Online;
        query = AssertSameSearch(plan);
        Assert.Equal((StatGroupKind.Count, 2), (query.StatGroups.Single().Kind, query.StatGroups.Single().Min));

        plan.UseBaseType = true;
        plan.Status = ListingStatus.Any;
        Assert.Equal("사파이어 반지", AssertSameSearch(plan).Target.Value);
    }

    [Fact]
    public void BuildGearKeepsWearLevelAndEitherOrStats()
    {
        var stats = new[]
        {
            new BuildPriceStat("생명력", ["explicit.stat_3299347043"], 40),
            new BuildPriceStat("원소 저항", ["explicit.stat_3372524247", "explicit.stat_4220027924"], 20),
            new BuildPriceStat("이동 속도", ["explicit.stat_2250533757"], 10, Off: true),
        };
        var query = AssertSameSearch(Plan(new BuildPrice("장화", Category: "armour.boots", Stats: stats, MinLevel: 45), 60));

        Assert.Equal([StatGroupKind.And, StatGroupKind.Count], query.StatGroups.Select(group => group.Kind));
        Assert.Equal((45, 60), (query.Filters.Single().Min, query.Filters.Single().Max));

        // 거래소 검색 창의 종류 목록에 없는 분류도 그 분류로 찾는다.
        Assert.Equal("덫", AssertSameSearch(Plan(new BuildPrice("덫", Category: "weapon.trap"))).Target.Text);
        // 주얼에는 착용 레벨이 없어 거래소 검색 창에도 그 칸이 없다.
        Assert.Empty(PlanSearch.From(Plan(new BuildPrice("주얼", Category: "jewel", Stats: [stats[0]]), 60), Index).Filters);
    }

    [Fact]
    public void PlainGearKeepsSocketsAndSellerFilter()
    {
        var plan = new PriceCheckPlan
        {
            Item = new ParsedItem { Language = GameLanguage.Korean, RawText = "x", Rarity = ItemRarity.Normal, TypeLine = "대검" },
            Mode = PriceCheckMode.Search,
            League = "Standard",
            BaseType = "대검",
            Category = "weapon.twosword",
            RarityOption = "normal",
            MinItemLevel = 82,
            UseItemLevel = true,
            MinSockets = 3,
            UseSockets = true,
            ExcludeCorrupted = true,
            OnePerSeller = true,
        };

        Assert.Equal(2, AssertSameSearch(plan).Filters.Count);
    }

    [Fact]
    public void UniquesGemsAndCurrencyOpenByName()
    {
        // 고유 아이템은 베이스가 둘인 것도 모두 나오게 이름으로만 찾는다.
        var unique = PlanSearch.From(Plan(TestData.KoreanUniqueBelt), Index);
        Assert.Equal((SearchTargetKind.Unique, "헤드헌터"), (unique.Target.Kind, unique.Target.Value));
        Assert.Null(unique.Rarity);
        Assert.Empty(unique.StatGroups);

        var gem = AssertSameSearch(new PriceCheckPlan
        {
            Item = new ParsedItem { Language = GameLanguage.Korean, RawText = "x", Rarity = ItemRarity.Gem, TypeLine = "불꽃", GemLevel = 19 },
            Mode = PriceCheckMode.Search,
            League = "Standard",
            BaseType = "불꽃",
        });
        Assert.Equal(19, gem.MinLevel);

        var currency = PlanSearch.From(Plan(TestData.KoreanCurrency), Index);
        Assert.Equal(SearchTargetKind.Exchange, currency.Target.Kind);
        Assert.Equal(BuyMethod.All, currency.Method);
        Assert.Contains(currency.Target, Index.Find(currency.Target.Text));
    }

    [Fact]
    public async Task ContinuesTheSameSearchWithoutAskingAgain()
    {
        var ids = string.Join(",", Enumerable.Range(1, 15).Select(number => $"\"r{number}\""));
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean: true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean: true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean: true))
            .On(HttpMethod.Post, "search/", $$"""{"id":"Q1","result":[{{ids}}],"total":15}""")
            .On(HttpMethod.Post, "exchange/", """{"id":"E1","total":0,"result":{}}""")
            .On(HttpMethod.Get, "fetch/", """{"result":[{"id":"r1","listing":{"indexed":"2026-12-20T10:00:00Z","price":{"type":"~b/o","amount":5,"currency":"divine"},"fee":10,"account":{"name":"a#1"}},"item":{"typeLine":"반지"}}]}""");
        int Searches() => handler.Requests.Count(request => request.Method == HttpMethod.Post);
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-28T00:00:00Z"));
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, clock: clock);
        var store = new TradeDataStore(api, cacheRoot);
        var prices = new PriceCheckService(api, store, clock: clock);
        var market = new ItemSearchService(api, store, clock: clock);

        var plan = Plan(TestData.KoreanRareRing);
        Assert.Null(prices.FindEarlierSearch(plan));
        await prices.RunAsync(plan);
        var found = clock.GetUtcNow();
        clock.Advance(TimeSpan.FromMinutes(2));

        var shown = await market.SearchAsync(PlanSearch.From(plan, Index), "Standard", earlier: prices.FindEarlierSearch(plan));
        Assert.Equal(1, Searches());
        Assert.Equal(15, shown.Total);
        Assert.True(shown.HasMore);
        Assert.Equal(found, shown.FoundAt);
        Assert.Equal("https://poe.kakaogames.com/trade2/search/poe2/Standard/Q1", shown.SearchPage!.ToString());

        var currency = Plan(TestData.KoreanCurrency);
        await prices.RunAsync(currency);
        await market.SearchAsync(PlanSearch.From(currency, Index), "Standard", earlier: prices.FindEarlierSearch(currency));
        Assert.Equal(2, Searches());

        // 조건을 고쳤거나 5분이 지났으면 이어받지 않는다.
        plan.Stats[0].Enabled = !plan.Stats[0].Enabled;
        Assert.Null(prices.FindEarlierSearch(plan));
        plan.Stats[0].Enabled = !plan.Stats[0].Enabled;
        Assert.NotNull(prices.FindEarlierSearch(plan));
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Null(prices.FindEarlierSearch(plan));
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }
}
