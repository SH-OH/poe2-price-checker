using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public void KeepsStatsWithTheExactNameTogether()
    {
        var stats = new ItemSearchIndex(TestData.Catalog(korean: true)).FindStats("정신력");
        Assert.Equal(["explicit.stat_3981240776", "implicit.stat_3981240776", "explicit.stat_1416406066"], stats.Select(stat => stat.Id));
    }

    [Fact]
    public void GearQueryCoversInstantAndInPersonCheapestFirst()
    {
        var query = new ItemSearchQuery(Pick("반지"))
        {
            Rarity = "rare",
            Corrupted = false,
            MinLevel = 75,
            StatGroups = [new StatGroup(StatGroupKind.And, [new StatCondition("explicit.stat_3299347043", 80), new StatCondition("explicit.stat_2250533757", null)])],
        };
        var body = query.BuildSearch();

        Assert.Equal("available", (string?)body["query"]!["status"]!["option"]);
        Assert.Equal("asc", (string?)body["sort"]!["price"]);
        var type = body["query"]!["filters"]!["type_filters"]!["filters"]!;
        Assert.Equal("accessory.ring", (string?)type["category"]!["option"]);
        Assert.Equal("rare", (string?)type["rarity"]!["option"]);
        Assert.Equal(75, (double?)type["ilvl"]!["min"]);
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
            StatGroups = [new StatGroup(StatGroupKind.And, [new StatCondition("explicit.stat_3299347043", 1)])],
        }.BuildSearch();
        Assert.Equal(20, (double?)gem["query"]!["filters"]!["misc_filters"]!["filters"]!["gem_level"]!["min"]);
        Assert.Null(gem["query"]!["filters"]!["type_filters"]);
        Assert.Empty(gem["query"]!["stats"]![0]!["filters"]!.AsArray());
    }

    private static TradeFilterValue Filter(string id, double? min = null, double? max = null, string? option = null, string? text = null) =>
        new(TradeFilters.All.Single(filter => filter.Id == id)) { Min = min, Max = max, Option = option, Text = text };

    [Fact]
    public void FiltersGoIntoTheirTradeSiteGroups()
    {
        var body = new ItemSearchQuery(new SearchTarget(SearchTargetKind.ItemKind, "석궁", "종류 전체", "weapon.crossbow"))
        {
            MaxLevel = 80,
            Filters =
            [
                Filter("pdps", min: 300), Filter("lvl", max: 65), Filter("price", 1, 5, "divine"), Filter("indexed", option: "1day"),
                Filter("account", text: " 이름#1234 "), Filter("quality", min: 10), Filter("mirrored", option: "false"),
                // 석궁에는 뜻이 없거나 비어 있는 필터는 보내지 않는다.
                Filter("ar", min: 100), Filter("map_tier", min: 15), Filter("dps"), Filter("account", text: " "),
            ],
        }.BuildSearch()["query"]!["filters"]!;

        Assert.Equal("""{"min":300}""", body["equipment_filters"]!["filters"]!["pdps"]!.ToJsonString());
        Assert.Single(body["equipment_filters"]!["filters"]!.AsObject());
        Assert.Equal("""{"max":65}""", body["req_filters"]!["filters"]!["lvl"]!.ToJsonString());
        Assert.Equal("""{"min":1,"max":5,"option":"divine"}""", body["trade_filters"]!["filters"]!["price"]!.ToJsonString());
        Assert.Equal("1day", (string?)body["trade_filters"]!["filters"]!["indexed"]!["option"]);
        Assert.Equal("이름#1234", (string?)body["trade_filters"]!["filters"]!["account"]!["input"]);
        Assert.Equal(10, (double?)body["type_filters"]!["filters"]!["quality"]!["min"]);
        Assert.Equal("""{"max":80}""", body["type_filters"]!["filters"]!["ilvl"]!.ToJsonString());
        Assert.Equal("false", (string?)body["misc_filters"]!["filters"]!["mirrored"]!["option"]);
        Assert.Null(body["map_filters"]);
    }

    [Fact]
    public void StatGroupsKeepTheirKindAndRange()
    {
        var life = new StatCondition("explicit.stat_3299347043", 80, 120);
        var fire = new StatCondition("explicit.stat_3372524247", null);
        var groups = new ItemSearchQuery(Pick("반지"))
        {
            StatGroups = [new(StatGroupKind.And, []), new(StatGroupKind.Count, [life, fire], 2), new(StatGroupKind.Count, [life]), new(StatGroupKind.Not, [fire]), new(StatGroupKind.If, [life])],
        }.BuildSearch()["query"]!["stats"]!.AsArray();

        Assert.Equal(["count", "count", "not", "if"], groups.Select(group => (string?)group!["type"]));
        Assert.Equal("""{"min":80,"max":120}""", groups[0]!["filters"]![0]!["value"]!.ToJsonString());
        Assert.Equal("""{"min":2}""", groups[0]!["value"]!.ToJsonString());
        Assert.Equal("""{"min":1}""", groups[1]!["value"]!.ToJsonString());
        Assert.Null(groups[2]!["value"]);
    }

    [Fact]
    public void CategoryNarrowsOnlyUnnamedSearches()
    {
        var any = new ItemSearchQuery(SearchTarget.Anything) { Category = "armour.boots", Filters = [Filter("ev", min: 200), Filter("dps", min: 1)] }.BuildSearch()["query"]!;
        Assert.Null(any["term"]);
        Assert.Equal("armour.boots", (string?)any["filters"]!["type_filters"]!["filters"]!["category"]!["option"]);
        Assert.Single(any["filters"]!["equipment_filters"]!["filters"]!.AsObject());

        var unique = new ItemSearchQuery(Pick("헤드헌터")) { Category = "armour.boots" }.BuildSearch()["query"]!;
        Assert.Null(unique["filters"]);
        Assert.Equal("accessory", Pick("헤드헌터").Category);
    }

    [Fact]
    public void FiltersShowOnlyWhereTheyApply()
    {
        TradeFilter Get(string id) => TradeFilters.All.Single(filter => filter.Id == id);
        Assert.True(Get("dps").Applies("weapon.bow"));
        Assert.True(Get("dps").Applies("weapon"));
        Assert.True(Get("dps").Applies(null));
        Assert.False(Get("dps").Applies("armour.helmet"));
        // 무기 전체에는 석궁이 들어 있으므로 재장전 시간도 보인다.
        Assert.True(Get("reload_time").Applies("weapon"));
        Assert.False(Get("reload_time").Applies("weapon.bow"));
        Assert.True(Get("price").Applies("gem.activegem"));
        Assert.False(Get("map_tier").Applies("map.barya"));
        // 이름이 비슷하게 시작하는 다른 분류(예: gem과 gemx)를 섞지 않는다.
        Assert.False(Get("gem_sockets").Applies("gemx"));
        Assert.Equal("가격 1~5 (신성한 오브)", Filter("price", 1, 5, "divine").Summary);
        Assert.Equal("올린 때 1일 안", Filter("indexed", option: "1day").Summary);
        Assert.Equal("초당 물리 피해 300 이상", Filter("pdps", min: 300).Summary);
        Assert.Equal("빈 소켓(교체 가능 포함) 2 이상", Filter("rune_sockets", min: 2).Summary);
    }

    /// <summary>필터 안의 타락 칸은 위쪽 칸과 같은 값을 쓰므로, 고르는 값도 그 칸과 같아야 한다.</summary>
    [Fact]
    public void CorruptedFilterMatchesTheOneAboveTheFilters()
    {
        Assert.Equal([null, "false", "true"], TradeFilters.Corrupted.Options.Select(option => option.Id));
        Assert.Equal("타락만", Filter("corrupted", option: "true").Summary);
        Assert.Equal("타락 안 됨", Filter("corrupted", option: "false").Summary);
        Assert.Equal("두 번 타락 예", Filter("twice_corrupted", option: "true").Summary);
        foreach (var category in new[] { "accessory.ring", "weapon.bow", "jewel", "flask", "map.waystone", "gem.activegem", null })
        {
            Assert.True(TradeFilters.Corrupted.Applies(category));
        }

        Assert.False(TradeFilters.Corrupted.Applies("currency"));
    }

    [Fact]
    public async Task ReadsOfflineUnpricedAndHintListings()
    {
        // 2026-12-26 카카오 거래소: 접속하지 않은 판매자는 online이 false로 오고, 가격 없는 매물은 price가 없다.
        const string json = """
            {"result":[
              {"id":"a","listing":{"price":{"type":"~price","amount":1,"currency":"divine"},"account":{"name":"a#1","online":false}},"item":{"typeLine":"허리띠"}},
              {"id":"b","listing":{"price":null,"account":{"name":"b#1","online":{"league":"Standard"}},"whisper":"@b hi"},"item":{"typeLine":"허리띠"}},
              {"id":"c","listing":{"price":{"type":"~info","amount":1,"currency":"divine"},"account":{"name":"c#1","online":{"league":"Standard"}}},
               "item":{"typeLine":"석궁","rarity":"Rare",
                 "properties":[{"name":"[Crossbow|석궁]","values":[],"type":109},{"name":"[Physical|물리] 피해","values":[["181-421",1]],"type":9},{"name":"{0}초 동안 {1} 회복","values":[["3",0],["50",0]]}],
                 "requirements":[{"name":"레벨","values":[["65",0]]},{"name":"[Strength|힘]","values":[["83",1]]}],
                 "sockets":[{"group":0},{"group":1}],"extended":{"dps":436.8,"pdps":421.4,"edps":15.4}}}
            ]}
            """;
        var handler = Routes().On(HttpMethod.Post, "search/", """{"id":"Q1","result":["a","b","c"],"total":3}""").On(HttpMethod.Get, "fetch/", json);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler);
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));

        var found = (await service.SearchAsync(new ItemSearchQuery(Pick("반지")) { Method = BuyMethod.IncludeOffline }, "Standard")).Listings;

        Assert.Equal("any", JsonDocument.Parse(handler.Requests.Single(request => request.Method == HttpMethod.Post).Body!).RootElement.GetProperty("query").GetProperty("status").GetProperty("option").GetString());
        Assert.Equal([true, false, false], found.Select(listing => listing.IsOffline));
        Assert.All(found, listing => Assert.Equal(MarketVenue.InPerson, listing.Venue));
        Assert.Equal([true, false, true], found.Select(listing => listing.HasPrice));
        Assert.Equal("@b hi", found[1].Whisper);
        Assert.True(found[2].IsPriceHint);
        Assert.Equal("물리 피해 181-421 · 3초 동안 50 회복 · 초당 피해 436.8 (물리 421.4, 원소 15.4) · 요구치: 레벨 65, 힘 83", found[2].Properties);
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
        Assert.StartsWith("https://poe.kakaogames.com/trade2/search/poe2/Standard?q=", result.SearchPage!.AbsoluteUri);
        Assert.True(JsonNode.DeepEquals(result.Query.BuildSearch(), TestData.SearchIn(result.SearchPage)));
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

        // 웹에서 사는 즉시 구입 매물만 그 매물 하나를 찾는 페이지가 있다.
        Assert.Null(service.ListingPage(meet, "Standard"));
        var one = TestData.SearchIn(service.ListingPage(instant, "Standard")!)!;
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""
                {"status":{"option":"securable"},"name":"헤드헌터","type":"무거운 허리띠","stats":[{"type":"and","filters":[]}],
                 "filters":{"trade_filters":{"filters":{"account":{"input":"shop#2"},"price":{"option":"divine","min":274,"max":274}}},
                            "type_filters":{"filters":{"ilvl":{"min":82,"max":82}}}}}
                """),
            one["query"]));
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
    public async Task CurrencyShowsAverageWhenBulkListingsNeedLogin()
    {
        using var ninja = new NinjaPriceClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "type=Currency", NinjaJson), periodicRefresh: false);
        ninja.Use("Standard");
        var handler = Routes().On(HttpMethod.Post, "exchange/", LoginJson, HttpStatusCode.Unauthorized);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler);
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot), ninja);
        var query = new ItemSearchQuery(Pick("카오스 오브"));

        var result = await service.SearchAsync(query, "Standard");

        Assert.Equal(MarketVenue.InGameExchange, Assert.Single(result.Listings).Venue);
        Assert.Contains("로그인", result.Warning);

        // 다시 열리면 매물이 바로 보이게, 이 결과는 기억하지 않는다.
        await service.SearchAsync(query, "Standard");
        Assert.Equal(2, handler.Requests.Count(request => request.Method == HttpMethod.Post));

        // 시세표도 없으면 오류로 알린다.
        var alone = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));
        await Assert.ThrowsAsync<LoginRequiredException>(() => alone.SearchAsync(query, "Standard"));
    }

    private const string LoginJson = """{"error":{"code":8,"message":"Unauthorized"}}""";

    [Fact]
    public async Task ExchangeItemsAlsoSoldInShopsKeepWorkingWhenOneMarketFails()
    {
        var handler = Routes()
            .On(HttpMethod.Post, "search/", """{"id":"Q1","result":["r1"],"total":5}""")
            .On(HttpMethod.Get, "fetch/", FetchJson);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler);
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));
        var target = new SearchTarget(SearchTargetKind.Exchange, "경로석 (15등급)", "묶음 판매", "waystone-15", AlsoInItemSearch: true);

        // 화폐 거래소 주소는 404로 답한다.
        var result = await service.SearchAsync(new ItemSearchQuery(target), "Standard");
        Assert.NotEmpty(result.Listings);
        Assert.Contains("묶음 판매", result.Warning);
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
        seconds = 1800;
        query = query with { Sort = SearchSort.Newest, Method = BuyMethod.IncludeOffline };
        await Assert.ThrowsAsync<RateLimitedException>(() => service.SearchAsync(query, "Standard"));
        Assert.Equal(1, calls);
    }

    private const string ThreeBelts = """
        {"result":[
          {"id":"a","listing":{"indexed":"2026-12-20T10:00:00Z","price":{"type":"~b/o","amount":1,"currency":"exalted"},"fee":10,"account":{"name":"a","online":null}},
           "item":{"typeLine":"허리띠","rarity":"Rare","ilvl":80,"corrupted":true}},
          {"id":"b","listing":{"indexed":"2026-12-22T10:00:00Z","price":{"type":"~b/o","amount":2,"currency":"chaos"},"account":{"name":"b","online":{"league":"Standard"}}},
           "item":{"typeLine":"허리띠","rarity":"Magic","ilvl":60}},
          {"id":"c","listing":{"indexed":"2026-12-21T10:00:00Z","price":{"type":"~b/o","amount":1,"currency":"divine"},"fee":10,"account":{"name":"c","online":null}},
           "item":{"typeLine":"허리띠","rarity":"Rare","ilvl":82}}
        ]}
        """;

    private async Task<NinjaPriceClient> RatesAsync(TimeProvider clock)
    {
        var ninja = new NinjaPriceClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "type=Currency", NinjaJson), clock, periodicRefresh: false);
        ninja.Use("Standard");
        await ninja.RefreshAsync(CancellationToken.None);
        return ninja;
    }

    /// <summary>찾은 매물을 모두 받았으면 정렬하거나 좁히는 데 거래소를 다시 쓰지 않는다.</summary>
    [Fact]
    public async Task SortingAndNarrowingReuseCompleteResults()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero));
        using var ninja = await RatesAsync(clock);
        var handler = Routes().On(HttpMethod.Post, "search/", """{"id":"Q1","result":["a","b","c"],"total":3}""").On(HttpMethod.Get, "fetch/", ThreeBelts);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, FastLimiter(), clock);
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot), ninja, clock: clock);
        var query = new ItemSearchQuery(Pick("반지"));
        int Searches() => handler.Requests.Count(request => request.Method == HttpMethod.Post);
        async Task<string> Sellers(ItemSearchQuery wanted) => string.Concat((await service.SearchAsync(wanted, "Standard")).Listings.Select(listing => listing.Seller));

        Assert.False(service.CanReuse(query, "Standard"));
        Assert.Equal("abc", await Sellers(query));
        Assert.Equal("abc", await Sellers(query));
        Assert.Equal("cba", await Sellers(query with { Sort = SearchSort.PriceDescending }));
        Assert.Equal("bca", await Sellers(query with { Sort = SearchSort.Newest }));
        Assert.Equal("ac", await Sellers(query with { Method = BuyMethod.Instant }));
        Assert.Equal("b", await Sellers(query with { Method = BuyMethod.InPerson }));
        Assert.Equal("c", await Sellers(query with { Rarity = "rare", Corrupted = false }));
        Assert.Equal("ab", await Sellers(query with { MaxLevel = 80 }));
        Assert.Equal("ac", await Sellers(query with { MinLevel = 80 }));
        // 좁힌 결과를 다시 정렬해도 된다.
        Assert.Equal("ca", await Sellers(query with { MinLevel = 80, Sort = SearchSort.PriceDescending }));
        Assert.Equal(1, Searches());
        var narrowed = await service.SearchAsync(query with { MinLevel = 80, Sort = SearchSort.PriceDescending }, "Standard");
        Assert.Equal((2, true, clock.GetUtcNow()), (narrowed.Total, narrowed.SortedHere, narrowed.FoundAt));
        // 웹 거래소는 처음 찾은 넓은 조건이 아니라 지금 조건과 정렬로 연다.
        Assert.True(JsonNode.DeepEquals(narrowed.Query.BuildSearch(), TestData.SearchIn(narrowed.SearchPage!)));

        // 매물만 보고 알 수 없는 조건, 다른 리그는 새로 찾는다.
        await Sellers(query with { Method = BuyMethod.IncludeOffline });
        await Sellers(query with { StatGroups = [new StatGroup(StatGroupKind.And, [new StatCondition("explicit.stat_3299347043", 50)])] });
        await service.SearchAsync(query, "Hardcore");
        Assert.Equal(4, Searches());

        // 새로 찾아 달라고 하면 새로 찾는다. 다만 연달아 눌러도 10초에 한 번이다.
        await service.SearchAsync(query, "Standard", refresh: true);
        Assert.Equal(4, Searches());
        clock.Advance(TimeSpan.FromSeconds(11));
        await service.SearchAsync(query, "Standard", refresh: true);
        Assert.Equal(5, Searches());

        // 5분이 지나면 똑같은 검색만 받아 둔 매물을 쓰고, 조건을 바꾼 검색은 새로 찾는다.
        clock.Advance(TimeSpan.FromMinutes(5));
        await Sellers(query with { Sort = SearchSort.Newest });
        Assert.Equal(5, Searches());
        await Sellers(query with { MinLevel = 81 });
        Assert.Equal(6, Searches());
    }

    /// <summary>찾은 매물은 새로 찾아 달라고 할 때까지 남는다. 프로그램을 껐다 켜도(새 ItemSearchService) 그대로다.</summary>
    [Fact]
    public async Task ResultsStayUntilSearchedAgain()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero));
        var foundAt = clock.GetUtcNow();
        using var ninja = await RatesAsync(clock);
        var handler = Routes().On(HttpMethod.Post, "search/", """{"id":"Q1","result":["a","b","c"],"total":3}""").On(HttpMethod.Get, "fetch/", ThreeBelts);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, FastLimiter(), clock);
        var folder = Path.Combine(cacheRoot, "saved");
        ItemSearchService Start() => new(api, new TradeDataStore(api, cacheRoot), ninja, clock: clock, saved: new SavedResults(folder));
        int Searches() => handler.Requests.Count(request => request.Method == HttpMethod.Post);
        var query = new ItemSearchQuery(Pick("반지")) { StatGroups = [new StatGroup(StatGroupKind.And, [new StatCondition("explicit.stat_3299347043", 50)])] };

        var first = await Start().SearchAsync(query, "Standard");
        clock.Advance(TimeSpan.FromDays(3));
        var service = Start();
        Assert.True(service.CanReuse(query, "Standard"));
        Assert.False(service.CanReuse(query, "Standard", fresh: true));
        var again = await service.SearchAsync(query, "Standard");
        Assert.Equal((1, foundAt, 3, first.SearchPage), (Searches(), again.FoundAt, again.Total, again.SearchPage));
        Assert.Equivalent(first.Listings, again.Listings, strict: true);

        // 리그가 다르거나 조건이 바뀌면 남은 매물을 쓰지 않는다.
        Assert.False(service.CanReuse(query, "Hardcore"));
        Assert.False(service.CanReuse(query with { MinLevel = 80 }, "Standard"));

        // 새로 찾으면 새 매물로 바뀌어 남는다.
        await service.SearchAsync(query, "Standard", refresh: true);
        Assert.Equal((2, clock.GetUtcNow()), (Searches(), (await Start().SearchAsync(query, "Standard")).FoundAt));

        // 파일이 망가졌으면 새로 찾는다.
        File.WriteAllText(Assert.Single(Directory.GetFiles(folder)), "{");
        Assert.False(Start().CanReuse(query, "Standard"));
    }

    /// <summary>"10개 더 보기"로 받은 매물도 남고, 껐다 켠 뒤에도 이어서 더 볼 수 있다.</summary>
    [Fact]
    public async Task MoreListingsAreSavedToo()
    {
        var ids = Enumerable.Range(0, 25).Select(number => $"id{number}").ToArray();
        var handler = Routes().On(HttpMethod.Post, "search/", $$"""{"id":"Q1","result":[{{string.Join(',', ids.Select(id => $"\"{id}\""))}}],"total":25}""");
        for (var page = 0; page < 3; page++)
        {
            var rows = ids.Skip(page * 10).Take(10).Select(id => $$$"""{"id":"{{{id}}}","listing":{"account":{"name":"{{{id}}}"},"fee":1,"price":{"amount":1,"currency":"divine"}},"item":{"typeLine":"반지"}}""");
            handler.On(HttpMethod.Get, $"fetch/id{page * 10},", $$"""{"result":[{{string.Join(',', rows)}}]}""");
        }

        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, FastLimiter());
        var folder = Path.Combine(cacheRoot, "saved");
        ItemSearchService Start() => new(api, new TradeDataStore(api, cacheRoot), saved: new SavedResults(folder));
        var query = new ItemSearchQuery(Pick("반지"));

        var first = Start();
        await first.LoadMoreAsync(await first.SearchAsync(query, "Standard"));
        var second = Start();
        var again = await second.SearchAsync(query, "Standard");
        Assert.Equal((20, true), (again.Listings.Count, again.HasMore));
        await second.LoadMoreAsync(again);
        Assert.Equal((ids.Length, false), (again.Listings.Count, again.HasMore));
        Assert.Equal(ids, (await Start().SearchAsync(query, "Standard")).Listings.Select(listing => listing.Seller));
        Assert.Equal(1, handler.Requests.Count(request => request.Method == HttpMethod.Post));
    }

    /// <summary>새로 찾았더니 매물이 없으면 예전 매물을 다시 보여 주지 않는다. 그리고 오래된 것부터 지워 50개만 남긴다.</summary>
    [Fact]
    public void SavedResultsStayTidy()
    {
        var folder = Path.Combine(cacheRoot, "saved");
        var saved = new SavedResults(folder);
        var query = new ItemSearchQuery(Pick("반지"));
        ItemSearchResult Result(params MarketListing[] listings)
        {
            var result = new ItemSearchResult(query, DateTimeOffset.UtcNow);
            result.Show(listings);
            return result;
        }

        var listing = new MarketListing(MarketVenue.Instant, 1, "divine", "a", 0);
        saved.Save("a", Result(listing));
        Assert.NotNull(saved.Load("a", query));
        saved.Save("a", Result());
        Assert.Null(saved.Load("a", query));

        for (var number = 0; number < SavedResults.Max; number++)
        {
            saved.Save($"{number}", Result(listing));
        }

        foreach (var file in Directory.GetFiles(folder))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));
        }

        Assert.NotNull(saved.Load("0", query));
        saved.Save("new", Result(listing));
        saved.Save("newer", Result(listing));
        Assert.Equal(SavedResults.Max, Directory.GetFiles(folder).Length);
        Assert.NotNull(saved.Load("0", query));
        Assert.NotNull(saved.Load("new", query));
    }

    /// <summary>싼 것 몇 개만 받은 결과를 비싼 순으로 뒤집으면 틀린 답이 된다. 이때는 새로 찾는다.</summary>
    [Fact]
    public async Task PartialResultsAreNotResorted()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero));
        using var ninja = await RatesAsync(clock);
        var handler = Routes().On(HttpMethod.Post, "search/", """{"id":"Q1","result":["a","b","c"],"total":4}""").On(HttpMethod.Get, "fetch/", ThreeBelts);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, FastLimiter(), clock);
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot), ninja, clock: clock);
        var query = new ItemSearchQuery(Pick("반지"));

        await service.SearchAsync(query, "Standard");
        Assert.True(service.CanReuse(query, "Standard"));
        Assert.False(service.CanReuse(query with { Sort = SearchSort.PriceDescending }, "Standard"));
        Assert.False(service.CanReuse(query with { Corrupted = true }, "Standard"));

        // 화폐를 견줄 환율이 없으면 다시 정렬하지 않는다.
        var blind = new ItemSearchService(api, new TradeDataStore(api, cacheRoot), clock: clock);
        await blind.SearchAsync(query, "Standard");
        Assert.False(blind.CanReuse(query with { Sort = SearchSort.PriceDescending }, "Standard"));
    }

    [Fact]
    public async Task ReferencePricesComeFromTheTableWithoutTradeRequests()
    {
        using var ninja = await RatesAsync(TimeProvider.System);
        var handler = Routes();
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler);
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot), ninja);

        var chaos = await service.GetReferenceAsync(Pick("카오스 오브"));
        Assert.Equal((13.6, "엑잘티드 오브"), (Math.Round(chaos!.Reference!.Value, 3), chaos.ReferenceCurrencyName));
        Assert.Null(await service.GetReferenceAsync(Pick("헤드헌터")));
        Assert.Null(await service.GetReferenceAsync(Pick("반지")));
        Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Post);

        Assert.True(new ItemSearchQuery(Pick("헤드헌터")) { Sort = SearchSort.Newest }.IsPlain);
        Assert.False(new ItemSearchQuery(Pick("헤드헌터")) { Corrupted = true }.IsPlain);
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
