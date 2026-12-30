using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>거래소가 이름은 똑같이 두고 아이템 종류마다 따로 등록한 옵션을 하나로 다루기.</summary>
public sealed class SameNameStatTests : IDisposable
{
    private const string Staff = "explicit.stat_2886964002";
    private const string Wand = "explicit.stat_586295982";
    private const string Focus = "explicit.stat_3217704906";
    private const string Life = "explicit.stat_3299347043";

    private static readonly TradeCatalog Catalog = TestData.Catalog(korean: true);
    private static readonly ItemSearchIndex Index = new(Catalog);
    private static readonly StatDefinition Spell = Index.FindStat(Staff)!;
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private static string Stats(params StatGroup[] groups) =>
        new ItemSearchQuery(SearchTarget.Anything) { StatGroups = groups }.BuildSearch()["query"]!["stats"]!.ToJsonString();

    private static string Ids(string value = "") => string.Join(',', new[] { Staff, Wand, Focus }.Select(id => $$"""{"id":"{{id}}","disabled":false{{value}}}"""));

    [Fact]
    public void ListShowsTheNameOnce()
    {
        var found = Assert.Single(Index.FindStats("주문 피해 증폭"));
        Assert.Equal((Staff, 2), (found.Id, found.SameIds.Count));
        Assert.All([Staff, Wand, Focus], id => Assert.Same(found, Index.FindStat(id)));
        // 이름이 다르거나 분류가 다르면 합치지 않는다.
        Assert.Equal(2, Index.FindStats("냉기 저항").Count);
        Assert.Empty(Index.FindStat(Life)!.SameIds);
    }

    [Fact]
    public void AnyOfTheSameNameIsEnough()
    {
        var spell = new StatCondition(Spell, 60);
        var life = new StatCondition(Index.FindStat(Life)!, null);
        const string min = ",\"value\":{\"min\":60}";

        Assert.Equal(
            $$$"""[{"type":"and","filters":[{"id":"{{{Life}}}","disabled":false}]},{"type":"count","filters":[{{{Ids(min)}}}],"value":{"min":1}}]""",
            Stats(new StatGroup(StatGroupKind.And, [spell, life])));
        Assert.Equal(
            $$$"""[{"type":"count","filters":[{{{Ids(min)}}},{"id":"{{{Life}}}","disabled":false}],"value":{"min":2}}]""",
            Stats(new StatGroup(StatGroupKind.Count, [spell, life], 2)));
        Assert.Equal($$"""[{"type":"not","filters":[{{Ids(min)}}]}]""", Stats(new StatGroup(StatGroupKind.Not, [spell])));
        Assert.Equal($$"""[{"type":"if","filters":[{{Ids(min)}}]}]""", Stats(new StatGroup(StatGroupKind.If, [spell])));
    }

    /// <summary>매물의 옵션을 눌러도 목록에서 고른 것과 같은 조건이 된다. 그래야 두 번 들어가지 않는다.</summary>
    [Theory]
    [InlineData(Wand)]
    [InlineData("desecrated.stat_586295982")]
    public void ClickingAListedModGivesTheSameCondition(string id)
    {
        var mod = new ListedMod(id.Split('.')[0], "주문 피해 69% 증폭") { SearchId = id };
        var condition = ModCondition.From(mod, Index)!;
        Assert.Same(Spell, condition.Stat);
        Assert.Equal(69, condition.Min);
        Assert.Equal(69, ModCondition.ValueIn(new MarketListing(MarketVenue.Instant, 1, "exalted", "엑잘티드 오브") { Mods = [mod] }, Spell));
        Assert.Contains("stat_586295982", GearScore.Wanted(new ItemSearchQuery(SearchTarget.Anything) { StatGroups = [new StatGroup(StatGroupKind.And, [new StatCondition(Spell, null)])] }));
    }

    /// <summary>시세 창은 전에 첫 번째 것(지팡이용)만 넣어서 마법봉은 매물이 하나도 나오지 않았다.</summary>
    [Fact]
    public void PriceCheckFindsEveryItemKind()
    {
        const string wand = """
            아이템 종류: 마법봉
            아이템 희귀도: 희귀
            폭풍 가지
            마른 마법봉
            --------
            아이템 레벨: 75
            --------
            생명력 최대치 +42
            주문 피해 69% 증폭
            """;
        var plan = PriceCheckPlanner.Create(ItemParser.Parse(wand), Catalog, ClientStrings.Korean, new PriceCheckOptions("Standard"));
        var sent = TradeQueryBuilder.BuildSearch(plan)["query"]!["stats"]!.ToJsonString();
        // 마법봉에는 마법봉용만 붙으므로 그것만 넣는다. 거래소가 받는 조건 수가 적어 "이 중 하나" 묶음을 아낀다.
        Assert.Equal([Life, Wand], JsonNode.Parse(sent)!.AsArray().Single()!["filters"]!.AsArray().Select(filter => (string)filter!["id"]!));
        Assert.Equal(sent, PlanSearch.From(plan, Index).BuildSearch()["query"]!["stats"]!.ToJsonString());
    }

    /// <summary>빌드 찾기는 같은 이름의 id를 늘어놓기도 한다. 하나로 합치고, 이름이 다른 것은 남긴다.</summary>
    [Fact]
    public void BuildPricesMergeTheSameName()
    {
        PriceCheckPlan Plan(params string[] ids) => PriceCheckPlanner.CreateFor(
            new BuildPrice("마법봉", Category: "weapon.wand", Stats: [new BuildPriceStat("주문 피해", ids, 40)]), null, Catalog, ClientStrings.Korean, GameLanguage.Korean, new PriceCheckOptions("Standard"))!;

        Assert.Empty(Assert.Single(Plan(Wand, Staff).Stats).Others);
        var mixed = Plan(Wand, Staff, Life);
        Assert.Equal(Life, Assert.Single(Assert.Single(mixed.Stats).Others).Id);
        var group = Assert.Single(PlanSearch.From(mixed, Index).StatGroups);
        Assert.Equal((StatGroupKind.Count, 2), (group.Kind, group.Stats.Count));
    }

    /// <summary>전체 매물 정렬: 거래소는 id 하나로만 정렬하지만, 이름이 같은 옵션을 모두 합친 순서여야 한다.</summary>
    [Theory]
    [InlineData(300, 0, 0, 3)] // 지팡이만
    [InlineData(0, 300, 0, 3)] // 마법봉만
    [InlineData(300, 300, 0, 3)]
    [InlineData(300, 7, 300, 3)]
    [InlineData(5, 6, 7, 1)] // 거래소가 한 번에 모두 알려 준다.
    public async Task WholeMarketSortMergesTheSameName(int staffs, int wands, int foci, int searches)
    {
        var random = new Random(11);
        var items = new List<Item>();
        foreach (var (id, count) in new[] { (Staff, staffs), (Wand, wands), (Focus, foci) })
        {
            items.AddRange(Enumerable.Range(0, count).Select(_ => new Item(id, random.Next(1, 120), random.Next(1, 400))));
        }

        for (var at = 0; at < items.Count; at++)
        {
            items[at] = items[at] with { Name = $"i{at}", Price = items[at].Price * 1000 + at };
        }

        foreach (var descending in new[] { true, false })
        {
            var trade = new FakeTrade(items);
            using var api = new TradeApiClient(ServerInfo.Kakao, "test", trade, new RateLimiter(new Dictionary<string, IReadOnlyList<RateLimitRule>> { ["data"] = [], ["search"] = [], ["fetch"] = [], ["exchange"] = [] }));
            var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));
            var query = new ItemSearchQuery(SearchTarget.Anything)
            {
                StatGroups = [new StatGroup(StatGroupKind.And, [new StatCondition(Spell, 1)])],
                StatSorts = [new StatSort(Spell, descending)],
            };
            var result = await service.SearchAsync(query, "Standard");
            Assert.Equal(searches, trade.Searches);
            while (result.HasMore)
            {
                await service.LoadMoreAsync(result);
            }

            Assert.Equal(items.Count, result.Total);
            Assert.InRange(result.Listings.Count, Math.Min(items.Count, ItemSearchService.EnoughRanked), 150);
            var expected = items.OrderBy(item => descending ? -item.Value : item.Value).ThenBy(item => item.Price).Take(result.Listings.Count);
            Assert.Equal(expected.Select(item => item.Name), result.Listings.Select(listing => listing.Seller));
            Assert.Equal(searches, trade.Searches);

            await service.SearchAsync(query, "Standard");
            Assert.Equal(searches, trade.Searches);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }

    private sealed record Item(string StatId, int Value, int Price, string Name = "");

    /// <summary>거래소 흉내: 옵션 id가 다르면 이름이 같아도 다른 옵션으로 본다. 정렬할 옵션이 없는 매물은 맨 뒤에 준다.</summary>
    private sealed class FakeTrade(List<Item> items) : HttpMessageHandler
    {
        public int Searches { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("data/"))
            {
                return Json(url.Contains("stats") ? TestData.StatsJson(true) : url.Contains("items") ? TestData.ItemsJson(true) : TestData.StaticJson(true));
            }

            if (url.Contains("fetch/"))
            {
                var ids = url.Split("fetch/")[1].Split('?')[0].Split(',');
                return Json(new JsonObject { ["result"] = new JsonArray([.. ids.Select(id => ToJson(items.Single(item => item.Name == id)))]) }.ToJsonString());
            }

            Searches++;
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var groups = body["query"]!["stats"]!.AsArray();
            var found = items.Where(item => groups.All(group =>
            {
                var matches = group!["filters"]!.AsArray().Count(one => (string)one!["id"]! == item.StatId && item.Value >= ((double?)one["value"]?["min"] ?? 0));
                return (string)group["type"]! == "and" ? matches == group["filters"]!.AsArray().Count : matches >= (int)group["value"]!["min"]!;
            }));
            var (key, order) = body["sort"]!.AsObject().Single();
            var sign = (string?)order == "desc" ? -1 : 1;
            var sorted = found.OrderBy(item => key == "stat." + item.StatId ? sign * item.Value : int.MaxValue).ThenBy(item => item.Price).ToList();
            return Json(new JsonObject { ["id"] = $"Q{Searches}", ["total"] = sorted.Count, ["result"] = new JsonArray([.. sorted.Take(50).Select(item => (JsonNode)item.Name)]) }.ToJsonString());
        }

        private static JsonNode ToJson(Item item) => new JsonObject
        {
            ["id"] = item.Name,
            ["listing"] = new JsonObject { ["fee"] = 1, ["price"] = new JsonObject { ["type"] = "~b/o", ["amount"] = item.Price, ["currency"] = "exalted" }, ["account"] = new JsonObject { ["name"] = item.Name } },
            ["item"] = new JsonObject
            {
                ["typeLine"] = "마른 마법봉",
                ["rarity"] = "Rare",
                ["explicitMods"] = new JsonArray(new JsonObject { ["description"] = $"주문 피해 {item.Value}% 증폭", ["hash"] = $"stat.{item.StatId}" }),
            },
        };

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
