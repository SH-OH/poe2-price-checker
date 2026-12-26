using System.Net;
using System.Text.Json;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>거래소 검색: 이름 찾기, 요청 본문, 여러 거래소 결과 합치기와 정렬.</summary>
public sealed class ItemSearchTests : IDisposable
{
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private const string NinjaJson = """
        {"core":{"items":[{"id":"divine","name":"Divine Orb"}],"rates":{"exalted":340,"chaos":25},"primary":"divine"},
         "lines":[{"id":"exalted","primaryValue":0.00294},{"id":"chaos","primaryValue":0.04}],
         "items":[{"id":"exalted","name":"Exalted Orb"},{"id":"chaos","name":"Chaos Orb"}]}
        """;

    // 2026-12-26 카카오 거래소 응답 모양: 즉시 구입에는 fee가 있고, 직접 거래에는 접속 정보와 귓속말이 있다.
    private const string FetchJson = """
        {"result":[
          {"id":"r1","listing":{"indexed":"2026-12-20T10:00:00Z","price":{"type":"~b/o","amount":200,"currency":"divine"},"whisper":"@Seller 안녕하세요",
            "account":{"name":"seller#1","lastCharacterName":"Seller","online":{"league":"Standard","status":"afk"}}},
           "item":{"name":"헤드헌터","typeLine":"무거운 허리띠","rarity":"Unique","ilvl":80,"corrupted":true,"icon":"https://example.com/a.png",
             "implicitMods":[{"description":"[Charm|호신부] 슬롯 +1"}],"explicitMods":[{"description":"생명력 최대치 +51"},"[Strength|힘] +30"]}},
          {"id":"r2","listing":{"indexed":"2026-12-21T10:00:00Z","price":{"type":"~b/o","amount":274,"currency":"divine"},"fee":19593,"whisper":"@Shop hi",
            "account":{"name":"shop#2","online":null}},
           "item":{"name":"헤드헌터","typeLine":"무거운 허리띠","rarity":"Unique","ilvl":82}},
          null
        ]}
        """;

    private const string ExchangeJson = """
        {"id":"EX1","total":3,"result":{
          "a":{"id":"a","listing":{"indexed":"2026-12-20T10:00:00Z","account":{"name":"a","lastCharacterName":"A","online":{"league":"Standard"}},
            "whisper":"@A {0}을(를) {1}에 사고 싶습니다",
            "offers":[{"exchange":{"currency":"divine","amount":1,"whisper":"신성한 오브 {0}개"},"item":{"currency":"chaos","amount":20,"stock":90,"whisper":"카오스 오브 {0}개"}},
                      {"exchange":{"currency":"exalted","amount":130},"item":{"currency":"chaos","amount":10,"stock":90}}]}},
          "b":{"id":"b","listing":{"indexed":"2026-12-20T09:00:00Z","account":{"name":"b","online":{"league":"Standard"}},
            "offers":[{"exchange":{"currency":"exalted","amount":1},"item":{"currency":"chaos","amount":1,"stock":2}}]}},
          "c":{"id":"c","listing":{"account":{"name":"c"},
            "offers":[{"exchange":{"currency":"exalted","amount":5},"item":{"currency":"chaos","amount":50,"stock":3}}]}}
        }}
        """;

    private static FakeHandler Routes(bool korean = true) => new FakeHandler()
        .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean))
        .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean))
        .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean));

    private static SearchTarget Pick(string text) => new ItemSearchIndex(TestData.Catalog(korean: true)).Find(text)[0];

    [Fact]
    public void FindsItemsIgnoringSpacesAndWordOrder()
    {
        var index = new ItemSearchIndex(TestData.Catalog(korean: true), new Dictionary<string, string> { ["chaos"] = "Chaos Orb" });

        Assert.Equal(SearchTargetKind.Unique, index.Find("헤드헌")[0].Kind);
        Assert.Equal("사파이어 반지", index.Find("사파이어반지")[0].Value);
        Assert.Equal("무거운 허리띠", index.Find("허리띠 무거운")[0].Value);
        Assert.Equal("chaos", index.Find("카오스오브")[0].Value);
        Assert.Equal("chaos", index.Find("chaos orb")[0].Value);
        // "반지"는 베이스 이름보다 종류 전체가 먼저 온다.
        Assert.Equal("accessory.ring", index.Find("반지")[0].Value);
        Assert.Empty(index.Find("   "));
        Assert.Empty(index.Find("없는아이템"));
    }

    [Fact]
    public void UnpickedTextUsesExactMatchOrSearchesByText()
    {
        var index = new ItemSearchIndex(TestData.Catalog(korean: true));

        Assert.Equal(SearchTargetKind.Unique, index.Resolve("헤드 헌터").Kind);
        var term = index.Resolve(" 헤드 ");
        Assert.Equal(SearchTargetKind.Term, term.Kind);
        Assert.Equal("헤드", term.Value);
    }

    [Fact]
    public void FindsStatsWithTotalsFirst()
    {
        var stats = new ItemSearchIndex(TestData.Catalog(korean: true)).FindStats("생명력");
        Assert.Equal("pseudo.pseudo_total_life", stats[0].Id);
        Assert.Equal("explicit.stat_3299347043", stats[1].Id);
    }

    [Fact]
    public void GearQueryCoversInstantAndInPersonCheapestFirst()
    {
        var query = new ItemSearchQuery(Pick("반지"))
        {
            Rarity = "rare",
            Corrupted = false,
            MinLevel = 75,
            Stats = [new StatCondition("explicit.stat_3299347043", 80), new StatCondition("explicit.stat_2250533757", null)],
        };
        var body = query.BuildSearch();

        Assert.Equal("available", (string?)body["query"]!["status"]!["option"]);
        Assert.Equal("asc", (string?)body["sort"]!["price"]);
        var type = body["query"]!["filters"]!["type_filters"]!["filters"]!;
        Assert.Equal("accessory.ring", (string?)type["category"]!["option"]);
        Assert.Equal("rare", (string?)type["rarity"]!["option"]);
        Assert.Equal(75, (int?)type["ilvl"]!["min"]);
        Assert.Equal("false", (string?)body["query"]!["filters"]!["misc_filters"]!["filters"]!["corrupted"]!["option"]);
        var stats = body["query"]!["stats"]![0]!["filters"]!.AsArray();
        Assert.Equal(80, (double?)stats[0]!["value"]!["min"]);
        Assert.Null(stats[1]!["value"]);

        Assert.Equal("securable", (string?)(query with { Method = BuyMethod.Instant }).BuildSearch()["query"]!["status"]!["option"]);
        Assert.Equal("online", (string?)(query with { Method = BuyMethod.InPerson }).BuildSearch()["query"]!["status"]!["option"]);
        Assert.Equal("desc", (string?)(query with { Sort = SearchSort.Newest }).BuildSearch()["sort"]!["indexed"]);
    }

    [Fact]
    public void ConditionsThatDoNotApplyAreLeftOut()
    {
        var unique = new ItemSearchQuery(Pick("헤드헌터")) { Rarity = "rare" }.BuildSearch();
        Assert.Equal("헤드헌터", (string?)unique["query"]!["name"]);
        Assert.Null(unique["query"]!["type"]);
        Assert.Null(unique["query"]!["filters"]);

        var gem = new ItemSearchQuery(new SearchTarget(SearchTargetKind.BaseType, "불꽃", "젬", "불꽃", "gem"))
        {
            MinLevel = 20,
            Rarity = "rare",
            Stats = [new StatCondition("explicit.stat_3299347043", 1)],
        }.BuildSearch();
        Assert.Equal(20, (int?)gem["query"]!["filters"]!["misc_filters"]!["filters"]!["gem_level"]!["min"]);
        Assert.Null(gem["query"]!["filters"]!["type_filters"]);
        Assert.Empty(gem["query"]!["stats"]![0]!["filters"]!.AsArray());
    }

    [Fact]
    public async Task ReadsInstantAndInPersonListings()
    {
        var handler = Routes()
            .On(HttpMethod.Post, "search/", """{"id":"Q1","result":["r1","r2","r3"],"total":844}""")
            .On(HttpMethod.Get, "fetch/", FetchJson);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler);
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));

        var result = await service.SearchAsync(new ItemSearchQuery(Pick("헤드헌터")), "Standard");

        Assert.Equal(844, result.Total);
        Assert.False(result.HasMore);
        Assert.Equal("https://poe.kakaogames.com/trade2/search/poe2/Standard/Q1", result.SearchPage!.ToString());
        Assert.Null(result.ExchangePage);
        Assert.Equal(2, result.Listings.Count);

        var meet = result.Listings[0];
        Assert.Equal(MarketVenue.InPerson, meet.Venue);
        Assert.Equal("신성한 오브", meet.CurrencyName);
        Assert.Equal("@Seller 안녕하세요", meet.Whisper);
        Assert.True(meet.IsAfk);
        Assert.True(meet.Corrupted);
        Assert.Equal("무거운 허리띠", meet.TypeLine);
        Assert.Equal([new ListedMod("implicit", "호신부 슬롯 +1"), new ListedMod("explicit", "생명력 최대치 +51"), new ListedMod("explicit", "힘 +30")], meet.Mods);

        var instant = result.Listings[1];
        Assert.Equal(MarketVenue.Instant, instant.Venue);
        Assert.Equal(19593, instant.GoldFee);
        Assert.Null(instant.Whisper);
        Assert.DoesNotContain(handler.Requests, request => request.Url.Contains("exchange/"));
    }

    [Fact]
    public async Task LoadsTenMoreAtATimeAndKeepsPlaceAfterFailure()
    {
        var ids = string.Join(",", Enumerable.Range(1, 15).Select(number => $"\"r{number}\""));
        var working = false;
        var handler = Routes().On(HttpMethod.Post, "search/", $$"""{"id":"Q1","result":[{{ids}}],"total":15}""")
            .On(HttpMethod.Get, "fetch/r1,", FetchJson)
            .On(HttpMethod.Get, "fetch/r11,", FetchJson, HttpStatusCode.OK, response =>
            {
                if (!working)
                {
                    response.StatusCode = HttpStatusCode.InternalServerError;
                }
            });
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, FastLimiter());
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));
        var result = await service.SearchAsync(new ItemSearchQuery(Pick("헤드헌터")), "Standard");
        Assert.True(result.HasMore);

        await Assert.ThrowsAsync<TradeApiException>(() => service.LoadMoreAsync(result));
        Assert.True(result.HasMore);
        Assert.Equal(2, result.Listings.Count);

        working = true;
        await service.LoadMoreAsync(result);
        Assert.False(result.HasMore);
        Assert.Equal(4, result.Listings.Count);
        Assert.Contains("fetch/r11,r12,r13,r14,r15?", handler.Requests[^1].Url);
    }

    [Fact]
    public async Task CurrencyCombinesMarketsSortedByUnitPrice()
    {
        using var ninja = new NinjaPriceClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "type=Currency", NinjaJson), periodicRefresh: false);
        ninja.Use("Standard");
        await ninja.RefreshAsync(CancellationToken.None);
        var handler = Routes().On(HttpMethod.Post, "exchange/", ExchangeJson);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler);
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot), ninja);
        var chaos = Pick("카오스 오브");

        var result = await service.SearchAsync(new ItemSearchQuery(chaos), "Standard");

        // 1엑잘 < 13엑잘(130/10) < 13.6엑잘(시세표 0.04디바인) < 17엑잘(1디바인/20). 한 묶음도 못 채우는 매물은 뺀다.
        Assert.Equal([1, 13, 13.6, 17], result.Listings.Select(listing => Math.Round(listing.ExaltedValue!.Value, 3)));
        Assert.Equal([MarketVenue.Bulk, MarketVenue.Bulk, MarketVenue.InGameExchange, MarketVenue.Bulk], result.Listings.Select(listing => listing.Venue));
        Assert.Equal("@A 카오스 오브 20개을(를) 신성한 오브 1개에 사고 싶습니다", result.Listings[3].Whisper);
        Assert.Contains("\"want\":[\"chaos\"]", handler.Requests.Single(request => request.Method == HttpMethod.Post).Body);
        Assert.DoesNotContain("\"have\":[\"exalted\",\"divine\",\"chaos\"]", handler.Requests[^1].Body);

        // 필요한 개수를 채우지 못하는 매물은 뺀다.
        var many = await service.SearchAsync(new ItemSearchQuery(chaos) { Quantity = 50 }, "Standard");
        Assert.DoesNotContain(many.Listings, listing => listing.Seller == "b");
    }

    [Fact]
    public async Task ExchangeItemsAlsoSoldInShopsKeepWorkingWhenOneMarketFails()
    {
        var handler = Routes()
            .On(HttpMethod.Post, "search/", """{"id":"Q1","result":["r1"],"total":5}""")
            .On(HttpMethod.Get, "fetch/", FetchJson);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler);
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));
        var target = new SearchTarget(SearchTargetKind.Exchange, "경로석 (15등급)", "화폐 거래소", "waystone-15", AlsoInItemSearch: true);

        // 화폐 거래소 주소는 404로 답한다.
        var result = await service.SearchAsync(new ItemSearchQuery(target), "Standard");
        Assert.NotEmpty(result.Listings);
        Assert.Contains("화폐 거래소", result.Warning);
        var search = handler.Requests.Single(request => request.Url.Contains("search/"));
        using var body = JsonDocument.Parse(search.Body!);
        Assert.Equal("securable", body.RootElement.GetProperty("query").GetProperty("status").GetProperty("option").GetString());
        Assert.Equal("경로석 (15등급)", body.RootElement.GetProperty("query").GetProperty("type").GetString());

        // 직접 거래만 볼 때는 화폐 거래소만 쓰고, 그것이 실패하면 오류를 알린다.
        await Assert.ThrowsAsync<TradeApiException>(() => service.SearchAsync(new ItemSearchQuery(target) { Method = BuyMethod.InPerson }, "Standard"));
    }

    [Fact]
    public async Task ShortRateLimitIsWaitedOutAndLongOneIsReported()
    {
        var seconds = 0;
        var calls = 0;
        var handler = Routes().On(HttpMethod.Post, "search/", """{"id":"Q1","result":[],"total":0}""", HttpStatusCode.OK, response =>
        {
            if (calls++ == 0)
            {
                response.StatusCode = HttpStatusCode.TooManyRequests;
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            }
        });
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, FastLimiter());
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));
        var query = new ItemSearchQuery(Pick("헤드헌터"));

        Assert.Empty((await service.SearchAsync(query, "Standard")).Listings);
        Assert.Equal(2, calls);

        calls = 0;
        seconds = 60;
        await Assert.ThrowsAsync<RateLimitedException>(() => service.SearchAsync(query, "Standard"));
        Assert.Equal(1, calls);
    }

    private static RateLimiter FastLimiter() => new(new Dictionary<string, IReadOnlyList<RateLimitRule>>
    {
        ["data"] = [], ["search"] = [], ["fetch"] = [], ["exchange"] = [],
    });

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }
}
