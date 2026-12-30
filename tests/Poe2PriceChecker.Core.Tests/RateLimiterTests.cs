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

    /// <summary>5분에 30번을 넘기면 30분 막힌다. 브라우저에서 쓴 것을 모를 수 있으니 두 번은 남겨 두고 먼저 멈춘다.</summary>
    [Fact]
    public void KeepsTwoSearchesSpareAndReportsWhatIsLeft()
    {
        RateLimitRule[] rules = [new(5, 10), new(30, 300)];
        var limiter = new RateLimiter();
        Assert.Null(limiter.GetAllowance("search", Start));

        limiter.Update("search", new RateLimitSnapshot(rules, [0, 27], 0), Start);
        var left = limiter.GetAllowance("search", Start)!;
        Assert.Equal((1, 300), (left.Left, left.Rule.PeriodSeconds));
        Assert.Equal(TimeSpan.FromSeconds(290), left.NextFree);

        Assert.Equal(TimeSpan.Zero, limiter.TryReserve("search", Start));
        Assert.Equal(0, limiter.GetAllowance("search", Start)!.Left);
        Assert.Equal(TimeSpan.FromSeconds(290), limiter.TryReserve("search", Start));

        // 막혀 있으면 남은 것이 없다.
        limiter.Block("search", TimeSpan.FromMinutes(30), Start.AddSeconds(400));
        Assert.Equal((0, TimeSpan.FromMinutes(30)), (limiter.GetAllowance("search", Start.AddSeconds(400))!.Left, limiter.GetAllowance("search", Start.AddSeconds(400))!.NextFree));
    }

    [Fact]
    public void ReservingTakesThePlaceAndSlowAnswersCountFromTheirEnd()
    {
        var limiter = new RateLimiter(new Dictionary<string, IReadOnlyList<RateLimitRule>> { ["search"] = [new(1, 10)] });
        Assert.Equal(TimeSpan.Zero, limiter.TryReserve("search", Start));
        // 기다리던 다른 요청이 같은 자리를 쓰지 못한다.
        Assert.Equal(TimeSpan.FromSeconds(10), limiter.TryReserve("search", Start));

        // 응답이 8초 걸렸으면 거래소가 언제 셌는지 모르므로 끝난 때부터 10초를 센다.
        limiter.Complete("search", Start, Start.AddSeconds(8));
        Assert.Equal(TimeSpan.FromSeconds(7), limiter.TryReserve("search", Start.AddSeconds(11)));
    }

    // 2026-12-30 카카오 거래소. 26일에는 6시간에 600번이었다.
    private static readonly RateLimitRule[] KakaoRules = [new(5, 10), new(15, 60), new(30, 300), new(300, 21600)];

    /// <summary>
    /// 2026-12-30에 받은 신고. 업데이트로 다시 켜진 뒤 네 시간 남짓 쓰자 100분을 기다리라고 나왔다.
    /// 켜기 전의 검색을 모두 켤 때 한 것으로 치고, 거래소가 이미 풀렸다고 알려 줘도 지우지 않았기 때문이다.
    /// </summary>
    [Fact]
    public void SearchesTheServerNoLongerCountsDoNotBlock()
    {
        var server = new KakaoServer();
        // 켜기 전 여섯 시간 동안 2분에 한 번씩 찾았다.
        for (var minute = -360; minute < 0; minute += 2)
        {
            server.Hit(Start.AddMinutes(minute));
        }

        var limiter = new RateLimiter();
        for (var minute = 0; minute <= 720; minute += 2)
        {
            var now = Start.AddMinutes(minute);
            Assert.Equal(TimeSpan.Zero, limiter.TryReserve("search", now));
            limiter.Complete("search", now, now);
            limiter.Update("search", server.Hit(now), now);
            Assert.InRange(limiter.GetAllowance("search", now, RateLimitRule.LongPeriodSeconds)!.Left, 117, 120);
        }
    }

    /// <summary>6시간 한도를 다 썼는데 언제 보낸 것인지 모르면, 한도 안에서 10분마다 한 번 보내 실제 횟수를 확인한다.</summary>
    [Fact]
    public void ChecksAgainWhenItOnlyGuessesWhenTheLimitFrees()
    {
        var limiter = new RateLimiter();
        limiter.Update("search", new RateLimitSnapshot(KakaoRules, [1, 1, 1, 298], 0), Start);
        Assert.Equal(TimeSpan.FromMinutes(10), limiter.TryReserve("search", Start));

        // 그사이에 많이 풀렸으면 바로 이어서 쓴다.
        var later = Start.AddMinutes(10);
        Assert.Equal(TimeSpan.Zero, limiter.TryReserve("search", later));
        limiter.Complete("search", later, later);
        limiter.Update("search", new RateLimitSnapshot(KakaoRules, [1, 1, 1, 250], 0), later);
        Assert.Equal(48, limiter.GetAllowance("search", later, RateLimitRule.LongPeriodSeconds)!.Left);

        // 한도까지 다 찼으면 1시간 막히므로 확인하러 보내지 않는다.
        limiter.Update("search", new RateLimitSnapshot(KakaoRules, [1, 1, 1, 300], 0), later);
        Assert.True(limiter.TryReserve("search", later.AddMinutes(30)) > TimeSpan.FromHours(1));

        // 거래소가 정말 막았으면 그 시간을 지킨다.
        var blocked = new RateLimiter();
        blocked.Update("search", new RateLimitSnapshot(KakaoRules, [1, 1, 1, 298], 3600), Start);
        Assert.Equal(TimeSpan.FromMinutes(60), blocked.TryReserve("search", Start));
    }

    /// <summary>껐다 켜도 언제 보냈는지 알아서, 가장 오래된 것이 풀리는 때를 맞게 센다.</summary>
    [Fact]
    public void RemembersWhenSearchesWereSentAfterRestart()
    {
        var file = Path.Combine(Path.GetTempPath(), "limits-" + Guid.NewGuid().ToString("N"), "requests.json");
        try
        {
            var server = new KakaoServer();
            var limiter = new RateLimiter(file: file, now: Start);
            for (var minute = 0; minute < 298; minute++)
            {
                var now = Start.AddMinutes(minute);
                Assert.Equal(TimeSpan.Zero, limiter.TryReserve("search", now));
                limiter.Complete("search", now, now);
                limiter.Update("search", server.Hit(now), now);
            }

            var restart = Start.AddMinutes(298);
            var again = new RateLimiter(file: file, now: restart);
            Assert.Equal(TimeSpan.FromMinutes(62), again.TryReserve("search", restart));
            Assert.Equal(new RateLimitRule(300, 21600), again.GetAllowance("search", restart)!.Rule);
            Assert.Equal(TimeSpan.Zero, again.TryReserve("search", Start.AddMinutes(360)));

            // 막힌 것도 이어지고, 다 풀린 뒤에 켜면 아무것도 남지 않는다.
            limiter.Block("search", TimeSpan.FromHours(2), restart);
            Assert.Equal(TimeSpan.FromMinutes(119), new RateLimiter(file: file, now: restart.AddMinutes(1)).TryReserve("search", restart.AddMinutes(1)));
            var nextDay = Start.AddDays(1);
            Assert.Equal(300 - 2, new RateLimiter(file: file, now: nextDay).GetAllowance("search", nextDay, RateLimitRule.LongPeriodSeconds)!.Left);

            File.WriteAllText(file, "{ 깨진 파일");
            Assert.Null(new RateLimiter(file: file, now: restart).GetAllowance("search", restart));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }

    [Fact]
    public void LongLimitIsNamedInTheMessage()
    {
        var error = new RateLimitedException(TimeSpan.FromMinutes(100), KakaoRules[3]);
        Assert.Equal("거래소에서 찾을 수 있는 횟수(6시간에 300번)를 다 썼습니다. 1시간 40분 뒤에 다시 시도하세요.", error.Message);
        Assert.Contains("횟수를 다 썼습니다. 4분 뒤", new RateLimitedException(TimeSpan.FromMinutes(4), KakaoRules[2]).Message);
    }

    /// <summary>요청이 닿은 때를 모두 기억하고 창마다 세는 거래소.</summary>
    private sealed class KakaoServer
    {
        private readonly List<DateTimeOffset> hits = [];

        public RateLimitSnapshot Hit(DateTimeOffset now)
        {
            hits.Add(now);
            var counts = KakaoRules.Select(rule => hits.Count(hit => hit > now.AddSeconds(-rule.PeriodSeconds))).ToList();
            Assert.All(KakaoRules.Zip(counts), pair => Assert.True(pair.Second <= pair.First.MaxHits));
            return new RateLimitSnapshot(KakaoRules, counts, 0);
        }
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
