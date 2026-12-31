using System.Net;
using System.Text;
using System.Text.Json;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>거래소 검색에서 매물을 즐겨찾기하고, 나중에 아직 있는지 확인하는 기능.</summary>
public sealed class FavoriteListingTests : IDisposable
{
    private const string League = "Standard";
    private readonly string root = Path.Combine(Path.GetTempPath(), $"favorites-{Guid.NewGuid():N}");
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 31, 3, 0, 0, TimeSpan.Zero));

    private string FilePath => Path.Combine(root, "favorites.json");

    [Fact]
    public void KeepsWholeItemAfterRestart()
    {
        var listing = Ring("a", 1) with
        {
            Mods = [new ListedMod("explicit", "정신력 +34") { Tier = 4, Value = 34, Ranges = [new RollRange(34, 37)] }],
            Sockets = null,
            States = ["타락"],
            Whisper = "@판매자 안녕하세요",
        };
        Assert.True(Open().Add(GameServer.Kakao, League, listing));

        var kept = Assert.Single(Open().For(GameServer.Kakao, League));
        Assert.Equal("a", kept.Id);
        Assert.Equal("정신력 +34", Assert.Single(kept.Listing.Mods).Text);
        Assert.Equal("34~37", kept.Listing.Mods[0].RangeText);
        Assert.Equal(["타락"], kept.Listing.States);
        Assert.Equal("@판매자 안녕하세요", kept.Listing.Whisper);
        Assert.Equal(new ListedPrice(1, "exalted", "엑잘티드 오브"), kept.AddedPrice);
        Assert.Null(kept.CheckedAt);
        Assert.False(kept.IsGone);
        Assert.False(kept.PriceChanged);
    }

    [Fact]
    public void SeparatesServersAndLeaguesAndPutsNewestFirst()
    {
        var favorites = Open();
        favorites.Add(GameServer.Kakao, League, Ring("a", 1));
        clock.Advance(TimeSpan.FromMinutes(1));
        favorites.Add(GameServer.Kakao, League, Ring("b", 1));
        favorites.Add(GameServer.Kakao, "Other", Ring("c", 1));
        favorites.Add(GameServer.International, League, Ring("d", 1));

        Assert.Equal(["b", "a"], favorites.For(GameServer.Kakao, League).Select(entry => entry.Id));
        Assert.True(favorites.Has(GameServer.Kakao, "Other", "c"));
        Assert.False(favorites.Has(GameServer.Kakao, League, "c"));
        Assert.False(favorites.Has(GameServer.Kakao, League, null));
    }

    [Fact]
    public void RemovedItemComesBackToItsPlace()
    {
        var favorites = Open();
        favorites.Add(GameServer.Kakao, League, Ring("a", 1));
        clock.Advance(TimeSpan.FromMinutes(1));
        favorites.Add(GameServer.Kakao, League, Ring("b", 1));
        var first = favorites.For(GameServer.Kakao, League)[1];

        favorites.Remove(GameServer.Kakao, League, "a");
        Assert.Equal(["b"], Open().For(GameServer.Kakao, League).Select(entry => entry.Id));

        Assert.True(favorites.Add(first));
        Assert.Equal(["b", "a"], Open().For(GameServer.Kakao, League).Select(entry => entry.Id));
    }

    [Fact]
    public void RefusesInsteadOfDroppingOldOnesWhenFull()
    {
        var favorites = Open();
        for (var i = 0; i < FavoriteListings.Max; i++)
        {
            Assert.True(favorites.Add(GameServer.Kakao, League, Ring($"i{i}", 1)));
        }

        Assert.False(favorites.Add(GameServer.Kakao, League, Ring("more", 1)));
        Assert.True(favorites.Add(GameServer.Kakao, League, Ring("i0", 1)));
        Assert.True(favorites.Add(GameServer.Kakao, "Other", Ring("more", 1)));
        Assert.Equal(FavoriteListings.Max, favorites.For(GameServer.Kakao, League).Count);
    }

    [Fact]
    public void CannotAddListingWithoutNumber()
    {
        var bulk = new MarketListing(MarketVenue.Bulk, 10, "exalted", "엑잘티드 오브", 5) { Name = "카오스 오브" };
        Assert.False(FavoriteListings.CanAdd(bulk));
        Assert.False(Open().Add(GameServer.Kakao, League, bulk));
    }

    [Fact]
    public async Task MarksSoldAndRepricedListings()
    {
        var site = new Site();
        site.Prices["i1"] = 3;
        site.Sold.Add("i2");
        site.Missing.Add("i3");
        var service = Service(site);
        var favorites = Open();
        for (var i = 0; i < 12; i++)
        {
            favorites.Add(GameServer.Kakao, League, Ring($"i{i}", 1) with { Totals = [new ListedMod("pseudo", "생명력 최대치 총 +72")] });
        }

        await Check(favorites, service);

        var byId = favorites.For(GameServer.Kakao, League).ToDictionary(entry => entry.Id);
        Assert.Equal(["i2", "i3"], byId.Values.Where(entry => entry.IsGone).Select(entry => entry.Id).Order());
        Assert.Equal(["i1"], byId.Values.Where(entry => entry.PriceChanged).Select(entry => entry.Id));
        Assert.Equal(3, byId["i1"].Listing.Amount);
        Assert.Equal(1, byId["i1"].AddedPrice.Amount);
        Assert.All(byId.Values, entry => Assert.Equal(clock.GetUtcNow(), entry.CheckedAt));
        // 사라진 매물도 아이템 정보는 그대로 볼 수 있다.
        Assert.Equal("거대한 갑충석", byId["i2"].Listing.Name);
        Assert.Equal("생명력 최대치 총 +72", Assert.Single(byId["i0"].Listing.Totals).Text);
        // 12개는 10개씩 두 번에 조회하고, 검색은 하지 않는다.
        Assert.Equal(2, site.Fetches);
        Assert.Equal(0, site.Searches);

        // 다시 올라오면 표시가 풀린다. 확인한 결과는 껐다 켜도 남는다.
        Assert.True(Open().For(GameServer.Kakao, League).Single(entry => entry.Id == "i2").IsGone);
        site.Sold.Clear();
        await Check(favorites, service);
        Assert.False(favorites.For(GameServer.Kakao, League).Single(entry => entry.Id == "i2").IsGone);
    }

    [Fact]
    public async Task KeepsWhatWasCheckedBeforeFailureAndDoesNotCallRestGone()
    {
        var site = new Site { FailAfter = 1 };
        site.Sold.Add("i11");
        var favorites = Open();
        for (var i = 0; i < 12; i++)
        {
            favorites.Add(GameServer.Kakao, League, Ring($"i{i}", 1));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        await Assert.ThrowsAnyAsync<TradeApiException>(() => Check(favorites, Service(site)));

        var all = favorites.For(GameServer.Kakao, League);
        Assert.Equal(["i11"], all.Where(entry => entry.IsGone).Select(entry => entry.Id));
        Assert.Equal(["i1", "i0"], all.Where(entry => entry.CheckedAt is null).Select(entry => entry.Id));
    }

    [Fact]
    public void DoesNotBringBackItemRemovedWhileChecking()
    {
        var favorites = Open();
        favorites.Add(GameServer.Kakao, League, Ring("a", 1));
        favorites.Remove(GameServer.Kakao, League, "a");
        favorites.Update(GameServer.Kakao, League, new Dictionary<string, MarketListing?> { ["a"] = Ring("a", 2) });
        Assert.Empty(favorites.For(GameServer.Kakao, League));
    }

    [Fact]
    public void SkipsBrokenLinesAndKeepsBrokenFile()
    {
        Open().Add(GameServer.Kakao, League, Ring("a", 1));
        var text = File.ReadAllText(FilePath);
        File.WriteAllText(FilePath, "[{\"Server\":\"Kakao\"}," + text[1..]);
        Assert.Equal("a", Assert.Single(Open().For(GameServer.Kakao, League)).Id);

        File.WriteAllText(FilePath, "[{");
        Assert.Empty(Open().For(GameServer.Kakao, League));
        Assert.Equal("[{", File.ReadAllText(FilePath + ".broken"));
    }

    private static Task Check(FavoriteListings favorites, ItemSearchService service) =>
        service.CheckAsync([.. favorites.For(GameServer.Kakao, League).Select(entry => entry.Listing)], found => favorites.Update(GameServer.Kakao, League, found));

    private FavoriteListings Open() => new(FilePath, clock: clock);

    private static MarketListing Ring(string id, double price) => new(MarketVenue.Instant, price, "exalted", "엑잘티드 오브")
    {
        Id = id,
        Name = "거대한 갑충석",
        TypeLine = "진줏빛 목걸이",
    };

    private ItemSearchService Service(Site site)
    {
        var limits = new Dictionary<string, IReadOnlyList<RateLimitRule>> { ["data"] = [], ["search"] = [], ["fetch"] = [], ["exchange"] = [] };
        var api = new TradeApiClient(ServerInfo.Kakao, "test", site, new RateLimiter(limits));
        return new ItemSearchService(api, new TradeDataStore(api, Path.Combine(root, "cache")), clock: clock);
    }

    /// <summary>번호로만 조회하는 거래소. 팔린 매물에는 gone을 붙이고, 오래전에 사라진 매물은 null로 답한다.</summary>
    private sealed class Site : HttpMessageHandler
    {
        public HashSet<string> Sold { get; } = [];
        public HashSet<string> Missing { get; } = [];
        public Dictionary<string, int> Prices { get; } = [];
        public int FailAfter { get; init; } = int.MaxValue;
        public int Fetches { get; private set; }
        public int Searches { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var status = HttpStatusCode.OK;
            string body;
            if (url.Contains("data/"))
            {
                body = url.Contains("stats") ? TestData.StatsJson(korean: true) : url.Contains("items") ? TestData.ItemsJson(korean: true) : TestData.StaticJson(korean: true);
            }
            else if (request.Method == HttpMethod.Post)
            {
                Searches++;
                body = "{}";
            }
            else if (++Fetches > FailAfter)
            {
                status = HttpStatusCode.InternalServerError;
                body = "{}";
            }
            else
            {
                body = JsonSerializer.Serialize(new { result = url.Split("fetch/")[1].Split('?')[0].Split(',').Select(One) });
            }

            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

            object? One(string id) => Missing.Contains(id) ? null : new
            {
                id,
                gone = Sold.Contains(id),
                listing = new { fee = 1, price = new { amount = Prices.GetValueOrDefault(id, 1), currency = "exalted" } },
                item = new { name = "거대한 갑충석", typeLine = "진줏빛 목걸이" },
            };
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
