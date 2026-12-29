using System.Net;
using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

public sealed class TradeApiTests : IDisposable
{
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private const string SearchJson = """{"id":"AbC123","complexity":3,"result":["r1","r2"],"total":57}""";

    private const string FetchJson = """
        {"result":[
          {"id":"r1","listing":{"indexed":"2026-12-20T10:00:00Z","account":{"name":"seller#1234","lastCharacterName":"Seller","online":{"league":"Standard"}},"price":{"type":"~price","amount":3,"currency":"exalted"}},"item":{"name":"Storm Loop"}},
          {"id":"r2","listing":{"indexed":"2026-12-19T10:00:00Z","account":{"name":"other#9","online":null},"price":{"type":"~price","amount":1,"currency":"divine"}},"item":{}},
          null
        ]}
        """;

    private const string ExchangeJson = """
        {"id":"Xyz","total":2,"result":{
          "a1":{"id":"a1","listing":{"indexed":"2026-12-20T10:00:00Z","account":{"name":"a","lastCharacterName":"A","online":{"status":"afk"}},
            "offers":[{"exchange":{"currency":"exalted","amount":150},"item":{"currency":"divine","amount":1,"stock":4}}]}},
          "a2":{"id":"a2","listing":{"indexed":"2026-12-20T09:00:00Z","account":{"name":"b"},
            "offers":[{"exchange":{"currency":"chaos","amount":30},"item":{"currency":"divine","amount":1,"stock":1}}]}}
        }}
        """;

    private FakeHandler DataRoutes(bool korean) => new FakeHandler()
        .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean))
        .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean))
        .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean));

    [Fact]
    public async Task SearchesThenFetchesListingsOnKakao()
    {
        var handler = DataRoutes(korean: true)
            .On(HttpMethod.Post, "search/", SearchJson)
            .On(HttpMethod.Get, "fetch/", FetchJson);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test-agent", handler);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));

        var plan = await service.PlanAsync(TestData.KoreanRareRing, new PriceCheckOptions("Standard"));
        var result = await service.RunAsync(plan);

        Assert.Equal(57, result.Total);
        Assert.Equal(2, result.Listings.Count);
        Assert.Equal("엑잘티드 오브", result.Listings[0].CurrencyName);
        Assert.Equal("Seller", result.Listings[0].Seller);
        Assert.True(result.Listings[0].IsOnline);
        Assert.False(result.Listings[1].IsOnline);

        var search = handler.Requests.Single(request => request.Method == HttpMethod.Post);
        Assert.StartsWith("https://poe.kakaogames.com/trade2/search/poe2/Standard?q=", result.TradePage!.AbsoluteUri);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(search.Body!), TestData.SearchIn(result.TradePage)));
        Assert.Equal("https://poe.kakaogames.com/api/trade2/search/Standard", search.Url);
        Assert.Contains("explicit.stat_3299347043", search.Body);
        Assert.Contains(handler.Requests, request => request.Url == "https://poe.kakaogames.com/api/trade2/fetch/r1,r2?query=AbC123");
    }

    [Fact]
    public async Task ExchangeResultsAreReadFromObject()
    {
        var handler = DataRoutes(korean: false).On(HttpMethod.Post, "exchange/", ExchangeJson);
        using var api = new TradeApiClient(ServerInfo.International, "test-agent", handler);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));

        var plan = await service.PlanAsync(TestData.EnglishCurrency, new PriceCheckOptions("Standard"));
        var result = await service.RunAsync(plan);

        Assert.Equal(PriceCheckMode.Exchange, result.Mode);
        Assert.Equal(2, result.Listings.Count);
        Assert.Equal(150, result.Listings[0].UnitPrice);
        Assert.True(result.Listings[0].IsAfk);
        Assert.Equal(4, result.Listings[0].Stock);
        Assert.Equal("Exalted Orb", result.Listings[0].CurrencyName);
        Assert.Equal("Chaos Orb", result.Listings[1].CurrencyName);
        Assert.Equal("https://www.pathofexile.com/trade2/exchange/poe2/Standard/Xyz", result.TradePage!.ToString());
    }

    [Fact]
    public async Task WrongLanguageForServerIsExplained()
    {
        using var api = new TradeApiClient(ServerInfo.Kakao, "test-agent", DataRoutes(korean: true));
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));

        var error = await Assert.ThrowsAsync<Parsing.ItemParseException>(() =>
            service.PlanAsync(TestData.EnglishRareRing, new PriceCheckOptions("Standard")));
        Assert.Contains("'해외 (영어)'", error.Message);
    }

    [Fact]
    public async Task TooManyRequestsBlocksFurtherCalls()
    {
        var handler = new FakeHandler().On(HttpMethod.Post, "search/", """{"error":{"code":3,"message":"Rate limit exceeded"}}""",
            HttpStatusCode.TooManyRequests,
            response => response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30)));
        using var api = new TradeApiClient(ServerInfo.International, "test-agent", handler);

        var first = await Assert.ThrowsAsync<RateLimitedException>(() => api.SearchAsync("Standard", new JsonObject()));
        Assert.Equal(TimeSpan.FromSeconds(30), first.RetryAfter);

        await Assert.ThrowsAsync<RateLimitedException>(() => api.SearchAsync("Standard", new JsonObject()));
        Assert.Single(handler.Requests);
    }

    /// <summary>한도에 닿으면 넘기지 않고 기다렸다가 저절로 이어서 찾는다.</summary>
    [Fact]
    public async Task WaitsForAFreePlaceInsteadOfExceedingTheLimit()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero));
        var sent = new List<DateTimeOffset>();
        var handler = new FakeHandler().On(HttpMethod.Post, "search/", """{"id":"Q","result":[],"total":0}""", HttpStatusCode.OK, response =>
        {
            sent.Add(clock.GetUtcNow());
            int Count(int seconds) => sent.Count(at => at > clock.GetUtcNow().AddSeconds(-seconds));
            Assert.True(Count(10) <= 5 && Count(60) <= 15 && Count(300) <= 30);
            response.Headers.Add("X-Rate-Limit-Rules", "Ip");
            response.Headers.Add("X-Rate-Limit-Ip", "5:10:60,15:60:300,30:300:1800");
            response.Headers.Add("X-Rate-Limit-Ip-State", $"{Count(10)}:10:0,{Count(60)}:60:0,{Count(300)}:300:0");
        });
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, clock: clock);

        for (var i = 0; i < 70; i++)
        {
            var wait = new RequestWait();
            await api.SearchAsync("Standard", new JsonObject(), wait: wait);
            Assert.Null(wait.Until);
        }

        Assert.Equal(70, sent.Count);
        Assert.All(clock.Waits, wait => Assert.True(wait < RequestWait.Max));
        // 5분에 28번씩이면 70번은 10분 남짓이다. 필요 없이 오래 끌지 않는다.
        Assert.InRange(sent[^1] - sent[0], TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(12));
    }

    /// <summary>찾는 중에 다른 아이템으로 바꾸면 앞의 검색은 바로 멈추지만, 이미 보냈으므로 횟수에는 든다.</summary>
    [Fact]
    public async Task CancellingASearchStopsAtOnceButStillCounts()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero));
        var limiter = TradeApiClient.CreateLimiter();
        limiter.Update("search", new RateLimitSnapshot([new RateLimitRule(30, 300)], [0], 0), clock.GetUtcNow());
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", new SlowHandler(), limiter, clock);
        var before = api.GetAllowance()!.Left;

        using var cancel = new CancellationTokenSource();
        var first = api.SearchAsync("Standard", new JsonObject(), cancel.Token, new RequestWait());
        Assert.False(first.IsCompleted);
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(before - 1, api.GetAllowance()!.Left);
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    /// <summary>브라우저에서 함께 써서 막혔으면 풀린 뒤 한 번만 다시 보내고, 30분짜리면 바로 알린다.</summary>
    [Fact]
    public async Task RetriesOnceAfterAShortBlockButReportsALongOne()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero));
        var seconds = 60;
        var blocked = 1;
        var handler = new FakeHandler().On(HttpMethod.Post, "search/", """{"id":"Q","result":[],"total":0}""", HttpStatusCode.OK, response =>
        {
            if (blocked-- > 0)
            {
                response.StatusCode = HttpStatusCode.TooManyRequests;
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            }
        });
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, clock: clock);
        await api.SearchAsync("Standard", new JsonObject(), wait: new RequestWait());
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains(clock.Waits, wait => wait >= TimeSpan.FromSeconds(60));

        blocked = 1;
        seconds = 1800;
        var error = await Assert.ThrowsAsync<RateLimitedException>(() => api.SearchAsync("Standard", new JsonObject(), wait: new RequestWait()));
        Assert.Contains("30분", error.Message);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task WaitingSearchCanBeCancelledWithoutSending()
    {
        var handler = new FakeHandler().On(HttpMethod.Post, "search/", """{"id":"Q","result":[],"total":0}""");
        var limiter = TradeApiClient.CreateLimiter();
        limiter.Block("search", TimeSpan.FromMinutes(4), DateTimeOffset.UtcNow);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, limiter);
        using var cancel = new CancellationTokenSource();
        var wait = new RequestWait();

        var search = api.SearchAsync("Standard", new JsonObject(), cancel.Token, wait);
        Assert.Equal("3분 5초", wait.LeftText(wait.Until!.Value.AddSeconds(-185)));
        Assert.Equal("5초", wait.LeftText(wait.Until!.Value.AddSeconds(-5)));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search);
        Assert.Null(wait.Until);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ErrorMessageFromTradeSiteIsShown()
    {
        var handler = new FakeHandler().On(HttpMethod.Post, "search/", """{"error":{"code":2,"message":"Unknown item base type"}}""", HttpStatusCode.BadRequest);
        using var api = new TradeApiClient(ServerInfo.International, "test-agent", handler);

        var error = await Assert.ThrowsAsync<TradeApiException>(() => api.SearchAsync("Standard", new JsonObject()));
        Assert.Contains("Unknown item base type", error.Message);
    }

    [Fact]
    public async Task CatalogIsCachedOnDisk()
    {
        var handler = DataRoutes(korean: true);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test-agent", handler);

        await new TradeDataStore(api, cacheRoot).GetCatalogAsync();
        await new TradeDataStore(api, cacheRoot).GetCatalogAsync();

        Assert.Equal(3, handler.Requests.Count);
        Assert.True(File.Exists(Path.Combine(cacheRoot, "kakao", "stats.json")));
    }

    [Fact]
    public async Task OldCatalogIsUsedAtOnceAndRefreshedBehind()
    {
        using (var first = new TradeApiClient(ServerInfo.Kakao, "test-agent", DataRoutes(korean: true)))
        {
            await new TradeDataStore(first, cacheRoot).GetCatalogAsync();
        }

        MakeSavedDataOld();
        var newer = TestData.StaticJson(korean: true).Replace(System.Text.Json.JsonEncodedText.Encode("신성한 오브").ToString(), "새 이름");
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean: true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean: true))
            .On(HttpMethod.Get, "data/static", newer);
        var gate = new GateHandler(handler);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test-agent", gate);
        var store = new TradeDataStore(api, cacheRoot);

        // 거래소가 아직 답하지 않았는데도 저장된 데이터를 돌려준다.
        Assert.Equal("신성한 오브", (await store.GetCatalogAsync()).CurrencyName("divine"));
        Assert.False(store.Refreshing!.IsCompleted);

        gate.Open.SetResult();
        await store.Refreshing;
        Assert.Equal("새 이름", (await store.GetCatalogAsync()).CurrencyName("divine"));
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(newer, await File.ReadAllTextAsync(Path.Combine(cacheRoot, "kakao", "static.json")));
    }

    [Fact]
    public async Task OldCatalogStaysWhenRefreshFails()
    {
        using (var first = new TradeApiClient(ServerInfo.Kakao, "test-agent", DataRoutes(korean: true)))
        {
            await new TradeDataStore(first, cacheRoot).GetCatalogAsync();
        }

        MakeSavedDataOld();
        // 하나만 받고 나머지는 실패한다. 받은 하나만 바꿔 저장하면 서로 맞지 않는 데이터가 된다.
        var stats = Path.Combine(cacheRoot, "kakao", "stats.json");
        var before = await File.ReadAllTextAsync(stats);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test-agent", new FakeHandler().On(HttpMethod.Get, "data/stats", """{"result":[]}"""));
        var store = new TradeDataStore(api, cacheRoot);

        var catalog = await store.GetCatalogAsync();
        await store.Refreshing!;

        Assert.Same(catalog, await store.GetCatalogAsync());
        Assert.Same(catalog, await store.GetCatalogAsync(forceRefresh: true));
        Assert.Equal(before, await File.ReadAllTextAsync(stats));
    }

    [Fact]
    public async Task BrokenSavedDataIsDownloadedAgain()
    {
        Directory.CreateDirectory(Path.Combine(cacheRoot, "kakao"));
        foreach (var kind in new[] { "stats", "items", "static" })
        {
            await File.WriteAllTextAsync(Path.Combine(cacheRoot, "kakao", $"{kind}.json"), """{"result":[{"id":""");
        }

        var handler = DataRoutes(korean: true);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test-agent", handler);

        Assert.Equal("신성한 오브", (await new TradeDataStore(api, cacheRoot).GetCatalogAsync()).CurrencyName("divine"));
        Assert.Equal(3, handler.Requests.Count);
    }

    /// <summary>싼 매물 10개 가운데 절반이 방금 올라왔으면 10개를 더 받는데, 그 전에 받은 매물부터 알린다.</summary>
    [Theory]
    [InlineData(HttpStatusCode.OK, 9)]
    [InlineData(HttpStatusCode.InternalServerError, 5)]
    public async Task ListingsAreReportedBeforeFetchingMoreForTheSellPrice(HttpStatusCode second, double suggested)
    {
        static string Listings(int from, double price) => "{\"result\":[" + string.Join(',', Enumerable.Range(from, 10).Select(i =>
            $$$"""{"id":"r{{{i}}}","listing":{"indexed":"{{{DateTimeOffset.UtcNow:O}}}","account":{"name":"s"},"price":{"amount":{{{price}}},"currency":"exalted"}},"item":{}}""")) + "]}";
        var ids = string.Join(',', Enumerable.Range(0, 20).Select(i => $"\"r{i}\""));
        var handler = DataRoutes(korean: true)
            .On(HttpMethod.Post, "search/", $$"""{"id":"Q","result":[{{ids}}],"total":20}""")
            .On(HttpMethod.Get, "fetch/r0,", Listings(0, 5))
            .On(HttpMethod.Get, "fetch/r10,", Listings(10, 9), second);
        // 첫 응답을 받기 전의 기본 제한(2초에 1번) 때문에 실제로 기다리지 않도록 시계를 돌린다.
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test-agent", handler, clock: clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot), clock: clock);
        var plan = await service.PlanAsync(TestData.KoreanRareRing, new PriceCheckOptions("Standard"));

        var early = new List<(PriceCheckResult Result, int Requests)>();
        var final = await service.RunAsync(plan, onListings: result => early.Add((result, handler.Requests.Count)));

        var (listings, requests) = Assert.Single(early);
        Assert.Equal(requests + 1, handler.Requests.Count);
        Assert.True(listings.SellPending);
        Assert.Null(listings.Sell);
        Assert.Equal((10, 20), (listings.Listings.Count, listings.Total));
        Assert.NotNull(listings.Summary);
        Assert.False(final.SellPending);
        Assert.Equal(suggested, final.Sell!.Amount);
        Assert.Equal(listings.Listings, final.Listings);

        // 저장해 둔 결과를 다시 쓸 때는 완성된 것이므로 중간 결과를 알리지 않는다.
        Assert.False((await service.RunAsync(plan, onListings: _ => Assert.Fail("중간 결과를 알리면 안 된다"))).SellPending);
    }

    private void MakeSavedDataOld()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(cacheRoot, "kakao")))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - TradeDataStore.MaxAge - TimeSpan.FromHours(1));
        }
    }

    /// <summary>Open을 풀 때까지 답하지 않는 거래소.</summary>
    private sealed class GateHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public TaskCompletionSource Open { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Open.Task.WaitAsync(cancellationToken);
            return await base.SendAsync(request, cancellationToken);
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
