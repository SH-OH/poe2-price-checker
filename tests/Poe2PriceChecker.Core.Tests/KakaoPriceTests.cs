using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>카카오 서버 화폐 시세 모으기 (버튼으로 받기, 시세 확인 결과 모으기).</summary>
public sealed class KakaoPriceTests : IDisposable
{
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-kakao-" + Guid.NewGuid().ToString("N"));

    private static string Exchange(params (string Pay, double PayAmount, string Get, double GetAmount)[] offers)
    {
        var entries = offers.Select((offer, index) =>
            "\"o" + index + "\":{\"id\":\"o" + index + "\",\"listing\":{\"indexed\":\"2026-12-22T10:00:00Z\",\"account\":{\"name\":\"s" + index + "\",\"online\":{}},"
            + "\"offers\":[{\"exchange\":{\"currency\":\"" + offer.Pay + "\",\"amount\":" + offer.PayAmount.ToString(System.Globalization.CultureInfo.InvariantCulture) + "},"
            + "\"item\":{\"currency\":\"" + offer.Get + "\",\"amount\":" + offer.GetAmount.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"stock\":10}}]}}");
        return "{\"id\":\"X\",\"total\":" + offers.Length + ",\"result\":{" + string.Join(",", entries) + "}}";
    }

    private static FakeHandler DataRoutes(FakeHandler handler) => handler
        .On(HttpMethod.Get, "data/stats", TestData.StatsJson(true))
        .On(HttpMethod.Get, "data/items", TestData.ItemsJson(true))
        .On(HttpMethod.Get, "data/static", TestData.StaticJson(true));

    private static RateLimiter NoLimits() => new(new Dictionary<string, IReadOnlyList<RateLimitRule>> { ["exchange"] = [], ["data"] = [] });

    [Fact]
    public async Task ButtonCollectsMainCurrenciesInExaltedAndKeepsThemAfterRestart()
    {
        var handler = new FakeHandler()
            .OnBody(HttpMethod.Post, "exchange/", "\"want\":[\"divine\"]", Exchange(("exalted", 300, "divine", 1), ("exalted", 310, "divine", 1)))
            .OnBody(HttpMethod.Post, "exchange/", "\"want\":[\"chaos\"]", Exchange(("exalted", 1, "chaos", 10)));
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, NoLimits());
        var book = new KakaoPriceBook(cacheRoot);
        book.Use("Standard");
        var reports = new List<KakaoCollectProgress>();

        var saved = await KakaoPriceCollector.CollectAsync(
            api, TestData.Catalog(korean: true), book, "Standard", _ => null, new SyncProgress(reports.Add), _ => { }, minGap: TimeSpan.Zero);

        // 테스트 거래소 데이터에는 주요 화폐 중 디바인과 카오스만 있다.
        Assert.Equal(2, saved);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.StartsWith("https://poe.kakaogames.com/api/trade2/exchange/Standard", request.Url));
        Assert.Equal(305, book.ExaltedPerUnit("divine"));
        Assert.Equal(0.1, book.ExaltedPerUnit("chaos")!.Value, 6);
        Assert.Equal(KakaoPriceBook.FromButton, book.All["divine"].Source);
        Assert.Equal("신성한 오브", reports[0].Current);
        Assert.Equal(new KakaoCollectProgress(2, 2, null, 2), reports[^1]);

        var restarted = new KakaoPriceBook(cacheRoot);
        restarted.Use("Standard");
        Assert.Equal(305, restarted.ExaltedPerUnit("divine"));
        Assert.Equal(2, restarted.All.Count);
    }

    [Fact]
    public async Task ExpensiveCurrenciesAreSearchedWithDivineAndConverted()
    {
        var handler = new FakeHandler()
            .OnBody(HttpMethod.Post, "exchange/", "\"want\":[\"divine\"]", Exchange(("exalted", 300, "divine", 1)))
            .OnBody(HttpMethod.Post, "exchange/", "\"want\":[\"chaos\"]", Exchange(("divine", 2, "chaos", 1)));
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, NoLimits());
        var book = new KakaoPriceBook(cacheRoot);
        book.Use("Standard");

        // 해외 시세로 비쌀 것 같은 화폐(여기서는 카오스를 그렇게 가정)는 디바인 매물로 찾는다.
        await KakaoPriceCollector.CollectAsync(
            api, TestData.Catalog(korean: true), book, "Standard", id => id == "chaos" ? 500 : null, null, _ => { }, minGap: TimeSpan.Zero);

        Assert.Contains("\"have\":[\"divine\"]", handler.Requests[1].Body);
        Assert.Equal(600, book.ExaltedPerUnit("chaos"));
    }

    [Fact]
    public async Task KakaoPriceCheckOfCurrencyIsRecordedWithoutExtraRequests()
    {
        // 엑잘티드 매물만 계산에 쓰고, 아직 시세를 모르는 카오스 매물은 뺀다.
        var handler = DataRoutes(new FakeHandler())
            .On(HttpMethod.Post, "exchange/", Exchange(("exalted", 290, "divine", 1), ("chaos", 30, "divine", 1), ("exalted", 296, "divine", 1)));
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, NoLimits());
        var book = new KakaoPriceBook(cacheRoot);
        book.Use("Standard");
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot), kakaoPrices: book);

        var plan = await service.PlanAsync(TestData.KoreanCurrency, new PriceCheckOptions("Standard"));
        await service.RunAsync(plan);

        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Equal(293, book.ExaltedPerUnit("divine"));
        Assert.Equal(KakaoPriceBook.FromCheck, book.All["divine"].Source);
        Assert.Equal(2, book.All["divine"].SampleSize);
    }

    [Fact]
    public async Task InternationalPriceCheckIsNotRecorded()
    {
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(false))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(false))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(false))
            .On(HttpMethod.Post, "exchange/", Exchange(("divine", 1, "exalted", 300)));
        using var api = new TradeApiClient(ServerInfo.International, "test", handler, NoLimits());
        var book = new KakaoPriceBook(cacheRoot);
        book.Use("Standard");
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot), kakaoPrices: book);

        var plan = await service.PlanAsync(TestData.EnglishCurrency, new PriceCheckOptions("Standard"));
        await service.RunAsync(plan);

        Assert.Empty(book.All);
    }

    [Fact]
    public void EstimateUsesKnownKakaoRatesAndIgnoresExaltedItself()
    {
        var book = new KakaoPriceBook(cacheRoot);
        book.Use("Standard");
        book.Record("exalted", 1, KakaoPriceBook.FromCheck, 1);
        Assert.Empty(book.All);

        book.Record("divine", 300, KakaoPriceBook.FromButton, 5);
        var listings = new List<PriceListing>
        {
            new(1, "divine", "d", null, true, false, null, ItemAmount: 1),
            new(320, "exalted", "e", null, true, false, null, ItemAmount: 1),
            new(5, "unknown", "u", null, true, false, null, ItemAmount: 1),
        };
        var estimate = book.Estimate(listings);
        Assert.Equal((310d, 2), estimate);
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }

    /// <summary>Progress&lt;T&gt;는 다른 스레드에서 알려 주므로 테스트에서는 바로 부르는 것을 쓴다.</summary>
    private sealed class SyncProgress(Action<KakaoCollectProgress> report) : IProgress<KakaoCollectProgress>
    {
        public void Report(KakaoCollectProgress value) => report(value);
    }
}
