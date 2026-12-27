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
        Assert.Equal("https://poe.kakaogames.com/trade2/search/poe2/Standard/AbC123", result.TradePage!.ToString());

        var search = handler.Requests.Single(request => request.Method == HttpMethod.Post);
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
        Assert.Contains("해외 서버", error.Message);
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

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }
}
