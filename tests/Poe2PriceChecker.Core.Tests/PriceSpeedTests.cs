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

        Assert.Equal((0.004, "divine"), (entries["exalted"].Value, entries["exalted"].CurrencyId));
        Assert.Equal([1, 2], entries["exalted"].Trend!);
        Assert.Null(entries["alch"].Trend);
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
        Assert.Equal(55, entries["Headhunter"].Value);
        Assert.Equal("divine", entries["Headhunter"].CurrencyId);
    }

    // 화폐 시세표 창용: 이름, 아이콘, 7일 변동이 담긴 응답.
    private const string NinjaCurrencyWithItemsJson = """
        {"core":{"items":[{"id":"divine","name":"Divine Orb","image":"/gen/image/divine.png"}],"rates":{"exalted":300,"chaos":25},"primary":"divine"},
         "lines":[{"id":"exalted","primaryValue":0.003333,"sparkline":{"totalChange":-4.5}},{"id":"mirror","primaryValue":120,"sparkline":{"totalChange":12,"data":[1.04,null,-3,12]}}],
         "items":[{"id":"exalted","name":"Exalted Orb","image":"/gen/image/exalted.png"},{"id":"mirror","name":"Mirror of Kalandra","image":"/gen/image/mirror.png"}]}
        """;

    [Fact]
    public async Task CurrencyRowsCarryNamesIconsChangeAndIncludeDivine()
    {
        var routes = new FakeHandler()
            .On(HttpMethod.Get, "type=Currency", NinjaCurrencyWithItemsJson);
        using var ninja = new NinjaPriceClient("test", cacheRoot, routes, clock, periodicRefresh: false);
        ninja.Use("Standard");
        await ninja.RefreshAsync(CancellationToken.None);

        var rows = ninja.CurrencyRows().ToDictionary(row => row.Id);
        Assert.Equal(3, rows.Count);

        var mirror = rows["mirror"];
        Assert.Equal("Mirror of Kalandra", mirror.EnglishName);
        Assert.Equal("/gen/image/mirror.png", mirror.Icon);
        Assert.Equal(120, mirror.DivineValue, 6);
        Assert.Equal(36_000, mirror.ExaltedValue, 3);
        Assert.Equal(12, mirror.Change);
        Assert.Equal([1.0, -3, 12], mirror.Trend!);
        Assert.Equal("Currency", mirror.Type);

        Assert.Equal(1, rows["exalted"].ExaltedValue, 2);
        Assert.Equal(-4.5, rows["exalted"].Change);

        // 기준 화폐인 디바인은 lines에 없지만 core.items에서 가져와 넣는다.
        var divine = rows["divine"];
        Assert.Equal("Divine Orb", divine.EnglishName);
        Assert.Equal("/gen/image/divine.png", divine.Icon);
        Assert.Equal(300, divine.ExaltedValue);
        Assert.Equal(1, divine.DivineValue);
    }

    [Fact]
    public async Task CurrencyRowsSurviveRestartFromDisk()
    {
        using (var ninja = new NinjaPriceClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "type=Currency", NinjaCurrencyWithItemsJson), clock, periodicRefresh: false))
        {
            ninja.Use("Standard");
            await ninja.RefreshAsync(CancellationToken.None);
        }

        using var restarted = new NinjaPriceClient("test", cacheRoot, new FakeHandler(), clock, periodicRefresh: false);
        restarted.Use("Standard");
        var rows = restarted.CurrencyRows();
        Assert.Contains(rows, row => row.Id == "mirror" && row.Icon == "/gen/image/mirror.png" && row.Trend is { Count: 3 });
        Assert.Contains(rows, row => row.Id == "divine" && row.EnglishName == "Divine Orb");
        Assert.Equal(clock.GetUtcNow(), restarted.FetchedAt);
    }

    [Fact]
    public async Task TableSavedWithoutTrendIsDownloadedAgain()
    {
        using (var ninja = new NinjaPriceClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "type=Currency", NinjaCurrencyWithItemsJson), clock, periodicRefresh: false))
        {
            ninja.Use("Standard");
            await ninja.RefreshAsync(CancellationToken.None);
        }

        // v1.20.0까지 저장한 파일에는 version이 없다.
        var file = Directory.GetFiles(cacheRoot, "prices-*.json", SearchOption.AllDirectories).Single();
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"version\":2,", string.Empty));

        using var restarted = new NinjaPriceClient("test", cacheRoot, new FakeHandler(), clock, periodicRefresh: false);
        restarted.Use("Standard");
        Assert.Null(restarted.FetchedAt);
    }

    [Fact]
    public void CurrencyRowsAreEmptyWithoutTable()
    {
        using var ninja = new NinjaPriceClient("test", cacheRoot, new FakeHandler(), clock, periodicRefresh: false);
        Assert.Empty(ninja.CurrencyRows());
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

        // 엑잘티드와 디바인은 서로로 값을 매긴다.
        var exalted = restarted.FindExchange("exalted");
        Assert.NotNull(exalted);
        Assert.Equal(1 / 250.0, exalted.Value, 6);
        Assert.Equal("divine", exalted.CurrencyId);
        Assert.Equal((250, "exalted"), (restarted.FindExchange("divine")!.Value, restarted.FindExchange("divine")!.CurrencyId));
        Assert.Equal((0.1, "exalted"), (Math.Round(restarted.FindExchange("alch")!.Value, 6), restarted.FindExchange("alch")!.CurrencyId));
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

    /// <summary>싼 매물이 모두 방금 올라온 것이면 어디서부터 쌓이는지 다음 매물까지 보고, 아니면 한 번만 받는다.</summary>
    [Theory]
    [InlineData(1, 2, SellSpeed.Fast)]
    [InlineData(50, 1, SellSpeed.Slow)]
    public async Task SellPriceLooksFurtherOnlyWhenCheapListingsAreFresh(int hoursOld, int fetches, SellSpeed speed)
    {
        var indexed = (clock.GetUtcNow() - TimeSpan.FromHours(hoursOld) + TimeSpan.FromMinutes(45)).ToString("O");
        string Page(int from) => $$"""{"result":[{{string.Join(',', Enumerable.Range(from, 10).Select(i =>
            $$"""{"id":"r{{i}}","listing":{"indexed":"{{indexed}}","price":{"type":"~price","amount":{{i + 20}},"currency":"exalted"} } }"""))}}]}""";
        var ids = string.Join(',', Enumerable.Range(0, 40).Select(i => $"\"r{i}\""));
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(true))
            .On(HttpMethod.Post, "search/", $$"""{"id":"Q","result":[{{ids}}],"total":40}""")
            .On(HttpMethod.Get, "fetch/r0,", Page(0))
            .On(HttpMethod.Get, "fetch/r10,", Page(10));
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, clock: clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot, clock), clock: clock);

        var result = await service.RunAsync(await service.PlanAsync(TestData.KoreanRareRing, new PriceCheckOptions("Standard")), wait: new RequestWait());

        Assert.Equal(speed, result.Sell!.Speed);
        Assert.Equal(speed == SellSpeed.Fast ? 39 : 18, result.Sell.Amount);
        Assert.Equal(PriceCheckService.ListingsToShow, result.Listings.Count);
        Assert.Equal(fetches, handler.Requests.Count(request => request.Url.Contains("fetch/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task CurrencyUsesPriceTableWhenListingsNeedLogin()
    {
        // 시세표를 아직 받지 않은 채로 시작한다. 막히면 그때 받아서 답한다.
        using var ninja = new NinjaPriceClient("test", cacheRoot, NinjaRoutes(), clock, periodicRefresh: false);
        ninja.Use("Standard");
        var trade = TradeRoutes(korean: true).On(HttpMethod.Post, "exchange/", """{"error":{"code":8,"message":"Unauthorized"}}""", HttpStatusCode.Unauthorized);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", trade, clock: clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot, clock), ninja, clock);
        var plan = await service.PlanAsync(TestData.KoreanCurrency, new PriceCheckOptions("Standard"));

        var result = await service.RunAsync(plan);

        Assert.True(result.NeedsLogin);
        Assert.Equal((250, "exalted"), (result.Reference!.Value, result.Reference.CurrencyId));
        Assert.Empty(result.Listings);
        Assert.Null(result.Summary);

        // 5분 안에 또 누르면 거래소에 다시 묻지 않는다.
        var again = await service.RunAsync(plan);
        Assert.NotNull(again.CachedAt);
        Assert.True(again.NeedsLogin);
        Assert.Single(trade.Requests, request => request.Method == HttpMethod.Post);

        // 시세표가 없으면 오류로 알린다.
        var alone = new PriceCheckService(api, new TradeDataStore(api, cacheRoot, clock), clock: clock);
        await Assert.ThrowsAsync<LoginRequiredException>(() => alone.RunAsync(plan));
    }

    /// <summary>화폐를 복사했을 때도 1 카오스 이상이면 카오스로 보여 준다. 카오스 오브와 디바인 오브 자신은 그대로 엑잘티드다.</summary>
    [Theory]
    [InlineData("소멸의 오브", "chaos", 8)]
    [InlineData("카오스 오브", null, 0)]
    [InlineData("신성한 오브", null, 0)]
    public async Task CopiedCurrencyIsShownInChaos(string name, string? shown, double value)
    {
        var prices = new FakeHandler().On(HttpMethod.Get, "type=Currency", """
            {"core":{"items":[],"rates":{"exalted":250,"chaos":20},"primary":"divine","secondary":"chaos"},
             "lines":[{"id":"exalted","primaryValue":0.004},{"id":"chaos","primaryValue":0.05},{"id":"annul","primaryValue":0.4}],"items":[]}
            """);
        using var ninja = new NinjaPriceClient("test", cacheRoot, prices, clock, periodicRefresh: false);
        ninja.Use("Standard");
        var trade = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(true).Replace("""{"id":"sep",""", """{"id":"annul","text":"소멸의 오브"},{"id":"sep",""", StringComparison.Ordinal))
            .On(HttpMethod.Post, "exchange/", """{"error":{"code":8,"message":"Unauthorized"}}""", HttpStatusCode.Unauthorized);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", trade, clock: clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot, clock), ninja, clock);

        var result = await service.RunAsync(
            await service.PlanAsync(TestData.KoreanCurrency.Replace("신성한 오브", name, StringComparison.Ordinal), new PriceCheckOptions("Standard")));

        Assert.Equal("exalted", result.Reference!.CurrencyId);
        Assert.Equal(shown, result.Shown?.CurrencyId);
        Assert.Equal(value, result.Shown?.Value ?? 0, 3);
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

        var currency = await service.PlanAsync(TestData.EnglishCurrency, new PriceCheckOptions("Standard"));
        var currencyInstant = await service.GetInstantAsync(currency);
        Assert.Equal("Divine Orb", currencyInstant.ReferenceCurrencyName);

        Assert.DoesNotContain(trade.Requests, request => request.Method == HttpMethod.Post);
    }

    /// <summary>카카오 거래소의 한글 이름으로도 시세표를 찾아, 거래소 검색 없이 먼저 보여 준다.</summary>
    [Fact]
    public async Task KakaoUniqueAndCurrencyAlsoShowPriceTableWithoutSearching()
    {
        using var ninja = new NinjaPriceClient("test", cacheRoot, NinjaRoutes(), clock, periodicRefresh: false);
        ninja.Use("Standard");
        await ninja.RefreshAsync(CancellationToken.None);
        var trade = TradeRoutes(korean: true);
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", trade, clock: clock);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot, clock), ninja, clock);

        var unique = await service.PlanAsync(TestData.KoreanUniqueBelt, new PriceCheckOptions("Standard"));
        var instant = await service.GetInstantAsync(unique);
        Assert.Equal(55, instant.Reference!.Value);
        Assert.Equal("신성한 오브", instant.ReferenceCurrencyName);

        var currency = await service.GetInstantAsync(await service.PlanAsync(TestData.KoreanCurrency, new PriceCheckOptions("Standard")));
        Assert.NotNull(currency.Reference);
        Assert.DoesNotContain(trade.Requests, request => request.Method == HttpMethod.Post);

        // 빌드 찾기의 "시세 보기"는 아이템 분류를 모르지만 거래소 자료의 분류로 찾는다.
        var build = await service.PlanForAsync(
            new Builds.BuildPrice("벨트", new Builds.BuildItem(unique.Name!, "Headhunter")), null, new PriceCheckOptions("Standard"));
        Assert.Equal(55, (await service.GetInstantAsync(build!)).Reference!.Value);
    }

    [Fact]
    public void UniqueNamesTranslateKoreanAndLeaveOthersAlone()
    {
        Assert.Equal("Headhunter", UniqueNames.English("헤드헌터"));
        Assert.Equal("Clear Skies", UniqueNames.English("맑은 하늘"));
        Assert.Equal("Headhunter", UniqueNames.English("Headhunter"));
        Assert.Equal("새 아이템", UniqueNames.English("새 아이템"));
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

    /// <summary>기다리는 코드는 진짜로 기다리지 않고, 그만큼 시계를 돌려 바로 깨운다.</summary>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        TimeProvider.System.CreateTimer(
            _ =>
            {
                Waits.Add(dueTime);
                now += dueTime;
                callback(state);
            },
            null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);

    /// <summary>기다린 시간들.</summary>
    public List<TimeSpan> Waits { get; } = [];
}
