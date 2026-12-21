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

    [Fact]
    public void KeysAreIndependent()
    {
        var limiter = new RateLimiter();
        limiter.RecordHit("search", Start);

        Assert.True(limiter.GetRequiredWait("search", Start) > TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, limiter.GetRequiredWait("fetch", Start));
    }
}
