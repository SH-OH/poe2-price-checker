using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Poe2PriceChecker.Core.Trade;

/// <summary>
/// 거래소에 로그인한 브라우저를 거쳐 요청을 보내는 길. 로그인하지 않은 검색이 쓸 수 있는 조건 수를 넘는 검색에만 쓴다.
/// </summary>
public interface ITradeMember
{
    /// <summary>로그인되어 있어 지금 보낼 수 있는지.</summary>
    bool IsReady { get; }

    /// <summary>로그인한 상태로 보낸다. 브라우저에 문제가 있어 보내지 못했으면 null.</summary>
    Task<HttpResponseMessage?> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken);

    /// <summary>거래소에 로그인이 살아 있는지 다시 물어본다. 풀렸으면 IsReady도 false가 된다.</summary>
    Task<bool> CheckAsync(CancellationToken cancellationToken);
}

/// <summary>거래소 로그인 상태.</summary>
public enum TradeLoginState
{
    /// <summary>로그인되어 있다.</summary>
    LoggedIn,

    /// <summary>로그인되어 있지 않다.</summary>
    LoggedOut,

    /// <summary>연결 문제 등으로 알 수 없다.</summary>
    Unknown,
}

/// <summary>
/// 카카오 거래소에 로그인한 브라우저 안에서 돌리는 스크립트와 그 답을 읽는 법.
/// 요청은 거래소 페이지 안에서 보내므로 이 프로그램은 로그인 값(쿠키)을 몰라도 된다.
/// </summary>
public static class TradeLoginPages
{
    public const string Host = "poe.kakaogames.com";

    /// <summary>로그인해야 볼 수 있는 거래소 첫 화면. 로그인하지 않았으면 거래소가 로그인 화면으로 보낸다.</summary>
    public const string TradeUrl = $"https://{Host}/trade2";

    /// <summary>요청만 보낼 때 열어 두는 가벼운 페이지. 거래소와 주소가 같아야 로그인한 요청으로 받아 준다.</summary>
    public const string QuietUrl = $"https://{Host}/robots.txt";

    /// <summary>로그인 상태를 담은 쿠키 이름.</summary>
    public const string CookieName = "POESESSID";

    /// <summary>로그인을 확인한 날부터 이 PC에 로그인을 남겨 두는 기간.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    /// <summary>
    /// 쿠키에 새로 붙일 기한(UTC). 거래소가 이미 더 길게 정해 두었으면 null.
    /// 거래소는 기한 없는 쿠키를 줘서(2026-12-30 확인) 그대로 두면 브라우저를 끌 때 로그인이 지워진다.
    /// </summary>
    public static DateTime? NewExpiry(bool isSession, DateTime expires, DateTime now) =>
        isSession || expires < now + KeepFor ? now + KeepFor : null;

    /// <summary>거래소 화면까지 왔는지. 로그인하지 않으면 이 화면에 오지 못한다.</summary>
    public static bool IsTradePage(Uri uri) =>
        uri.Host == Host && (uri.AbsolutePath == "/trade2" || uri.AbsolutePath.StartsWith("/trade2/", StringComparison.Ordinal));

    /// <summary>
    /// 로그인 상태를 묻는 스크립트. 로그인하지 않았으면 거래소 첫 화면이 다른 주소로 보내고(2026-12-30 확인),
    /// 스크립트에는 그 답이 opaqueredirect로 보인다.
    /// </summary>
    public const string CheckScript =
        "fetch('/trade2',{redirect:'manual',credentials:'same-origin',cache:'no-store'}).then(r=>r.type==='opaqueredirect'?'out':r.ok?'in':'?')";

    public static TradeLoginState ParseCheck(string evaluation) => ReadValue(evaluation) switch
    {
        "in" => TradeLoginState.LoggedIn,
        "out" => TradeLoginState.LoggedOut,
        _ => TradeLoginState.Unknown,
    };

    /// <summary>거래소 요청 하나를 페이지 안에서 보내고 상태, 헤더, 본문을 돌려주는 스크립트.</summary>
    public static string RequestScript(Uri address, string method, string? body)
    {
        if (address.Scheme != Uri.UriSchemeHttps || address.Host != Host)
        {
            throw new ArgumentException($"카카오 거래소 주소가 아닙니다: {address.Host}", nameof(address));
        }

        var options = new JsonObject { ["method"] = method, ["credentials"] = "same-origin" };
        if (body is not null)
        {
            options["headers"] = new JsonObject { ["Content-Type"] = "application/json" };
            options["body"] = body;
        }

        return $"fetch({JsonSerializer.Serialize(address.PathAndQuery)},{options.ToJsonString()})"
            + ".then(async r=>JSON.stringify({status:r.status,headers:[...r.headers],body:await r.text()}))";
    }

    /// <summary>스크립트의 답을 보통 응답처럼 바꾼다. 읽을 수 없으면 null.</summary>
    public static HttpResponseMessage? ParseReply(string evaluation)
    {
        if (ReadValue(evaluation) is not { } value)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            var status = root.GetProperty("status").GetInt32();
            if (status is < 100 or > 599)
            {
                return null;
            }

            var response = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(root.GetProperty("body").GetString() ?? string.Empty, Encoding.UTF8, "application/json"),
            };
            foreach (var header in root.GetProperty("headers").EnumerateArray())
            {
                // 본문 길이나 압축처럼 이미 풀린 본문과 맞지 않는 헤더는 여기에 들어가지 않는다.
                response.Headers.TryAddWithoutValidation(header[0].GetString()!, header[1].GetString());
            }

            return response;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>개발자 도구 명령 Runtime.evaluate에 줄 값. 답이 올 때까지 기다렸다가 받는다.</summary>
    public static string Evaluation(string script) => new JsonObject
    {
        ["expression"] = script,
        ["awaitPromise"] = true,
        ["returnByValue"] = true,
    }.ToJsonString();

    /// <summary>Runtime.evaluate의 답에서 글자 값을 꺼낸다. 스크립트가 실패했으면 null.</summary>
    private static string? ReadValue(string evaluation)
    {
        try
        {
            var root = JsonNode.Parse(evaluation);
            return root?["exceptionDetails"] is null && root?["result"]?["value"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
