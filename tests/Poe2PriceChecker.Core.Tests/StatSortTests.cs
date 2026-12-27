using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>옵션 정렬: 거래소는 기준을 하나만 받고 50개까지만 알려 주지만, 여러 기준으로도 전체 순서가 맞아야 한다.</summary>
public sealed class StatSortTests : IDisposable
{
    private const string Life = "explicit.stat_3299347043";
    private const string Fire = "explicit.stat_3372524247";
    private const string Cold = "explicit.stat_4220027924";
    private const string TotalLife = "pseudo.pseudo_total_life";

    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ItemSearchIndex index = new(TestData.Catalog(korean: true));

    private ItemSearchQuery Rings => new(index.Find("반지")[0])
    {
        StatGroups = [new StatGroup(StatGroupKind.And, [new StatCondition(Life, 1), new StatCondition(Fire, 1), new StatCondition(Cold, 1)])],
    };

    private StatSort By(string id, bool descending = true) => new(index.FindStat(id)!, descending);

    private static Ring[] Many(int count, int lives, int fires, int seed = 7)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(at => new Ring($"r{at}", random.Next(1, lives + 1), random.Next(1, fires + 1), random.Next(1, 4), 1 + at))];
    }

    private async Task<(ItemSearchService Service, FakeTrade Trade)> StartAsync(Ring[] rings)
    {
        var trade = new FakeTrade(rings);
        var api = new TradeApiClient(ServerInfo.Kakao, "test", trade, new RateLimiter(new Dictionary<string, IReadOnlyList<RateLimitRule>> { ["data"] = [], ["search"] = [], ["fetch"] = [], ["exchange"] = [] }));
        const string rates = """
            {"core":{"items":[{"id":"divine","name":"Divine Orb"}],"rates":{"exalted":340},"primary":"divine"},
             "lines":[{"id":"exalted","primaryValue":0.00294}],"items":[{"id":"exalted","name":"Exalted Orb"}]}
            """;
        var ninja = new NinjaPriceClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "type=Currency", rates), periodicRefresh: false);
        ninja.Use("Standard");
        await ninja.RefreshAsync(CancellationToken.None);
        return (new ItemSearchService(api, new TradeDataStore(api, cacheRoot), ninja), trade);
    }

    private static string Text(IEnumerable<Ring> rings) => string.Join(' ', rings.Select(ring => $"{ring.Life}/{ring.Fire}/{ring.Cold}/{ring.Price}"));

    private static string Text(ItemSearchResult result, Ring[] rings) => Text(result.Listings.Select(listing => rings.Single(ring => ring.Id == listing.Seller)));

    [Fact]
    public void QuerySendsOnlyTheFirstStatSort()
    {
        var query = Rings with { StatSorts = [By(Life), By(Fire, descending: false)] };
        Assert.Equal("""{"stat.explicit.stat_3299347043":"desc"}""", query.BuildSearch()["sort"]!.ToJsonString());
        Assert.Equal("""{"stat.explicit.stat_3372524247":"asc"}""", (query with { StatSorts = [By(Fire, descending: false)] }).BuildSearch()["sort"]!.ToJsonString());
        Assert.Equal("""{"price":"asc"}""", (query with { SortsFrontOnly = true }).BuildSearch()["sort"]!.ToJsonString());
        Assert.False(ItemSearchService.IsSame(query, query with { StatSorts = [By(Life)] }));
        Assert.False(ItemSearchService.IsSame(query, query with { SortsFrontOnly = true }));
        Assert.True(ItemSearchService.IsSame(query, query with { StatSorts = [By(Life), By(Fire, descending: false)] }));

        // 화폐에는 옵션이 없다.
        var currency = new ItemSearchQuery(index.Find("카오스 오브")[0]) { StatSorts = [By(Life)] };
        Assert.False(currency.SortsByStats);
    }

    /// <summary>옵션 하나와 싼 순서는 거래소가 그대로 정렬해 준다. 더 보기도 된다.</summary>
    [Fact]
    public async Task OneStatSortUsesTheTradeSiteOrder()
    {
        var rings = Many(300, 5, 40);
        var (service, trade) = await StartAsync(rings);
        var result = await service.SearchAsync(Rings with { StatSorts = [By(Fire)] }, "Standard");
        Assert.Equal((10, true, 300), (result.Listings.Count, result.HasMore, result.Total));
        await service.LoadMoreAsync(result);
        Assert.Equal(Text(rings.OrderByDescending(ring => ring.Fire).ThenBy(ring => ring.Price).Take(20)), Text(result, rings));
        Assert.Equal(1, trade.Searches);
    }

    /// <summary>수치 종류가 많거나 적어도, 보여 준 것은 전체 매물을 정렬한 것의 앞부분과 같아야 한다.</summary>
    [Theory]
    [InlineData(400, 3, 200)] // 첫 기준이 거의 같다.
    [InlineData(400, 200, 5)] // 첫 기준이 거의 다르다.
    [InlineData(400, 30, 3)]
    [InlineData(3000, 2, 2)] // 모든 기준이 거의 같다.
    [InlineData(45, 4, 4)] // 거래소가 모두 알려 준다.
    public async Task SeveralStatSortsMatchTheWholeMarket(int count, int lives, int fires)
    {
        var rings = Many(count, lives, fires);
        foreach (var sort in new[] { SearchSort.PriceAscending, SearchSort.PriceDescending })
        {
            var (service, trade) = await StartAsync(rings);
            var result = await service.SearchAsync(Rings with { Sort = sort, StatSorts = [By(Life), By(Fire, descending: false), By(Cold)] }, "Standard");
            var ordered = rings.OrderByDescending(ring => ring.Life).ThenBy(ring => ring.Fire).ThenByDescending(ring => ring.Cold)
                .ThenBy(ring => sort == SearchSort.PriceAscending ? ring.Price : -ring.Price).ToList();
            Assert.Equal(count, result.Total);
            Assert.InRange(result.Listings.Count, 10, 50);
            Assert.Equal(Text(ordered.Take(result.Listings.Count)), Text(result, rings));
            Assert.InRange(trade.Searches, 1, 4);

            while (result.HasMore)
            {
                await service.LoadMoreAsync(result);
            }

            Assert.InRange(result.Listings.Count, Math.Min(count, ItemSearchService.EnoughRanked), 100);
            Assert.Equal(Text(ordered.Take(result.Listings.Count)), Text(result, rings));

            // 같은 검색은 받아 둔 것을 쓴다.
            var before = trade.Searches;
            await service.SearchAsync(result.Query, "Standard");
            Assert.Equal(before, trade.Searches);
        }
    }

    /// <summary>앞쪽 50개만 정렬하면 정렬을 바꿔도 거래소에서 다시 찾지 않는다.</summary>
    [Fact]
    public async Task FrontOnlySortsTheCheapestWithoutSearchingAgain()
    {
        var rings = Many(400, 5, 40);
        var (service, trade) = await StartAsync(rings);
        await service.SearchAsync(Rings, "Standard");
        var cheapest = rings.OrderBy(ring => ring.Price).Take(50).ToList();

        var query = Rings with { StatSorts = [By(Fire)], SortsFrontOnly = true };
        var result = await service.SearchAsync(query, "Standard");
        Assert.Equal(Text(cheapest.OrderByDescending(ring => ring.Fire).ThenBy(ring => ring.Price)), Text(result, rings));
        Assert.Equal((400, false), (result.Total, result.HasMore));

        result = await service.SearchAsync(query with { StatSorts = [By(Cold), By(Life, descending: false)] }, "Standard");
        Assert.Equal(Text(cheapest.OrderByDescending(ring => ring.Cold).ThenBy(ring => ring.Life).ThenBy(ring => ring.Price)), Text(result, rings));
        Assert.Equal((1, 5), (trade.Searches, trade.Fetches));

        // 옵션 정렬을 빼면 원래 순서로 돌아온다.
        Assert.Equal(Text(cheapest), Text(await service.SearchAsync(Rings, "Standard"), rings));
        Assert.Equal(1, trade.Searches);
    }

    /// <summary>매물을 모두 받았으면 옵션 정렬을 더하거나 바꾸거나 빼는 데 거래소를 쓰지 않는다.</summary>
    [Fact]
    public async Task CompleteResultsAreResortedHere()
    {
        var rings = Many(12, 3, 9);
        var (service, trade) = await StartAsync(rings);
        var first = await service.SearchAsync(Rings with { StatSorts = [By(Life), By(Fire)] }, "Standard");
        Assert.Equal(Text(rings.OrderByDescending(ring => ring.Life).ThenByDescending(ring => ring.Fire).ThenBy(ring => ring.Price)), Text(first, rings));
        Assert.Equal(Text(rings.OrderBy(ring => ring.Fire).ThenBy(ring => ring.Price)), Text(await service.SearchAsync(Rings with { StatSorts = [By(Fire, descending: false)] }, "Standard"), rings));
        Assert.Equal(Text(rings.OrderBy(ring => ring.Price)), Text(await service.SearchAsync(Rings, "Standard"), rings));
        Assert.Equal(1, trade.Searches);
    }

    /// <summary>더 찾다가 막혀도 그때까지 받은 매물은 보여 준다.</summary>
    [Fact]
    public async Task FailureWhileBreakingTiesKeepsWhatWasFound()
    {
        var rings = Many(400, 1, 200);
        var (service, trade) = await StartAsync(rings);
        trade.FailAfterSearches = 1;
        var result = await service.SearchAsync(Rings with { StatSorts = [By(Life), By(Fire)] }, "Standard");
        Assert.NotNull(result.Warning);
        Assert.Equal(20, result.Listings.Count);
        Assert.False(result.HasMore);
    }

    [Fact]
    public async Task TotalsAreRequestedOnlyWhenNeeded()
    {
        var (service, trade) = await StartAsync(Many(12, 9, 9));
        var plain = await service.SearchAsync(Rings, "Standard");
        Assert.DoesNotContain("pseudos", trade.LastFetch);
        Assert.Empty(plain.Listings[0].Totals);

        var query = Rings with { StatGroups = [new StatGroup(StatGroupKind.And, [new StatCondition(TotalLife, 1)])], StatSorts = [By(TotalLife)], SortsFrontOnly = true };
        var result = await service.SearchAsync(query, "Standard");
        Assert.EndsWith("&pseudos%5B%5D=pseudo.pseudo_total_life", trade.LastFetch);
        var values = result.Listings.Select(listing => ModCondition.ValueIn(listing, index.FindStat(TotalLife)!)).ToList();
        Assert.Equal(values.OrderByDescending(value => value), values);
        Assert.All(values, value => Assert.True(value > 0));
    }

    [Fact]
    public void ValueMatchesWhatTheTradeSiteCompares()
    {
        var life = index.FindStat(Life)!;
        Assert.Equal(51, Value(new ListedMod("explicit", "생명력 최대치 +51") { SearchId = Life }));
        // 분열, 훼손, 제작 옵션도 일반 옵션으로 찾고, 한 매물에 둘이면 더한다.
        Assert.Equal(81, Value(new ListedMod("explicit", "생명력 최대치 +51") { SearchId = Life }, new ListedMod("desecrated", "생명력 최대치 +30") { SearchId = "desecrated.stat_3299347043" }));
        // 룬 효과는 따로 찾는다.
        Assert.Null(Value(new ListedMod("rune", "생명력 최대치 +30") { SearchId = "rune.stat_3299347043" }));
        Assert.Null(Value());

        double? Value(params ListedMod[] mods) => ModCondition.ValueIn(new MarketListing(MarketVenue.Instant, 1, "exalted", "엑잘티드 오브") { Mods = mods }, life);
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }

    private sealed record Ring(string Id, int Life, int Fire, int Cold, int Price)
    {
        public int Of(string stat) => stat switch { StatSortTests.Life or TotalLife => Life, StatSortTests.Fire => Fire, StatSortTests.Cold => Cold, _ => throw new ArgumentException(stat) };
    }

    /// <summary>거래소 흉내: 정렬 기준은 하나만 받고, 수치가 같으면 싼 것부터, 50개까지만 알려 준다.</summary>
    private sealed class FakeTrade(Ring[] rings) : HttpMessageHandler
    {
        public int Searches { get; private set; }
        public int Fetches { get; private set; }
        public string LastFetch { get; private set; } = string.Empty;
        public int FailAfterSearches { get; set; } = int.MaxValue;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("data/"))
            {
                return Json(url.Contains("stats") ? TestData.StatsJson(true) : url.Contains("items") ? TestData.ItemsJson(true) : TestData.StaticJson(true));
            }

            if (url.Contains("fetch/"))
            {
                Fetches++;
                LastFetch = url;
                var ids = url.Split("fetch/")[1].Split('?')[0].Split(',');
                Assert.InRange(ids.Length, 1, 10);
                return Json(new JsonObject { ["result"] = new JsonArray([.. ids.Select(id => (JsonNode)ToJson(rings.Single(ring => ring.Id == id), url.Contains("pseudos")))]) }.ToJsonString());
            }

            if (++Searches > FailAfterSearches)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":{"code":2,"message":"x"}}""") };
            }

            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var conditions = body["query"]!["stats"]!.AsArray().SelectMany(group => group!["filters"]!.AsArray()).ToList();
            var found = rings.Where(ring => conditions.All(one => ring.Of((string)one!["id"]!) >= ((double?)one["value"]?["min"] ?? 0) && ring.Of((string)one["id"]!) <= ((double?)one["value"]?["max"] ?? 1e9)));
            var (key, order) = body["sort"]!.AsObject().Single();
            var sign = (string?)order == "desc" ? -1 : 1;
            var sorted = found.OrderBy(ring => sign * (key == "price" ? ring.Price : ring.Of(key["stat.".Length..]))).ThenBy(ring => ring.Price).ToList();
            return Json(new JsonObject { ["id"] = $"Q{Searches}", ["total"] = sorted.Count, ["result"] = new JsonArray([.. sorted.Take(50).Select(ring => (JsonNode)ring.Id)]) }.ToJsonString());
        }

        private static JsonObject ToJson(Ring ring, bool totals)
        {
            var item = new JsonObject
            {
                ["name"] = "고리",
                ["typeLine"] = "사파이어 반지",
                ["rarity"] = "Rare",
                ["explicitMods"] = new JsonArray(Mod($"생명력 최대치 +{ring.Life}", Life), Mod($"화염 저항 +{ring.Fire}%", Fire), Mod($"냉기 저항 +{ring.Cold}%", Cold)),
            };
            if (totals)
            {
                item["pseudoMods"] = new JsonArray(Mod($"생명력 최대치 합 +{ring.Life}", TotalLife));
            }

            return new JsonObject
            {
                ["id"] = ring.Id,
                ["listing"] = new JsonObject { ["fee"] = 1, ["price"] = new JsonObject { ["type"] = "~b/o", ["amount"] = ring.Price, ["currency"] = "exalted" }, ["account"] = new JsonObject { ["name"] = ring.Id } },
                ["item"] = item,
            };

            static JsonNode Mod(string text, string id) => new JsonObject { ["description"] = text, ["hash"] = $"stat.{id}" };
        }

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
