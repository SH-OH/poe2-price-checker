using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Trade;
using Poe2PriceChecker.Core.Valuables;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>놓치기 쉬운 비싼 아이템: 홈과 "특출난" 읽기, 목록 맞추기, 검색 조건, 시세 받기.</summary>
public sealed class ValuableTests : IDisposable
{
    private static readonly PriceCheckOptions Options = new("Standard");

    private static readonly ValuableCatalog Valuables = new(
        1,
        new DateOnly(2026, 12, 27),
        "Standard",
        [
            new("sword-82", "흰 장비", "대검", "아이템 레벨 82 이상", "", "normal", 400, new BuildItem("대검", "Greatsword"), MinItemLevel: 82),
            new("sword-3", "흰 장비", "대검", "홈 3개, 아이템 레벨 80 이상", "", "normal", 2500, new BuildItem("대검", "Greatsword"), MinItemLevel: 80, MinSockets: 3),
            new("sword-82-3", "흰 장비", "대검", "홈 3개, 아이템 레벨 82 이상", "", "normal", 19500, new BuildItem("대검", "Greatsword"), MinItemLevel: 82, MinSockets: 3),
            new("magic-170", "파란 장비", "양손 검", "물리 피해 170% 이상", "", "magic", 2500, Category: "weapon.twosword",
                Stat: new("explicit.stat_1509134228", "물리 피해 #% 증가", 170), UnidentifiedFrom: 82),
            new("pale", "고유 아이템", "창백한 군주의 요구", "타락하지 않은 것", "", "unique", 9000, new BuildItem("다이아몬드", "Diamond"),
                Unique: new BuildItem("창백한 군주의 요구", "The Pale Lord's Demand"), UnidentifiedFrom: 1),
        ],
        []);

    private static string StatsJson { get; } = """
        {"result":[{"id":"explicit","label":"explicit","entries":[
          {"id":"explicit.stat_1509134228","text":"물리 피해 #% 증가","type":"explicit"},
          {"id":"explicit.stat_681332047","text":"공격 속도 #% 증가","type":"explicit"}]}]}
        """;

    private static string ItemsJson { get; } = """
        {"result":[
          {"id":"weapon","label":"무기","entries":[{"type":"대검"},{"type":"단검"},{"type":"연마한 단검"}]},
          {"id":"jewel","label":"주얼","entries":[{"type":"다이아몬드"},
            {"type":"다이아몬드","name":"창백한 군주의 요구","text":"창백한 군주의 요구 다이아몬드","flags":{"unique":true}}]}]}
        """;

    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private static TradeCatalog Catalog => TradeCatalog.Load(StatsJson, ItemsJson, TestData.StaticJson(korean: true));

    private static PriceCheckPlan Plan(string text) =>
        PriceCheckPlanner.Create(ItemParser.Parse(text), Catalog, ClientStrings.Korean, Options, Valuables);

    private static string WhiteSword(string name, int level, string? sockets, string extra = "") =>
        $"아이템 종류: 양손 검\n아이템 희귀도: 일반\n{name}\n--------\n물리 피해: 50-90\n--------\n요구 사항: 레벨 78, 힘 160\n"
        + (sockets is null ? "" : $"--------\n홈: {sockets}\n")
        + $"--------\n아이템 레벨: {level}\n{extra}";

    private static string MagicSword(int level, string mods) =>
        $"아이템 종류: 양손 검\n아이템 희귀도: 마법\n무자비한 대검 - 기백\n--------\n아이템 레벨: {level}\n--------\n{mods}";

    private static JsonNode Filters(PriceCheckPlan plan) => TradeQueryBuilder.BuildSearch(plan)["query"]!["filters"]!;

    [Theory]
    [InlineData("홈: S S S", 3)]
    [InlineData("홈: S S S ", 3)]
    [InlineData("Sockets: S S", 2)]
    [InlineData("홈: S", 1)]
    [InlineData("비고: Sword", null)]
    public void CountsSockets(string line, int? expected)
    {
        var item = ItemParser.Parse($"아이템 종류: 양손 검\n아이템 희귀도: 일반\n대검\n--------\n{line}\n--------\n아이템 레벨: 82");
        Assert.Equal(expected, item.Sockets);
    }

    [Theory]
    [InlineData("특출난 대검", "대검")]
    [InlineData("연마한 대검", "대검")]
    [InlineData("상급 대검", "대검")]
    [InlineData("연마한 단검", "연마한 단검")] // 이 말로 시작하는 진짜 베이스
    public void FindsBaseBehindStatePrefix(string name, string expected) =>
        Assert.Equal(expected, Plan(WhiteSword(name, 82, null)).BaseType);

    [Theory]
    [InlineData("석궁", "weapon.crossbow", 3)]
    [InlineData("거대 방패", "armour.towershield", 2)]
    [InlineData("Targes", "armour.targe", 2)]
    [InlineData("장갑", "armour.gloves", 2)]
    [InlineData("반지", "accessory.ring", null)]
    [InlineData("화살통", "armour.quiver", null)]
    public void KnowsCurrentClassNamesAndExtraSockets(string itemClass, string category, int? extra)
    {
        Assert.Equal(category, ItemClasses.TradeCategory(itemClass));
        Assert.Equal(extra, ItemClasses.ExtraSockets(category));
    }

    [Fact]
    public void ExceptionalWhiteSwordSearchesByLevelSocketsAndRarity()
    {
        var plan = Plan(WhiteSword("특출난 대검", 84, "S S S"));

        Assert.Equal("sword-82-3", plan.Valuable?.Item.Id);
        Assert.False(plan.Valuable!.Unidentified);
        var filters = Filters(plan);
        Assert.Equal("대검", TradeQueryBuilder.BuildSearch(plan)["query"]!["type"]!.GetValue<string>());
        Assert.Equal("normal", filters["type_filters"]!["filters"]!["rarity"]!["option"]!.GetValue<string>());
        Assert.Equal(82, filters["type_filters"]!["filters"]!["ilvl"]!["min"]!.GetValue<int>());
        Assert.Equal("false", filters["misc_filters"]!["filters"]!["corrupted"]!["option"]!.GetValue<string>());
        Assert.Equal(3, filters["equipment_filters"]!["filters"]!["rune_sockets"]!["min"]!.GetValue<int>());
        Assert.Equal("true", filters["trade_filters"]!["filters"]!["collapse"]!["option"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(79, null, null, 79)] // 조건에 못 미치면 알리지 않되, 같은 레벨 이상과 견준다
    [InlineData(82, "S S", "sword-82", 82)]
    [InlineData(81, "S S S", "sword-3", 80)]
    [InlineData(86, null, "sword-82", 82)]
    public void PicksMostExpensiveMatchingCondition(int level, string? sockets, string? id, int minLevel)
    {
        var plan = Plan(WhiteSword("대검", level, sockets));
        Assert.Equal(id, plan.Valuable?.Item.Id);
        Assert.True(plan.UseItemLevel);
        Assert.Equal(minLevel, plan.MinItemLevel);
        Assert.Equal(sockets?.Length == 5 ? 3 : null, plan.MinSockets);
    }

    [Fact]
    public void WhiteItemWithImplicitStillSearchesItsBase()
    {
        var plan = Plan(WhiteSword("대검", 79, null, "--------\n공격 속도 5% 증가 (implicit)"));
        Assert.Single(plan.Stats);
        Assert.True(plan.UseBaseType);
        Assert.Equal("대검", TradeQueryBuilder.BuildSearch(plan)["query"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void CorruptedItemsAreNotFlagged()
    {
        var plan = Plan(WhiteSword("특출난 대검", 82, "S S S", "--------\n타락"));
        Assert.Null(plan.Valuable);
        Assert.False(plan.ExcludeCorrupted);
    }

    [Fact]
    public void MagicWeaponWithTopRollKeepsOnlyThatStat()
    {
        var plan = Plan(MagicSword(83, "물리 피해 175% 증가\n공격 속도 12% 증가"));

        Assert.Equal("magic-170", plan.Valuable?.Item.Id);
        Assert.Equal("magic", plan.RarityOption);
        Assert.False(plan.UseItemLevel);
        var stat = Assert.Single(plan.Stats, stat => stat.Enabled);
        Assert.Equal(170, stat.Min);
    }

    [Fact]
    public void OrdinaryMagicWeaponDoesNotMixInLowerTiers()
    {
        // 90%면 139지만, 이 단계는 155부터라 아래 단계를 섞지 않는다.
        var plan = Plan(MagicSword(80, "{ 접두어 속성 부여 \"압제적인\" (등급: 2) — 피해, 물리, 공격 }\n물리 피해 155(155-169)% 증가"));
        Assert.Null(plan.Valuable);
        Assert.Equal(155, Assert.Single(plan.Stats).Min);
    }

    [Fact]
    public void UnidentifiedItemsAreHintedOnlyFromTheLevelWhereItCanRoll()
    {
        const string Blue = "아이템 종류: 양손 검\n아이템 희귀도: 마법\n대검\n--------\n아이템 레벨: {0}\n--------\n미확인";
        Assert.True(Plan(Blue.Replace("{0}", "82", StringComparison.Ordinal)).Valuable!.Unidentified);
        Assert.Null(Plan(Blue.Replace("{0}", "81", StringComparison.Ordinal)).Valuable);

        var jewel = Plan("아이템 종류: 주얼\n아이템 희귀도: 고유\n다이아몬드\n--------\n아이템 레벨: 80\n--------\n미확인");
        Assert.Equal("pale", jewel.Valuable?.Item.Id);
        Assert.True(jewel.Valuable!.Unidentified);
    }

    [Fact]
    public void ListEntrySearchesItsOwnCondition()
    {
        var plan = PriceCheckPlanner.CreateFor(Valuables.Items.Single(item => item.Id == "magic-170"), Catalog, GameLanguage.Korean, Options)!;
        var query = TradeQueryBuilder.BuildSearch(plan)["query"]!;
        Assert.Null(query["type"]);
        Assert.Equal("weapon.twosword", query["filters"]!["type_filters"]!["filters"]!["category"]!["option"]!.GetValue<string>());
        Assert.Equal(170, query["stats"]![0]!["filters"]![0]!["value"]!["min"]!.GetValue<double>());

        var unique = PriceCheckPlanner.CreateFor(Valuables.Items.Single(item => item.Id == "pale"), Catalog, GameLanguage.Korean, Options)!;
        Assert.Equal("창백한 군주의 요구", TradeQueryBuilder.BuildSearch(unique)["query"]!["name"]!.GetValue<string>());

        var unknown = Valuables.Items[0] with { Base = new BuildItem("없는 검", "No Such Sword") };
        Assert.Null(PriceCheckPlanner.CreateFor(unknown, Catalog, GameLanguage.Korean, Options));
    }

    [Fact]
    public async Task CollectsPricesAndKeepsThemPerLeague()
    {
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", StatsJson)
            .On(HttpMethod.Get, "data/items", ItemsJson)
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean: true))
            .OnBody(HttpMethod.Post, "search/", "rune_sockets", """{"id":"Q1","result":["r1"],"total":7}""")
            .On(HttpMethod.Post, "search/", """{"id":"Q2","result":[],"total":0}""")
            .On(HttpMethod.Get, "fetch/", """
                {"result":[{"id":"r1","listing":{"indexed":"2026-12-20T10:00:00Z","account":{"name":"s"},"price":{"amount":2,"currency":"divine"}},"item":{}}]}
                """);
        var limiter = new RateLimiter();
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, limiter);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));
        var book = new ValuablePriceBook(cacheRoot);
        book.Use(GameServer.Kakao, "Standard");

        var items = Valuables.Items.Where(item => item.Id == "sword-82-3").ToList();
        // 6시간 한도가 얼마 남지 않았으면 F2에 쓰게 남겨 두고 멈춘다.
        var stopped = await ValuablePriceCollector.CollectAsync(service, items, Options, book, _ => 350, null, _ => { }, searchesLeft: () => ValuablePriceCollector.Reserve);
        Assert.Equal(new CollectResult(0, Stopped: true), stopped);
        Assert.Empty(handler.Requests);

        var saved = await ValuablePriceCollector.CollectAsync(service, items, Options, book, id => id == "divine" ? 350 : null, null, _ => { }, searchesLeft: () => null);

        Assert.Equal(new CollectResult(1, Stopped: false), saved);
        Assert.Equal(700, book.Find("sword-82-3")!.Exalted);
        Assert.Equal(7, book.Find("sword-82-3")!.Total);

        var reopened = new ValuablePriceBook(cacheRoot);
        reopened.Use(GameServer.Kakao, "Standard");
        Assert.Equal(700, reopened.Find("sword-82-3")!.Exalted);
        reopened.Use(GameServer.Kakao, "Hardcore");
        Assert.Null(reopened.Find("sword-82-3"));
    }

    [Fact]
    public void BundledListIsComplete()
    {
        var bundled = ValuableCatalogClient.Bundled();
        Assert.True(bundled.Items.Count >= 15);
        Assert.True(bundled.Materials.Count >= 10);
        Assert.All(bundled.Items, item =>
        {
            Assert.True(item.Exalted > 0, item.Id);
            Assert.NotEmpty(item.How);
            Assert.NotEmpty(item.Condition);
            Assert.True(item.Rarity != "magic" || item.Stat is not null, item.Id);
        });
    }

    [Fact]
    public async Task NewerListFromGitHubReplacesTheBundledOne()
    {
        var json = $$$"""
            {"revision":{{{ValuableCatalogClient.Bundled().Revision + 1}}},"checkedOn":"2027-01-05","league":"L",
             "items":[{"id":"a","group":"흰 장비","label":"대검","condition":"c","how":"h","rarity":"normal","exalted":1,"base":{"ko":"대검","en":"Greatsword"}}],"materials":[]}
            """;
        using (var client = new ValuableCatalogClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "valuable-items.json", json)))
        {
            await client.RefreshAsync();
            Assert.Equal("L", client.Current.League);
        }

        // 다음에 켤 때는 받지 못해도 저장해 둔 목록을 쓴다.
        using var offline = new ValuableCatalogClient("test", cacheRoot, new FakeHandler());
        await offline.RefreshAsync();
        Assert.Equal("L", offline.Current.League);
    }

    [Theory]
    [InlineData("""{"revision":1,"league":"L","items":[],"materials":[]}""")]
    [InlineData("""{"revision":1,"league":"L","items":[{"id":"a","rarity":"rare","base":{"ko":"a","en":"a"}}],"materials":[]}""")]
    [InlineData("""{"revision":1,"league":"L","items":[{"id":"a","rarity":"normal"}],"materials":[]}""")]
    [InlineData("nonsense")]
    public void BrokenListsAreRejected(string json) => Assert.Throws<InvalidDataException>(() => ValuableCatalog.Parse(json));

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }
}
