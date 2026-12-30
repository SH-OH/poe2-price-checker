using System.Net;
using System.Text;
using System.Text.Json;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>2026-12-31 재검토에서 찾아 고친 것: 훼손 옵션, 경로석, 젬 홈, 물리 무기, 팔린 매물.</summary>
public sealed class SearchReviewTests : IDisposable
{
    private static readonly TradeCatalog Catalog = TestData.Catalog(korean: true);
    private static readonly PriceCheckOptions Options = new("Standard");
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private const string Waystone = """
        아이템 종류: 경로석
        아이템 희귀도: 희귀
        잊힌 길
        경로석 (15등급)
        --------
        몬스터 레벨: 79
        부활 횟수: 0 (augmented)
        아이템 희귀도: +16% (augmented)
        무리 규모: +7% (augmented)
        몬스터 희귀도: +84% (augmented)
        경로석 출현 확률: +135% (augmented)
        --------
        아이템 레벨: 79
        --------
        이동 속도 25% 증가
        --------
        타락
        """;

    /// <summary>초당 물리 피해 (100+200)/2 × 1.5 = 225, 퀄리티 20%면 270.</summary>
    private const string Mace = """
        아이템 종류: 양손 철퇴
        아이템 희귀도: 희귀
        파멸의 울림
        모루 대형 망치
        --------
        물리 피해: 100-200 (augmented)
        화염 피해: 10-20 (augmented)
        치명타 명중 확률: 5.00%
        초당 공격 횟수: 1.50 (augmented)
        --------
        아이템 레벨: 80
        --------
        물리 피해 150% 증가
        공격 속도 14% 증가
        모든 근접 스킬 레벨 +3
        """;

    private static PriceCheckPlan Plan(string text) => PriceCheckPlanner.Create(ItemParser.Parse(text), Catalog, ClientStrings.Korean, Options);

    private static JsonElement Query(PriceCheckPlan plan) => JsonSerializer.SerializeToElement(TradeQueryBuilder.BuildSearch(plan)).GetProperty("query");

    [Theory]
    [InlineData("카오스 저항 +12% (desecrated)", "explicit.stat_2923486259")]
    [InlineData("생명력 최대치 +80 (fractured)", "explicit.stat_3299347043")]
    [InlineData("화염 저항 +30% (crafted)", "explicit.stat_3372524247")]
    // 일반 옵션에 없는 것은 붙은 방법 그대로 찾는다.
    [InlineData("지난 8초 이내 냉기 주입을 획득한 경우 냉기 피해 20% 증가 (crafted)", "crafted.stat_1002535626")]
    [InlineData("지난 8초 이내 냉기 주입을 획득한 경우 냉기 피해 20% 증가 (desecrated)", null)]
    [InlineData("냉기 저항 +20% (implicit)", "implicit.stat_4220027924")]
    public void FindsAnOptionHoweverItWasAdded(string line, string? id)
    {
        var plan = Plan($"아이템 종류: 장화\n아이템 희귀도: 희귀\n폭풍 걸음\n누더기 장화\n--------\n아이템 레벨: 75\n--------\n{line}");
        Assert.Equal(id, plan.Stats.SingleOrDefault()?.Match.Stat.Id);
    }

    [Fact]
    public void WaystoneIsComparedByTierAndRewards()
    {
        var plan = Plan(Waystone);
        PlanFitter.Fit(plan, QueryCost.GuestLimit);

        var query = Query(plan);
        Assert.Equal("경로석 (15등급)", query.GetProperty("type").GetString());
        Assert.Equal(
            """{"map_bonus":{"min":135},"map_iir":{"min":16},"map_rare_monsters":{"min":84}}""",
            query.GetProperty("filters").GetProperty("map_filters").GetProperty("filters").GetRawText());
        Assert.DoesNotContain("stat_", query.GetRawText());
        Assert.Empty(plan.LeftOutConditions);
        // 끈 수치도 화면에서 켤 수 있다.
        Assert.Contains(plan.Values, value => value is { Enabled: false, Text: "무리 규모 7 이상" });

        var market = PlanSearch.From(plan, new ItemSearchIndex(Catalog));
        Assert.Equal(["경로석 출현 확률 135 이상", "몬스터 희귀도 84 이상", "아이템 희귀도 증가 16 이상"], market.Filters.Select(filter => filter.Summary).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("홈: G G G G G", 5)]
    [InlineData("홈: W-W-W", 3)]
    [InlineData("홈: G G", null)]
    [InlineData("시전 시간: 1.00초", null)]
    public void GemWithExtraSocketsIsComparedWithSameSockets(string line, int? sockets)
    {
        var plan = Plan($"아이템 종류: 스킬 젬\n아이템 희귀도: 젬\n혜성\n--------\n레벨: 19\n{line}\n퀄리티: +20% (augmented)");
        PlanFitter.Fit(plan, QueryCost.GuestLimit);
        var misc = Query(plan).GetProperty("filters").GetProperty("misc_filters").GetProperty("filters");
        Assert.Equal(19, misc.GetProperty("gem_level").GetProperty("min").GetInt32());
        Assert.Equal(sockets, misc.TryGetProperty("gem_sockets", out var filter) ? filter.GetProperty("min").GetInt32() : null);
    }

    [Theory]
    [InlineData("", 270)]
    [InlineData("퀄리티: +20% (augmented)\n", 225)]
    [InlineData("퀄리티: +10% (augmented)\n", 245)]
    [InlineData("퀄리티: +25% (augmented)\n", 225)]
    public void PhysicalDpsIsCountedAtTwentyQuality(string quality, double dps)
    {
        var plan = Plan(Mace.Replace("물리 피해: 100", quality + "물리 피해: 100"));
        var value = Assert.Single(plan.Values);
        Assert.Equal(("pdps", dps, false), (value.Filter.Id, value.Min, value.Enabled));
        // 원소 피해가 더 크면 물리 무기로 보지 않는다.
        Assert.Empty(Plan(Mace.Replace("화염 피해: 10-20", "화염 피해: 100-220")).Values);
    }

    /// <summary>사용자가 켠 옵션이 들어갈 자리를 비우려고 수치 조건을 끈다.</summary>
    [Fact]
    public void PickedOptionsComeBeforeValues()
    {
        var plan = Plan(Mace);
        plan.Values[0].Enabled = true;
        PlanFitter.Fit(plan, QueryCost.GuestLimit);
        Assert.True(plan.Values[0].Enabled);
        Assert.Equal(["모든 근접 스킬 레벨 +3"], plan.Stats.Where(stat => stat.Enabled).Select(stat => stat.Text));

        plan.Stats.ForEach(stat => stat.Enabled = stat.Picked = true);
        PlanFitter.Fit(plan, QueryCost.GuestLimit);
        Assert.False(plan.Values[0].Enabled);
        Assert.Equal(3, plan.Stats.Count(stat => stat.Enabled));
        Assert.Equal(["초당 물리 피해 270 이상"], plan.LeftOutConditions);
    }

    /// <param name="others">옵션으로 찾은 무기들의 초당 물리 피해.</param>
    /// <param name="byDps">초당 물리 피해로 다시 찾은 무기의 값(엑잘티드).</param>
    [Theory]
    [InlineData(200, 50, 2, true)]
    [InlineData(200, 5, 2, false)]
    [InlineData(260, 50, 1, false)]
    public async Task SearchesByDpsOnlyWhenComparedWeaponsAreMuchWeaker(double others, double byDps, int searches, bool switched)
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));
        static string Row(string id, double pdps, double price) => $$$"""{"id":"{{{id}}}","listing":{"price":{"amount":{{{price}}},"currency":"exalted"},"fee":1,"account":{"name":"{{{id}}}"}},"item":{"typeLine":"망치","rarity":"Rare","extended":{"pdps":{{{pdps}}} } } }""";
        var handler = Routes()
            .OnBody(HttpMethod.Post, "search/", "pdps", """{"id":"D","result":["d1"],"total":1}""")
            .On(HttpMethod.Post, "search/", """{"id":"O","result":["o1"],"total":1}""")
            .On(HttpMethod.Get, "fetch/d1", $$"""{"result":[{{Row("d1", 280, byDps)}}]}""")
            .On(HttpMethod.Get, "fetch/o1", $$"""{"result":[{{Row("o1", others, 10)}}]}""");
        using var api = Api(handler);
        using var ninja = new NinjaPriceClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "type=Currency", """
            {"core":{"items":[],"rates":{"exalted":400,"chaos":15},"primary":"divine","secondary":"chaos"},"lines":[{"id":"exalted","primaryValue":0.0025}],"items":[{"id":"exalted","name":"Exalted Orb"}]}
            """), clock, periodicRefresh: false);
        ninja.Use("Standard");
        await ninja.RefreshAsync(CancellationToken.None);
        Assert.NotNull(ninja.ExaltedPerUnit("exalted"));
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot), ninja, clock);
        int Searches() => handler.Requests.Count(request => request.Method == HttpMethod.Post);

        var plan = await service.PlanAsync(Mace, Options);
        var result = await service.RunAsync(plan);
        Assert.Equal((searches, switched, switched), (Searches(), plan.SwitchedToDps, plan.Values[0].Enabled));
        Assert.Equal(switched ? byDps : 10, result.Listings[0].Amount);
        // 바꾸지 않았으면 옵션도 원래대로 켜져 있다. 바꿨으면 초당 피해에 든 옵션은 꺼져 있다.
        Assert.Equal(switched ? 1 : 3, plan.Stats.Count(stat => stat.Enabled));

        // 같은 아이템을 다시 복사하면 거래소에 묻지 않고 같은 답을 준다.
        var again = await service.PlanAsync(Mace, Options);
        Assert.Equal(result.Listings[0].Amount, (await service.GetInstantAsync(again)).Cached?.Listings[0].Amount);
        Assert.Equal((switched, searches), (again.SwitchedToDps, Searches()));

        // 사용자가 조건을 고르면 그대로 찾는다.
        var edited = await service.PlanAsync(Mace, Options);
        edited.Edited = true;
        edited.Stats[0].Enabled = false;
        await service.RunAsync(edited);
        Assert.False(edited.SwitchedToDps);
        Assert.Equal(searches + 1, Searches());
    }

    /// <summary>거래소는 팔린 매물도 며칠 동안 그대로 알려 준다. 그런 매물은 보여 주지 않는다.</summary>
    [Fact]
    public async Task SoldListingsAreLeftOut()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero));
        var site = new SoldSite();
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", site, new RateLimiter(NoLimits));
        var saved = new SavedResults(Path.Combine(cacheRoot, "saved"));
        ItemSearchService Start() => new(api, new TradeDataStore(api, cacheRoot), clock: clock, saved: saved);
        var query = new ItemSearchQuery(new SearchTarget(SearchTargetKind.ItemKind, "반지", "종류 전체", "accessory.ring"));
        var result = await Start().SearchAsync(query, "Standard");
        Assert.Equal(10, result.Listings.Count);

        // 방금 받은 매물은 다시 확인하지 않는다.
        var fetches = site.Fetches;
        Assert.Equal(0, await Start().RemoveGoneAsync(result));
        Assert.Equal(fetches, site.Fetches);

        // 이틀 뒤 프로그램을 다시 켰다. 앞의 둘과 둘째 쪽 전부가 팔렸다.
        clock.Advance(TimeSpan.FromDays(2));
        site.Sold.UnionWith(["i0", "i1", .. Enumerable.Range(10, 10).Select(number => $"i{number}")]);
        var service = Start();
        var old = await service.SearchAsync(query, "Standard");
        Assert.Equal(10, old.Listings.Count);
        Assert.Equal(2, await service.RemoveGoneAsync(old));
        Assert.Equal(["i2", "i3", "i4", "i5", "i6", "i7", "i8", "i9"], old.Listings.Select(listing => listing.Id));

        // 다음 쪽이 모두 팔렸으면 그다음 쪽까지 받는다.
        await service.LoadMoreAsync(old);
        Assert.Equal(["i20", "i21", "i22", "i23", "i24"], old.Listings.Skip(8).Select(listing => listing.Id));
        Assert.False(old.HasMore);
        Assert.Equal(13, (await Start().SearchAsync(query, "Standard")).Listings.Count);
    }

    private static readonly Dictionary<string, IReadOnlyList<RateLimitRule>> NoLimits = new() { ["data"] = [], ["search"] = [], ["fetch"] = [], ["exchange"] = [] };

    private static TradeApiClient Api(FakeHandler handler) => new(ServerInfo.Kakao, "test", handler, new RateLimiter(NoLimits));

    private static FakeHandler Routes() => new FakeHandler()
        .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean: true))
        .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean: true))
        .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean: true));

    /// <summary>매물 25개를 가진 거래소. 팔린 매물에는 gone을 붙여 답한다.</summary>
    private sealed class SoldSite : HttpMessageHandler
    {
        public HashSet<string> Sold { get; } = [];
        public int Fetches { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer(), Encoding.UTF8, "application/json") });

            string Answer()
            {
                if (url.Contains("data/"))
                {
                    return url.Contains("stats") ? TestData.StatsJson(korean: true) : url.Contains("items") ? TestData.ItemsJson(korean: true) : TestData.StaticJson(korean: true);
                }

                if (request.Method == HttpMethod.Post)
                {
                    return JsonSerializer.Serialize(new { id = "Q", result = Enumerable.Range(0, 25).Select(number => $"i{number}"), total = 25 });
                }

                Fetches++;
                var ids = url.Split("fetch/")[1].Split('?')[0].Split(',');
                return $$"""{"result":[{{string.Join(',', ids.Select(id => $$$"""{"id":"{{{id}}}","gone":{{{(Sold.Contains(id) ? "true" : "false")}}},"listing":{"fee":1,"price":{"amount":1,"currency":"divine"}},"item":{"typeLine":"반지"}}"""))}}]}""";
            }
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
