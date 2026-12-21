using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Poe2PriceChecker.Core.Trade;

/// <summary>진단 결과 한 줄.</summary>
public sealed record DiagnosticResult(string Variant, string Request, int? Status, long Milliseconds, string? Note);

/// <summary>
/// 거래소 요청이 왜 느린지 가르기 위해, 같은 요청을 보내는 방식(User-Agent, HTTP 버전)만 바꿔 시간을 잰다.
/// 사용자가 메뉴에서 직접 누를 때만 실행한다. 검색은 요청 제한을 넘지 않게 간격을 두고 4번만 보낸다.
/// </summary>
public static class TradeDiagnostics
{
    /// <summary>브라우저와 같은 User-Agent. Sidekick, Exiled Exchange 2도 브라우저 User-Agent로 거래소에 요청한다.</summary>
    public const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";

    private static readonly TimeSpan SearchGap = TimeSpan.FromSeconds(2.5);

    private sealed record Variant(string Name, bool Browser, Version HttpVersion);

    private static readonly Variant[] Variants =
    [
        new("A 지금 방식 (프로그램 UA, HTTP/1.1)", false, HttpVersion.Version11),
        new("B 브라우저 UA, HTTP/1.1", true, HttpVersion.Version11),
        new("C 프로그램 UA, HTTP/2", false, HttpVersion.Version20),
        new("D 브라우저 UA, HTTP/2", true, HttpVersion.Version20),
    ];

    public static async Task<IReadOnlyList<DiagnosticResult>> RunAsync(
        ServerInfo server,
        string userAgent,
        string league,
        JsonObject searchBody,
        Action<string> log,
        CancellationToken cancellationToken = default)
    {
        var results = new List<DiagnosticResult>();
        log($"[진단] 시작: {server.Host}, 리그 {league}, 검색 본문 {searchBody.ToJsonString()}");

        foreach (var variant in Variants)
        {
            results.Add(await MeasureAsync(server, userAgent, variant, HttpMethod.Get, "data/leagues", null, league, log, cancellationToken));
        }

        foreach (var variant in Variants)
        {
            await Task.Delay(SearchGap, cancellationToken);
            results.Add(await MeasureAsync(
                server, userAgent, variant, HttpMethod.Post, $"search/{Uri.EscapeDataString(league)}", searchBody.ToJsonString(), league, log, cancellationToken));
        }

        log("[진단] 끝");
        return results;
    }

    private static async Task<DiagnosticResult> MeasureAsync(
        ServerInfo server,
        string userAgent,
        Variant variant,
        HttpMethod method,
        string path,
        string? body,
        string league,
        Action<string> log,
        CancellationToken cancellationToken)
    {
        using var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, UseCookies = false };
        using var http = new HttpClient(handler) { BaseAddress = server.ApiBase, Timeout = TimeSpan.FromSeconds(45) };
        using var request = new HttpRequestMessage(method, path)
        {
            Version = variant.HttpVersion,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (variant.Browser)
        {
            request.Headers.UserAgent.ParseAdd(BrowserUserAgent);
            request.Headers.AcceptLanguage.ParseAdd("ko-KR,ko;q=0.9,en-US;q=0.8,en;q=0.7");
            request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
            request.Headers.TryAddWithoutValidation("Origin", $"https://{server.Host}");
            request.Headers.Referrer = new Uri($"https://{server.Host}/trade2/search/poe2/{Uri.EscapeDataString(league)}");
        }
        else
        {
            request.Headers.UserAgent.ParseAdd(userAgent);
        }

        var label = $"{method} {path}";
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var headersAt = watch.ElapsedMilliseconds;
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var total = watch.ElapsedMilliseconds;
            var headers = string.Join(" ", response.Headers.Concat(response.Content.Headers)
                .Select(header => $"{header.Key}={string.Join(",", header.Value)}"));
            log($"[진단] {variant.Name} | {label} → {(int)response.StatusCode} HTTP/{response.Version}, 헤더까지 {headersAt}ms, 본문까지 {total}ms, 본문 {content.Length}자 | {headers}");
            return new DiagnosticResult(variant.Name, label, (int)response.StatusCode, total, $"HTTP/{response.Version}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            log($"[진단] {variant.Name} | {label} → 실패 {watch.ElapsedMilliseconds}ms: {ex.Message}");
            return new DiagnosticResult(variant.Name, label, null, watch.ElapsedMilliseconds, ex.Message);
        }
    }
}
