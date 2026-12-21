using System.Net;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>시세표(poe.ninja), 5분 결과 저장, 바로 검색할지 정하는 규칙.</summary>
public sealed class PriceSpeedTests : IDisposable
{
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));

    // poe.ninja 실제 응답 모양(2026-12-21 확인)을 줄인 것. 값은 core.primary(디바인) 기준이다.
    private const string NinjaCurrencyJson = """
        {"core":{"items":[],"rates":{"exalted":250,"chaos":20},"primary":"divine","secondary":"chaos"},
         "lines":[{"id":"exalted","primaryValue":0.004,"sparkline":{"data":[1,2]}},{"id":"alch","primaryValue":0.0004},{"id":"bad","primaryValue":0}],
         "items":[]}
        """;

    private const string NinjaAccessoriesJson = """
        {"core":{"items":[],"rates":{"exalted":250,"chaos":20},"primary":"divine","secondary":"chaos"},
         "lines":[
           {"name":"Headhunter","baseType":"Heavy Belt","primaryValue":40,"corrupted":true},
           {"name":"Headhunter","baseType":"Heavy Belt","primaryValue":55,"corrupted":false},
           {"name":"Headhunter","baseType":"Heavy Belt","primaryValue":60,"corrupted":false},
           {"name":"Cheap Ring","baseType":"Ring","primaryValue":0.5}
         ]}
        """;

    private const string SearchJson = """{"id":"Q1","result":["r1"],"total":1}""";

    private const string FetchJson = """
        {"result":[{"id":"r1","listing":{"indexed":"2026-12-20T10:00:00Z","account":{"name":"s"},"price":{"amount":2,"currency":"exalted"}},"item":{}}]}
        """;

    private const string EnglishUniqueBelt = """
        Item Class: Belts
        Rarity: Unique
        Headhunter
        Heavy Belt
        --------
        Item Level: 82
        --------
        +55 to maximum Life
        """;

    private static FakeHandler NinjaRoutes() => new FakeHandler()
        .On(HttpMethod.Get, "type=Currency", NinjaCurrencyJson)
        .On(HttpMethod.Get, "type=UniqueAccessories", NinjaAccessoriesJson);

    private static FakeHandler TradeRoutes(bool korean) => new FakeHandler()
        .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean))
        .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean))
        .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean))
        .On(HttpMethod.Post, "search/", SearchJson)
        .On(HttpMethod.Get, "fetch/", FetchJson);

    [Fact]
    public void ParsesExchangeInPrimaryCurrencyAndShowsSmallValuesInExalted()
    {
        var rates = new Dictionary<string, double>();
        var entries = NinjaPriceClient.ParseExchange(NinjaCurrencyJson, rates);

        Assert.Equal(new PriceEntry(0.004, "divine"), entries["exalted"]);
        Assert.False(entries.ContainsKey("bad"));
        Assert.Equal(250, rates["exalted"]);

        var table = new PriceTable { Rates = rates, FetchedAt = clock.GetUtcNow() };
        var reference = table.ToReference(entries["alch"]);
        Assert.Equal("exalted", reference.CurrencyId);
        Assert.Equal(0.1, reference.Value, 6);
        Assert.Equal("divine", table.ToReference(new PriceEntry(3, "divine")).CurrencyId);
    }

    [Fact]
    public void UniquePricePrefersCheapestUncorruptedVariant()
    {
        var entries = NinjaPriceClient.ParseUnique(NinjaAccessoriesJson, new Dictionary<string, double>());
        Assert.Equal(new PriceEntry(55, "divine"), entries["Headhunter"]);
    }

    [Fact]
    public async Task SavedPriceTableIsUsedAfterRestartWithoutDownloading()
    {
        var first = NinjaRoutes();
        using (var ninja = new NinjaPriceClient("test", cacheRoot, first, clock, periodicRefresh: false))
        {
            ninja.Use("Standard");
            await ninja.RefreshAsync(CancellationToken.None);
            Assert.Equal(55, ninja.FindUnique("Headhunter", "accessory.belt")!.Value);
        }

        // 다시 켠 것처럼 새로 만든다. 10분 지났으니 아직 새로 받지 않는다.
        clock.Advance(TimeSpan.FromMinutes(10));
        var second = new FakeHandler();
        using var restarted = new NinjaPriceClient("test", cacheRoot, second, clock, periodicRefresh: false);
        restarted.Use("Standard");

        var exalted = restarted.FindExchange("exalted");
        Assert.NotNull(exalted);
        Assert.Equal(1, exalted.Value, 6);
        Assert.Equal("exalted", exalted.CurrencyId);
        Assert.Empty(second.Requests);
    }

    [Fact]
    public async Task StaleTableIsStillUsedWhileRefreshingAndFailedTypesKeepOldValues()
    {
        using (var ninja = new NinjaPriceClient("test", cacheRoot, NinjaRoutes(), clock, periodicRefresh: false))
        {
            ninja.Use("Standard");
            await ninja.RefreshAsync(CancellationToken.None);
        }

        clock.Advance(TimeSpan.FromHours(2));
        var down = new FakeHandler(); // 모든 요청이 404
        using var restarted = new NinjaPriceClient("test", cacheRoot, down, clock, periodicRefresh: false);
        restarted.Use("Standard");

        // 받는 중이거나 실패해도 오래된 시세는 그대로 보여 준다.
        Assert.Equal(55, restarted.FindUnique("Headhunter", "accessory.belt")!.Value);
        await restarted.RefreshAsync(CancellationToken.None);
        Assert.NotEmpty(down.Requests);
        Assert.Equal(55, restarted.FindUnique("Headhunter", "accessory.belt")!.Value);
    }

    [Fact]
    public async Task SameSearchWithinFiveMinutesReusesResult()
    {
        var handler = TradeRoutes(korean: true);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, clock: clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot, clock), clock: clock);
        var plan = await service.PlanAsync(TestData.KoreanRareRing, new PriceCheckOptions("Standard"));

        var first = await service.RunAsync(plan);
        Assert.Null(first.CachedAt);

        clock.Advance(TimeSpan.FromMinutes(4));
        var instant = await service.GetInstantAsync(plan);
        Assert.NotNull(instant.Cached);
        var second = await service.RunAsync(plan);
        Assert.Equal(clock.GetUtcNow() - TimeSpan.FromMinutes(4), second.CachedAt);
        Assert.Equal(1, handler.Requests.Count(request => request.Method == HttpMethod.Post));

        // "다시 검색"은 저장된 결과를 쓰지 않는다.
        await service.RunAsync(plan, useCache: false);
        Assert.Equal(2, handler.Requests.Count(request => request.Method == HttpMethod.Post));

        // 조건이 바뀌면 다른 검색이다.
        plan.Stats[0].Enabled = !plan.Stats[0].Enabled;
        Assert.Null((await service.GetInstantAsync(plan)).Cached);
    }

    [Fact]
    public async Task ResultExpiresAfterFiveMinutes()
    {
        var handler = TradeRoutes(korean: true);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, clock: clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot, clock), clock: clock);
        var plan = await service.PlanAsync(TestData.KoreanRareRing, new PriceCheckOptions("Standard"));

        await service.RunAsync(plan);
        clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        var again = await service.RunAsync(plan);

        Assert.Null(again.CachedAt);
        Assert.Equal(2, handler.Requests.Count(request => request.Method == HttpMethod.Post));
    }

    [Fact]
    public async Task RareAndMagicItemsWaitForEnterUnlessSettingIsOn()
    {
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", TradeRoutes(korean: true), clock: clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot, clock), clock: clock);
        var rare = await service.PlanAsync(TestData.KoreanRareRing, new PriceCheckOptions("Standard"));
        var unique = await service.PlanAsync(TestData.KoreanUniqueBelt, new PriceCheckOptions("Standard"));
        var currency = await service.PlanAsync(TestData.KoreanCurrency, new PriceCheckOptions("Standard"));

        var none = new InstantPrice(null, null, null);
        Assert.False(PriceCheckService.ShouldSearchImmediately(rare, none, autoSearchRareAndMagic: false));
        Assert.True(PriceCheckService.ShouldSearchImmediately(rare, none, autoSearchRareAndMagic: true));

        // 카카오 서버에는 시세표가 없어서 고유 아이템과 화폐는 바로 검색한다.
        Assert.True(PriceCheckService.ShouldSearchImmediately(unique, await service.GetInstantAsync(unique), false));
        Assert.True(PriceCheckService.ShouldSearchImmediately(currency, await service.GetInstantAsync(currency), false));
    }

    [Fact]
    public async Task InternationalUniqueAndCurrencyShowPriceTableWithoutSearching()
    {
        using var ninja = new NinjaPriceClient("test", cacheRoot, NinjaRoutes(), clock, periodicRefresh: false);
        ninja.Use("Standard");
        await ninja.RefreshAsync(CancellationToken.None);

        var trade = TradeRoutes(korean: false);
        using var api = new TradeApiClient(ServerInfo.International, "test", trade, clock: clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot, clock), ninja, clock);

        var unique = await service.PlanAsync(EnglishUniqueBelt, new PriceCheckOptions("Standard"));
        var uniqueInstant = await service.GetInstantAsync(unique);
        Assert.Equal(55, uniqueInstant.Reference!.Value);
        Assert.Equal("Divine Orb", uniqueInstant.ReferenceCurrencyName);
        Assert.False(PriceCheckService.ShouldSearchImmediately(unique, uniqueInstant, false));

        var currency = await service.PlanAsync(TestData.EnglishCurrency, new PriceCheckOptions("Standard"));
        var currencyInstant = await service.GetInstantAsync(currency);
        Assert.Equal("Exalted Orb", currencyInstant.ReferenceCurrencyName);
        Assert.False(PriceCheckService.ShouldSearchImmediately(currency, currencyInstant, false));

        Assert.DoesNotContain(trade.Requests, request => request.Method == HttpMethod.Post);
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }
}

/// <summary>테스트에서 시간을 직접 움직이는 시계.</summary>
internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset now = start;

    public override DateTimeOffset GetUtcNow() => now;

    public void Advance(TimeSpan by) => now += by;
}
