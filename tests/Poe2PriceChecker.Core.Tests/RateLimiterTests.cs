using System.Net.Http;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

public class RateLimiterTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ParsesRateLimitHeaders()
    {
        using var response = new HttpResponseMessage();
        response.Headers.Add("X-Rate-Limit-Rules", "Ip");
        response.Headers.Add("X-Rate-Limit-Ip", "5:10:60,15:60:300");
        response.Headers.Add("X-Rate-Limit-Ip-State", "2:10:0,7:60:0");

        var snapshot = RateLimiter.ParseHeaders(response.Headers);

        Assert.NotNull(snapshot);
        Assert.Equal([new RateLimitRule(5, 10), new RateLimitRule(15, 60)], snapshot.Rules);
        Assert.Equal([2, 7], snapshot.CurrentHits);
        Assert.Equal(0, snapshot.RestrictedSeconds);
    }

    [Fact]
    public void WaitsUntilOldestHitLeavesWindow()
    {
        var limiter = new RateLimiter();
        limiter.Update("search", new RateLimitSnapshot([new RateLimitRule(2, 10)], [0], 0), Start);

        limiter.RecordHit("search", Start);
        Assert.Equal(TimeSpan.Zero, limiter.GetRequiredWait("search", Start.AddSeconds(1)));

        limiter.RecordHit("search", Start.AddSeconds(1));
        Assert.Equal(TimeSpan.FromSeconds(8), limiter.GetRequiredWait("search", Start.AddSeconds(2)));
        Assert.Equal(TimeSpan.Zero, limiter.GetRequiredWait("search", Start.AddSeconds(10.5)));
    }

    [Fact]
    public void ServerCountAndRestrictionAreRespected()
    {
        var limiter = new RateLimiter();
        limiter.Update("fetch", new RateLimitSnapshot([new RateLimitRule(3, 10)], [3], 0), Start);
        Assert.Equal(TimeSpan.FromSeconds(10), limiter.GetRequiredWait("fetch", Start));

        limiter.Update("exchange", new RateLimitSnapshot([new RateLimitRule(3, 10)], [0], 120), Start);
        Assert.Equal(TimeSpan.FromSeconds(120), limiter.GetRequiredWait("exchange", Start));
    }

    /// <summary>껐다 켜면 그전에 보낸 요청은 서버만 안다. 여섯 시간 동안 많이 찾았다고 바로 다음 검색을 막으면 안 된다.</summary>
    [Fact]
    public void OlderHitsKnownOnlyToTheServerDoNotFillShortWindows()
    {
        RateLimitRule[] rules = [new(5, 10), new(15, 60), new(30, 300), new(600, 21600)];
        var limiter = new RateLimiter();
        limiter.RecordHit("search", Start);
        limiter.Update("search", new RateLimitSnapshot(rules, [1, 1, 6, 116], 0), Start);
        Assert.Equal(TimeSpan.Zero, limiter.GetRequiredWait("search", Start.AddSeconds(2)));

        // 5분 창이 정말 찼으면 그 창에서 빠질 때까지 기다린다.
        limiter.Update("search", new RateLimitSnapshot(rules, [1, 1, 30, 116], 0), Start);
        Assert.Equal(TimeSpan.FromSeconds(240), limiter.GetRequiredWait("search", Start));

        // 기간이 같은 규칙 둘(IP와 계정)은 많은 쪽을 따른다.
        var account = new RateLimiter();
        account.Update("search", new RateLimitSnapshot([new(5, 10), new(3, 10)], [1, 3], 0), Start);
        Assert.Equal(TimeSpan.FromSeconds(10), account.GetRequiredWait("search", Start));
    }

    [Fact]
    public void KeysAreIndependent()
    {
        var limiter = new RateLimiter();
        limiter.RecordHit("search", Start);

        Assert.True(limiter.GetRequiredWait("search", Start) > TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, limiter.GetRequiredWait("fetch", Start));
    }
}
