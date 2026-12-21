using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Poe2PriceChecker.Core.Trade;

/// <summary>
/// 거래소(trade2) API 호출. 카카오 서버와 해외 서버는 주소만 다르고 형식은 같다.
/// 사용자가 단축키를 한 번 누를 때 검색 1번, 매물 조회 1번만 보낸다.
/// </summary>
public sealed class TradeApiClient : IDisposable
{
    /// <summary>이보다 오래 기다려야 하면 기다리지 않고 사용자에게 알린다.</summary>
    public static readonly TimeSpan MaxAutoWait = TimeSpan.FromSeconds(3);

    private const string SearchKey = "search";
    private const string FetchKey = "fetch";
    private const string ExchangeKey = "exchange";
    private const string DataKey = "data";

    private readonly HttpClient http;
    private readonly RateLimiter limiter;
    private readonly TimeProvider clock;

    public TradeApiClient(ServerInfo server, string userAgent, HttpMessageHandler? handler = null, RateLimiter? limiter = null, TimeProvider? clock = null)
    {
        Server = server;
        // 기준 데이터(data/*)는 프로그램을 켤 때 몇 번만 받으므로 처음부터 막지 않는다.
        this.limiter = limiter ?? new RateLimiter(new Dictionary<string, IReadOnlyList<RateLimitRule>> { [DataKey] = [] });
        this.clock = clock ?? TimeProvider.System;
        http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.BaseAddress = server.ApiBase;
        http.Timeout = TimeSpan.FromSeconds(15);
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public ServerInfo Server { get; }

    public async Task<IReadOnlyList<TradeLeague>> GetLeaguesAsync(CancellationToken cancellationToken = default)
    {
        var json = await GetDataJsonAsync("leagues", cancellationToken);
        using var document = JsonDocument.Parse(json);
        var leagues = document.RootElement.GetProperty("result").Deserialize<List<TradeLeague>>() ?? [];
        return leagues.Where(league => league.Realm is null or "poe2").ToList();
    }

    /// <summary>data/stats, data/items, data/static, data/leagues 응답 원문을 받는다.</summary>
    public async Task<string> GetDataJsonAsync(string kind, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"data/{kind}");
        using var response = await SendAsync(DataKey, request, cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public async Task<SearchResponse> SearchAsync(string league, JsonObject body, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"search/{Uri.EscapeDataString(league)}")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var response = await SendAsync(SearchKey, request, cancellationToken);
        return await ReadAsync<SearchResponse>(response, cancellationToken);
    }

    public async Task<IReadOnlyList<FetchResult>> FetchAsync(string queryId, IReadOnlyList<string> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        // 거래소는 한 번에 최대 10개까지 조회한다.
        var joined = string.Join(',', ids.Take(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"fetch/{joined}?query={Uri.EscapeDataString(queryId)}");
        using var response = await SendAsync(FetchKey, request, cancellationToken);
        var result = await ReadAsync<FetchResponse>(response, cancellationToken);
        return result.Result.Where(item => item is not null).Select(item => item!).ToList();
    }

    public async Task<ExchangeResponse> ExchangeAsync(string league, JsonObject body, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"exchange/{Uri.EscapeDataString(league)}")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var response = await SendAsync(ExchangeKey, request, cancellationToken);
        return await ReadAsync<ExchangeResponse>(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(string key, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var wait = limiter.GetRequiredWait(key, clock.GetUtcNow());
        if (wait > MaxAutoWait)
        {
            throw new RateLimitedException(wait);
        }

        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, clock, cancellationToken);
        }

        limiter.RecordHit(key, clock.GetUtcNow());

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TradeApiException("거래소 응답이 너무 늦습니다. 잠시 뒤 다시 시도하세요.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new TradeApiException($"거래소({Server.Host})에 연결하지 못했습니다: {ex.Message}", ex);
        }

        var now = clock.GetUtcNow();
        if (RateLimiter.ParseHeaders(response.Headers) is { } snapshot)
        {
            limiter.Update(key, snapshot, now);
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60);
            limiter.Block(key, retryAfter, now);
            response.Dispose();
            throw new RateLimitedException(retryAfter);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            throw await CreateErrorAsync(response, cancellationToken);
        }
    }

    private async Task<TradeApiException> CreateErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        string? message = null;
        try
        {
            message = JsonSerializer.Deserialize<TradeErrorResponse>(body)?.Error?.Message;
        }
        catch (JsonException)
        {
            // HTML 오류 페이지 등은 아래 기본 문구를 쓴다.
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Forbidden => new TradeApiException(
                $"거래소({Server.Host})가 요청을 막았습니다 (403). 브라우저에서 거래소 페이지를 한 번 열어 보안 확인을 통과한 뒤 다시 시도하세요."),
            HttpStatusCode.Unauthorized => new TradeApiException("거래소 로그인이 필요합니다 (401)."),
            _ => new TradeApiException(message is null
                ? $"거래소 요청이 실패했습니다 ({(int)response.StatusCode})."
                : $"거래소 오류: {message}"),
        };
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var error = JsonSerializer.Deserialize<TradeErrorResponse>(body)?.Error;
            if (error is not null)
            {
                throw new TradeApiException($"거래소 오류: {error.Message}");
            }

            return JsonSerializer.Deserialize<T>(body) ?? throw new TradeApiException("거래소 응답을 읽지 못했습니다.");
        }
        catch (JsonException ex)
        {
            throw new TradeApiException("거래소 응답 형식이 예상과 다릅니다.", ex);
        }
    }

    public void Dispose() => http.Dispose();
}
