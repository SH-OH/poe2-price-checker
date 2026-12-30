using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>거래소 페이지 안에서 돌리는 스크립트와 그 답.</summary>
public sealed class TradeLoginTests
{
    private static string Answer(string value) => new JsonObject { ["result"] = new JsonObject { ["type"] = "string", ["value"] = value } }.ToJsonString();

    [Theory]
    [InlineData("https://poe.kakaogames.com/trade2", true)]
    [InlineData("https://poe.kakaogames.com/trade2/search/poe2/Standard", true)]
    [InlineData("https://poe.kakaogames.com/login/kakao?redir=%2Ftrade2", false)]
    [InlineData("https://poe.kakaogames.com/trade2x", false)]
    [InlineData("https://accounts.kakao.com/trade2", false)]
    public void KnowsTheTradePage(string address, bool expected) => Assert.Equal(expected, TradeLoginPages.IsTradePage(new Uri(address)));

    [Theory]
    [InlineData("in", TradeLoginState.LoggedIn)]
    [InlineData("out", TradeLoginState.LoggedOut)]
    [InlineData("?", TradeLoginState.Unknown)]
    public void ReadsTheLoginState(string value, TradeLoginState expected) => Assert.Equal(expected, TradeLoginPages.ParseCheck(Answer(value)));

    [Theory]
    [InlineData("""{"result":{"type":"object"},"exceptionDetails":{"text":"Uncaught (in promise)"}}""")]
    [InlineData("""{"result":{"type":"undefined"}}""")]
    [InlineData("[]")]
    [InlineData("")]
    public void TreatsBrokenAnswersAsUnknown(string evaluation)
    {
        Assert.Equal(TradeLoginState.Unknown, TradeLoginPages.ParseCheck(evaluation));
        Assert.Null(TradeLoginPages.ParseReply(evaluation));
    }

    /// <summary>검색 조건에 따옴표나 줄바꿈이 있어도 스크립트가 깨지지 않는다.</summary>
    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(false, 3, true)]
    [InlineData(false, 60, false)]
    public void KeepsTheLoginForThirtyDays(bool isSession, int daysLeft, bool changes)
    {
        var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        var expires = isSession ? DateTime.MinValue : now.AddDays(daysLeft);
        Assert.Equal(changes ? now.AddDays(30) : null, TradeLoginPages.NewExpiry(isSession, expires, now));
    }

    [Fact]
    public void KeepsTheBodyInsideTheScript()
    {
        const string Body = "{\"query\":{\"term\":\"'\\\"\\n</script>`${1}\"}}";
        var script = TradeLoginPages.RequestScript(new Uri("https://poe.kakaogames.com/api/trade2/search/Conquerors%20of%20Wraeclast"), "POST", Body);
        Assert.StartsWith("fetch(\"/api/trade2/search/Conquerors%20of%20Wraeclast\",{", script);
        var options = script[(script.IndexOf(",{", StringComparison.Ordinal) + 1)..script.IndexOf(").then(", StringComparison.Ordinal)];
        Assert.Equal(Body, JsonDocument.Parse(options).RootElement.GetProperty("body").GetString());
    }

    [Theory]
    [InlineData("https://example.com/api/trade2/search/Standard")]
    [InlineData("http://poe.kakaogames.com/api/trade2/search/Standard")]
    public void SendsNowhereElse(string address) =>
        Assert.Throws<ArgumentException>(() => TradeLoginPages.RequestScript(new Uri(address), "GET", null));

    [Fact]
    public async Task TurnsTheAnswerIntoAResponse()
    {
        var value = """{"status":400,"headers":[["content-type","application/json"],["content-length","3"],["x-rate-limit-rules","Account,Ip"],["x-rate-limit-account","3:5:60"],["x-rate-limit-account-state","1:5:0"],["x-rate-limit-ip","5:10:60"],["x-rate-limit-ip-state","2:10:0"]],"body":"{\"error\":{\"message\":\"쿼리\"}}"}""";
        using var response = TradeLoginPages.ParseReply(Answer(value))!;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("""{"error":{"message":"쿼리"}}""", await response.Content.ReadAsStringAsync());
        var limits = RateLimiter.ParseHeaders(response.Headers)!;
        Assert.Equal([new RateLimitRule(3, 5), new RateLimitRule(5, 10)], limits.Rules);
        Assert.Equal([1, 2], limits.CurrentHits);
    }
}
