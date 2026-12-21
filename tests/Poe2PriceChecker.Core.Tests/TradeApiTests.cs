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
