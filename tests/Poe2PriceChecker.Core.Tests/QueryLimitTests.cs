using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>거래소가 받는 조건 수를 줄였을 때(2026-12-30) 알아서 줄여 찾기.</summary>
public sealed class QueryLimitTests : IDisposable
{
    private static readonly TradeCatalog Catalog = TestData.Catalog(korean: true);
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>생명력이 두 줄이라 거래소에서는 합친 +100 하나다.</summary>
    private const string Boots = """
        아이템 종류: 장화
        아이템 희귀도: 희귀
        폭풍 걸음
        누더기 장화
        --------
        아이템 레벨: 75
        --------
        화염 저항 +30%
        생명력 최대치 +60
        냉기 저항 +20%
        생명력 최대치 +40
        카오스 저항 +10%
        이동 속도 25% 증가
        """;

    private static PriceCheckPlan Plan(string text) => PriceCheckPlanner.Create(ItemParser.Parse(text), Catalog, ClientStrings.Korean, new PriceCheckOptions("Standard"));

    private static List<string> On(PriceCheckPlan plan) => plan.Stats.Where(stat => stat.Enabled).Select(stat => stat.Text).ToList();

    /// <summary>2026-12-30 카카오 거래소에 실제로 보내 본 검색과 결과.</summary>
    [Theory]
    [InlineData("and:2", "type:category,rarity", "", true)]
    [InlineData("and:3", "type:category,rarity", "", false)]
    [InlineData("and:3", "type:category", "", true)]
    [InlineData("and:4", "type:category", "", false)]
    [InlineData("and:5", "", "", true)]
    [InlineData("and:6", "", "", false)]
    [InlineData("and:5", "", "type", true)]
    [InlineData("and:3", "type:rarity", "", true)]
    [InlineData("and:3", "type:rarity", "type", false)]
    [InlineData("and:2", "type:rarity", "type", true)]
    [InlineData("and:2", "type:rarity", "name", true)]
    [InlineData("and:3", "misc:corrupted", "name", false)]
    [InlineData("", "type:rarity;misc:corrupted", "name,type", false)]
    [InlineData("and:1 and:1", "type:category", "", true)]
    [InlineData("and:1 and:1", "type:category,rarity", "", false)]
    [InlineData("count:2", "type:category", "", true)]
    [InlineData("count:2", "type:category,rarity", "", false)]
    [InlineData("count:3", "type:category", "", false)]
    [InlineData("and:1 count:2", "", "", true)]
    [InlineData("and:2 count:2", "", "", false)]
    [InlineData("and:1", "type:category,rarity;req:lvl", "", false)]
    [InlineData("and:1", "type:category;req:lvl", "", true)]
    [InlineData("and:1", "type:category,rarity,ilvl", "", true)]
    [InlineData("", "type:rarity;misc:corrupted", "type", true)]
    [InlineData("", "misc:corrupted;equipment:rune_sockets", "type", true)]
    [InlineData("", "trade:price", "type", true)]
    [InlineData("", "trade:account", "type", false)]
    public void CostMatchesWhatTheSiteAccepted(string stats, string filters, string names, bool accepted)
    {
        var query = new JsonObject
        {
            ["stats"] = new JsonArray([.. stats.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(group => group.Split(':')).Select(group => (JsonNode)new JsonObject
            {
                ["type"] = group[0],
                ["filters"] = new JsonArray([.. Enumerable.Range(0, int.Parse(group[1])).Select(id => (JsonNode)new JsonObject { ["id"] = $"s{id}" })]),
            })]),
            ["filters"] = new JsonObject(filters.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(group => group.Split(':')).Select(group =>
                KeyValuePair.Create(group[0] + "_filters", (JsonNode?)new JsonObject
                {
                    ["filters"] = new JsonObject(group[1].Split(',').Select(id => KeyValuePair.Create(id, (JsonNode?)new JsonObject()))),
                }))),
        };
        foreach (var name in names.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            query[name] = "이름";
        }

        Assert.Equal(accepted, QueryCost.Of(new JsonObject { ["query"] = query }) <= QueryCost.GuestLimit);
    }

    [Fact]
    public void KeepsTheOptionsThatMatterMost()
    {
        var plan = Plan(Boots);
        PlanFitter.Fit(plan, null);
        Assert.Equal((6, LocalChecks.None, 0), (On(plan).Count, plan.CheckedHere, plan.LeftOut.Count));

        PlanFitter.Fit(plan, QueryCost.GuestLimit);
        Assert.Equal(["생명력 최대치 +60", "생명력 최대치 +40", "카오스 저항 +10%", "이동 속도 25% 증가"], On(plan));
        Assert.Equal(["화염 저항 +30%", "냉기 저항 +20%"], plan.LeftOut.Select(stat => stat.Text));
        Assert.True(plan.MissingBlocked);
        Assert.False(plan.CanLoosen(0));

        var body = TradeQueryBuilder.BuildSearch(plan);
        Assert.Equal(QueryCost.GuestLimit, QueryCost.Of(body));
        Assert.DoesNotContain("rarity", body.ToJsonString());
        // 60과 40의 90%를 더한 값.
        Assert.Contains("""{"id":"explicit.stat_3299347043","disabled":false,"value":{"min":90}}""", body.ToJsonString());

        // 거래소 검색 창으로 옮겨도 같은 조건이다.
        var market = PlanSearch.From(plan, new ItemSearchIndex(Catalog));
        Assert.Null(market.Rarity);
        Assert.Equal(body["query"]!["stats"]!.ToJsonString(), market.BuildSearch()["query"]!["stats"]!.ToJsonString());
    }

    /// <summary>사용자가 하나를 바꿔 켜면 그것을 남기고, 덜 중요한 것을 끈다.</summary>
    [Fact]
    public void KeepsWhatThePersonPicked()
    {
        var plan = Plan(Boots);
        PlanFitter.Fit(plan, QueryCost.GuestLimit);
        var fire = plan.LeftOut[0];
        fire.Enabled = fire.Picked = true;
        PlanFitter.Fit(plan, QueryCost.GuestLimit);
        Assert.Contains(fire.Text, On(plan));
        Assert.DoesNotContain("카오스 저항 +10%", On(plan));
        Assert.DoesNotContain(fire, plan.LeftOut);
        Assert.Equal(2, plan.LeftOut.Count);
    }

    /// <summary>흰 장비는 아이템 레벨까지는 거래소가 가리고, 타락은 받은 매물에서 가린다.</summary>
    [Fact]
    public void BuildPriceKeepsWearLevelAndItsFirstOption()
    {
        var plan = PriceCheckPlanner.CreateFor(
            new BuildPrice("장화", Category: "armour.boots", MinLevel: 20, Stats: [new("냉기 저항", ["explicit.stat_4220027924"], 10), new("이동 속도", ["explicit.stat_2250533757"], 20)]),
            32, Catalog, ClientStrings.Korean, GameLanguage.Korean, new PriceCheckOptions("Standard"))!;
        PlanFitter.Fit(plan, QueryCost.GuestLimit);
        Assert.Equal(["냉기 저항"], On(plan));
        Assert.True(plan.UseWearLevel);
        Assert.Empty(plan.LeftOutConditions);
    }

    /// <summary>거절당하면 바로 줄여 다시 찾고, 다음부터는 처음부터 줄여 보낸다. 거래소에서 뺀 희귀도는 받은 매물에서 가린다.</summary>
    [Fact]
    public async Task RetriesWithFewerConditionsAndRemembers()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 30, 6, 0, 0, TimeSpan.Zero));
        var site = new Site { Limit = QueryCost.GuestLimit };
        using var api = Client(site, clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot), clock: clock);

        var plan = await service.PlanAsync(Boots, new PriceCheckOptions("Standard"));
        Assert.Equal(6, On(plan).Count);
        var result = await service.RunAsync(plan);
        Assert.Equal(2, site.Searches.Count);
        Assert.Equal(4, On(plan).Count);
        // 매물 12개 중 짝수 번째 6개는 고유 아이템이다.
        Assert.Equal((6, 6), (result.Listings.Count, result.Total));
        Assert.All(result.Listings, listing => Assert.Equal("Rare", listing.Detail!.Rarity));

        var next = await service.PlanAsync(Boots.Replace("+60", "+70"), new PriceCheckOptions("Standard"));
        Assert.Equal(4, On(next).Count);
        await service.RunAsync(next);
        Assert.Equal(3, site.Searches.Count);

        // 거래소 검색 창의 검색은 사용자가 정한 것이라 줄이지 않고, 보내지 않은 채 알린다.
        var market = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));
        var query = new ItemSearchQuery(new SearchTarget(SearchTargetKind.ItemKind, "장화", "종류 전체", "armour.boots"))
        {
            StatGroups = [new StatGroup(StatGroupKind.And, [.. new[] { "3299347043", "3372524247", "4220027924", "2250533757" }.Select(id => new StatCondition("explicit.stat_" + id, 1))])],
        };
        var error = await Assert.ThrowsAsync<QueryTooComplexException>(() => market.SearchAsync(query, "Standard"));
        Assert.Contains("옵션 3개까지", error.Message);
        Assert.Equal(3, site.Searches.Count);

        // 한 시간 뒤에는 거래소가 다시 다 받는지 원래 조건으로 물어본다.
        clock.Advance(TimeSpan.FromMinutes(61));
        site.Limit = 100;
        var later = await service.PlanAsync(Boots, new PriceCheckOptions("Standard"));
        await service.RunAsync(later);
        Assert.Equal((6, 4), (On(later).Count, site.Searches.Count));
    }

    /// <summary>거래소가 지금보다 더 줄여도 한 번에 1점씩 낮춰 찾는다.</summary>
    [Fact]
    public async Task FollowsAnEvenLowerLimit()
    {
        var site = new Site { Limit = 4 };
        using var api = Client(site, TimeProvider.System);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));
        var plan = await service.PlanAsync(Boots, new PriceCheckOptions("Standard"));
        await service.RunAsync(plan);
        Assert.Equal([5, 4], site.Searches.Skip(1));
        Assert.Equal(["생명력 최대치 +60", "생명력 최대치 +40", "이동 속도 25% 증가"], On(plan));

        site.Limit = 0;
        await Assert.ThrowsAsync<QueryTooComplexException>(() => service.RunAsync(plan, useCache: false));
    }

    /// <summary>옵션이 많은 검색만 로그인해서 보내고, 매물 조회와 옵션이 적은 검색은 로그인 없이 보낸다.</summary>
    [Fact]
    public async Task SendsOnlyBigSearchesAsMember()
    {
        var site = new Site { Limit = QueryCost.GuestLimit };
        var member = new Member { Limit = 100 };
        using var api = Client(site, TimeProvider.System, member);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));

        var plan = await service.PlanAsync(Boots, new PriceCheckOptions("Standard"));
        var result = await service.RunAsync(plan);
        Assert.Equal((6, 0, LocalChecks.None), (On(plan).Count, plan.LeftOut.Count, plan.CheckedHere));
        Assert.Equal((12, 10), (result.Total, result.Listings.Count));
        Assert.Empty(site.Searches);
        Assert.Single(member.Searches);
        Assert.Equal(1, member.Requests);

        plan.Stats.ForEach(stat => stat.Enabled = false);
        plan.Stats[0].Enabled = true;
        PlanFitter.Fit(plan, QueryCost.GuestLimit);
        await api.SearchAsync("Standard", TradeQueryBuilder.BuildSearch(plan));
        Assert.Single(site.Searches);
        Assert.Equal(1, member.Requests);
    }

    /// <summary>로그인한 검색의 제한은 알려져 있지 않으므로, 거절당하면 범위를 반씩 좁혀 찾고 곧 더 거절당하지 않는다.</summary>
    [Theory]
    [InlineData(7)]
    [InlineData(6)]
    [InlineData(5)]
    public async Task FindsTheMemberLimit(int limit)
    {
        var site = new Site { Limit = QueryCost.GuestLimit };
        var member = new Member { Limit = limit };
        using var api = Client(site, TimeProvider.System, member);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));

        var plan = await service.PlanAsync(Boots, new PriceCheckOptions("Standard"));
        await service.RunAsync(plan);
        Assert.InRange(member.Searches.Count + site.Searches.Count, 2, 5);
        Assert.True(QueryCost.Of(TradeQueryBuilder.BuildSearch(plan)) <= limit);
        Assert.True(On(plan).Count >= 4);

        await service.RunAsync(await service.PlanAsync(Boots.Replace("+60", "+70"), new PriceCheckOptions("Standard")));
        var before = member.Refused;
        Assert.InRange(before, 1, 3);
        await service.RunAsync(await service.PlanAsync(Boots.Replace("+60", "+80"), new PriceCheckOptions("Standard")));
        Assert.Equal(before, member.Refused);

        // 거래소 검색 창에는 로그인한 검색에도 제한이 있다고 알린다.
        var market = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));
        var many = new ItemSearchQuery(new SearchTarget(SearchTargetKind.ItemKind, "장화", "종류 전체", "armour.boots"))
        {
            StatGroups = [new StatGroup(StatGroupKind.And, [.. Enumerable.Range(1, 30).Select(id => new StatCondition($"explicit.stat_{id}", 1))])],
        };
        var error = await Assert.ThrowsAsync<QueryTooComplexException>(() => market.SearchAsync(many, "Standard"));
        Assert.True(error.Member);
        Assert.Equal(before, member.Refused);
    }

    /// <summary>로그인이 풀렸거나 브라우저가 답하지 않으면 로그인하지 않은 때처럼 줄여 찾는다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FallsBackToGuestSearch(bool loggedOut)
    {
        var site = new Site { Limit = QueryCost.GuestLimit };
        var member = new Member { Limit = loggedOut ? QueryCost.GuestLimit : 100, LoggedOut = loggedOut, Silent = !loggedOut };
        using var api = Client(site, TimeProvider.System, member);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));

        var plan = await service.PlanAsync(Boots, new PriceCheckOptions("Standard"));
        var result = await service.RunAsync(plan);
        Assert.Equal((4, 2, 6), (On(plan).Count, site.Searches.Count, result.Listings.Count));
        Assert.Equal(1, member.Requests);

        await service.RunAsync(await service.PlanAsync(Boots.Replace("+60", "+70"), new PriceCheckOptions("Standard")));
        Assert.Equal(1, member.Requests);
    }

    /// <summary>필터만으로 제한을 넘으면 더 뺄 것이 없으므로 되풀이하지 않고 알린다.</summary>
    [Fact]
    public async Task StopsWhenNothingIsLeftToDrop()
    {
        var site = new Site { Limit = 0 };
        var member = new Member { Limit = 0 };
        using var api = Client(site, TimeProvider.System, member);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));
        var plan = await service.PlanAsync(Boots, new PriceCheckOptions("Standard"));
        await Assert.ThrowsAsync<QueryTooComplexException>(() => service.RunAsync(plan));
        Assert.InRange(member.Searches.Count + site.Searches.Count, 1, 9);
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }

    private static TradeApiClient Client(Site site, TimeProvider clock, ITradeMember? member = null) => new(ServerInfo.Kakao, "test", site,
        new RateLimiter(new Dictionary<string, IReadOnlyList<RateLimitRule>> { ["data"] = [], ["search"] = [], ["fetch"] = [], ["exchange"] = [] }), clock, member: member);

    /// <summary>로그인한 브라우저 흉내. 점수가 Limit을 넘으면 거절한다.</summary>
    private sealed class Member : ITradeMember
    {
        private readonly HttpMessageInvoker site;
        private readonly Site inner = new();
        private bool ready = true;

        public Member() => site = new HttpMessageInvoker(inner);

        public int Limit { get => inner.Limit; set => inner.Limit = value; }

        public bool LoggedOut { get; init; }

        public bool Silent { get; init; }

        public int Requests { get; private set; }

        public List<int> Searches => inner.Searches;

        public int Refused => Searches.Count(cost => cost > Limit);

        public bool IsReady => ready;

        public async Task<HttpResponseMessage?> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (Silent)
            {
                return null;
            }

            var sent = new HttpRequestMessage(request.Method, new Uri(ServerInfo.Kakao.ApiBase, request.RequestUri!)) { Content = request.Content };
            return await site.SendAsync(sent, cancellationToken);
        }

        public Task<bool> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(ready = !LoggedOut);
    }

    /// <summary>점수가 Limit을 넘는 검색을 실제 거래소와 같은 글로 거절한다.</summary>
    private sealed class Site : HttpMessageHandler
    {
        public int Limit { get; set; }

        public List<int> Searches { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("data/"))
            {
                return Json(url.Contains("stats") ? TestData.StatsJson(true) : url.Contains("items") ? TestData.ItemsJson(true) : TestData.StaticJson(true));
            }

            if (url.Contains("fetch/"))
            {
                return Json(new JsonObject
                {
                    ["result"] = new JsonArray([.. url.Split("fetch/")[1].Split('?')[0].Split(',').Select(id => (JsonNode)new JsonObject
                    {
                        ["id"] = id,
                        ["listing"] = new JsonObject { ["fee"] = 1, ["price"] = new JsonObject { ["type"] = "~b/o", ["amount"] = 1, ["currency"] = "exalted" }, ["account"] = new JsonObject { ["name"] = id } },
                        ["item"] = new JsonObject { ["typeLine"] = "누더기 장화", ["rarity"] = int.Parse(id) % 2 == 0 ? "Unique" : "Rare" },
                    })]),
                }.ToJsonString());
            }

            var cost = QueryCost.Of(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject());
            Searches.Add(cost);
            return cost > Limit
                ? Json("""{"error":{"code":2,"message":"쿼리가 너무 복잡합니다. 사용하는 필터 개수를 줄이십시오.\n로그인 시, 이 제한 수치가 증가합니다."}}""", HttpStatusCode.BadRequest)
                : Json(new JsonObject { ["id"] = "Q", ["total"] = 12, ["result"] = new JsonArray([.. Enumerable.Range(1, 12).Select(id => (JsonNode)id.ToString())]) }.ToJsonString());
        }

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
