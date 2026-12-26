using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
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

    /// <summary>거래소 검색은 조건이 많으면 서버에서 오래 걸릴 수 있어 넉넉히 기다린다.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>주소 하나에 연결을 시도하는 최대 시간. 넘으면 다음 주소(IPv4/IPv6)로 넘어간다.</summary>
    private static readonly TimeSpan ConnectAttemptTimeout = TimeSpan.FromSeconds(5);

    private static readonly string[] LoggedHeaders =
    [
        "X-Rate-Limit-Policy", "X-Rate-Limit-Rules", "X-Rate-Limit-Ip", "X-Rate-Limit-Ip-State",
        "X-Rate-Limit-Account", "X-Rate-Limit-Account-State", "Retry-After", "Server", "CF-RAY", "CF-Cache-Status",
    ];

    private readonly HttpClient http;
    private readonly RateLimiter limiter;
    private readonly TimeProvider clock;
    private readonly Action<string> log;

    public TradeApiClient(
        ServerInfo server,
        string userAgent,
        HttpMessageHandler? handler = null,
        RateLimiter? limiter = null,
        TimeProvider? clock = null,
        Action<string>? log = null)
    {
        Server = server;
        // 기준 데이터(data/*)는 프로그램을 켤 때 몇 번만 받으므로 처음부터 막지 않는다.
        this.limiter = limiter ?? new RateLimiter(new Dictionary<string, IReadOnlyList<RateLimitRule>> { [DataKey] = [] });
        this.clock = clock ?? TimeProvider.System;
        this.log = log ?? (_ => { });
        http = new HttpClient(handler ?? CreateHandler(this.log));
        http.BaseAddress = server.ApiBase;
        http.Timeout = RequestTimeout;
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public ServerInfo Server { get; }

    /// <summary>
    /// 연결 과정을 기록하고, 주소마다 연결 시간을 제한하는 기본 핸들러.
    /// IPv6 경로가 막힌 PC에서 연결이 오래 멈추는 일을 피하려고 IPv4 주소부터 시도한다.
    /// </summary>
    private static SocketsHttpHandler CreateHandler(Action<string> log) => new()
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = async (context, cancellationToken) =>
        {
            var endPoint = context.DnsEndPoint;
            var watch = Stopwatch.StartNew();
            var addresses = await Dns.GetHostAddressesAsync(endPoint.Host, cancellationToken);
            log($"[연결] {endPoint.Host}:{endPoint.Port} 주소 {string.Join(", ", addresses.Select(a => a.ToString()))} (DNS {watch.ElapsedMilliseconds}ms)");

            foreach (var address in addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                var attempt = Stopwatch.StartNew();
                using var attemptCancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptCancel.CancelAfter(ConnectAttemptTimeout);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, endPoint.Port), attemptCancel.Token);
                    log($"[연결] {address} 연결 성공 ({attempt.ElapsedMilliseconds}ms)");
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    socket.Dispose();
                    log($"[연결] {address} 연결 실패 ({attempt.ElapsedMilliseconds}ms): {ex.Message}");
                }
            }

            throw new HttpRequestException($"{endPoint.Host}의 어떤 주소에도 연결하지 못했습니다.");
        },
    };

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
        var result = await ReadAsync<SearchResponse>(response, cancellationToken);
        log($"[거래소] 검색 결과: 전체 {result.Total}개, 받은 id {result.Result.Count}개, 검색 id {result.Id}");
        return result;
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

        var label = $"{request.Method} {request.RequestUri}";
        var requestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        log($"[거래소] 요청 {label}{(wait > TimeSpan.Zero ? $" (요청 제한으로 {wait.TotalMilliseconds:0}ms 기다림)" : "")}{(requestBody is null ? "" : $" 본문 {Shorten(requestBody, 1500)}")}");

        var watch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            log($"[거래소] 응답 없음 {label} ({watch.ElapsedMilliseconds}ms)");
            throw new TradeApiException(
                $"거래소({Server.Host})가 {RequestTimeout.TotalSeconds:0}초 안에 응답하지 않았습니다 ({KindName(key)}). 잠시 뒤 다시 시도하세요.", ex);
        }
        catch (HttpRequestException ex)
        {
            log($"[거래소] 연결 오류 {label} ({watch.ElapsedMilliseconds}ms): {ex}");
            throw new TradeApiException($"거래소({Server.Host})에 연결하지 못했습니다: {ex.Message}", ex);
        }

        log($"[거래소] 응답 {(int)response.StatusCode} {label} ({watch.ElapsedMilliseconds}ms, HTTP/{response.Version}) {DescribeHeaders(response)}");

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

    private static string KindName(string key) => key switch
    {
        SearchKey => "검색",
        FetchKey => "매물 조회",
        ExchangeKey => "화폐 거래소",
        _ => "기준 데이터",
    };

    private static string DescribeHeaders(HttpResponseMessage response)
    {
        var parts = new List<string>();
        foreach (var name in LoggedHeaders)
        {
            if (response.Headers.TryGetValues(name, out var values))
            {
                parts.Add($"{name}={string.Join(",", values)}");
            }
        }

        if (response.Content.Headers.ContentType is { } type)
        {
            parts.Add($"Content-Type={type.MediaType}");
        }

        return string.Join(" ", parts);
    }

    private static string Shorten(string value, int max) =>
        value.Length <= max ? value : value[..max] + $"…(총 {value.Length}자)";

    private async Task<TradeApiException> CreateErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        log($"[거래소] 오류 응답 본문 {(int)response.StatusCode}: {Shorten(body.ReplaceLineEndings(" "), 500)}");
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
            _ when message?.Contains("복잡", StringComparison.Ordinal) == true || message?.Contains("too complex", StringComparison.OrdinalIgnoreCase) == true =>
                new TradeApiException("조건이 너무 많아 거래소가 받지 않았습니다. 필터나 옵션 조건을 줄여 주세요."),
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
