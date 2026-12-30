using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.Core.Trade;

/// <summary>
/// 거래소(trade2) API 호출. 카카오 서버와 해외 서버는 주소만 다르고 형식은 같다.
/// 사용자가 단축키를 한 번 누를 때 검색 1번, 매물 조회 1번만 보낸다. 요청 제한은 넘기기 전에 여기서 기다린다.
/// </summary>
public sealed class TradeApiClient : IDisposable
{
    /// <summary>RequestWait를 받지 않은 요청은 이보다 오래 기다려야 하면 기다리지 않고 알린다.</summary>
    public static readonly TimeSpan MaxAutoWait = TimeSpan.FromSeconds(3);

    /// <summary>시계가 조금 어긋나도 제한이 풀리기 직전에 보내지 않도록 더 기다리는 시간.</summary>
    private static readonly TimeSpan WaitMargin = TimeSpan.FromMilliseconds(250);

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
    private readonly ITradeMember? member;

    public TradeApiClient(
        ServerInfo server,
        string userAgent,
        HttpMessageHandler? handler = null,
        RateLimiter? limiter = null,
        TimeProvider? clock = null,
        Action<string>? log = null,
        ITradeMember? member = null)
    {
        Server = server;
        this.member = member;
        this.limiter = limiter ?? CreateLimiter();
        this.clock = clock ?? TimeProvider.System;
        this.log = log ?? (_ => { });
        http = new HttpClient(handler ?? CreateHandler(this.log));
        http.BaseAddress = server.ApiBase;
        http.Timeout = RequestTimeout;
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public ServerInfo Server { get; }

    /// <summary>거래소가 조건 수를 다시 늘릴 수 있으므로, 거절당한 뒤 이만큼 지나면 원래 조건으로 다시 물어본다.</summary>
    private static readonly TimeSpan QueryLimitLife = TimeSpan.FromHours(1);

    private (int Limit, DateTimeOffset At)? queryLimit;

    /// <summary>로그인한 검색에서 거래소가 받은 가장 큰 점수와 거절한 가장 작은 점수. 로그인했을 때의 제한은 공개되어 있지 않다.</summary>
    private (int Accepted, int Refused, DateTimeOffset At)? memberLimit;

    /// <summary>로그인한 브라우저가 답하지 않으면 이때까지 쓰지 않는다.</summary>
    private DateTimeOffset memberPausedUntil = DateTimeOffset.MinValue;

    private static readonly TimeSpan MemberPause = TimeSpan.FromMinutes(1);

    /// <summary>
    /// 거래소가 받는 검색 조건의 점수(QueryCost). 거절당한 적이 없으면 null.
    /// 로그인한 검색이 거절당했으면 받은 점수와 거절당한 점수의 가운데를 준다. 그래야 몇 번 만에 실제 제한에 가까워진다.
    /// </summary>
    public int? QueryLimit => !CanUseMember ? GuestLimit : KnownMemberLimit is { } known ? (known.Accepted + known.Refused) / 2 : null;

    /// <summary>로그인하지 않은 검색에서 받는 점수. 거절당한 적이 없으면 null.</summary>
    private int? GuestLimit => queryLimit is { } known && clock.GetUtcNow() - known.At < QueryLimitLife ? known.Limit : null;

    private (int Accepted, int Refused, DateTimeOffset At)? KnownMemberLimit =>
        memberLimit is { } known && clock.GetUtcNow() - known.At < QueryLimitLife ? known : null;

    private bool CanUseMember => member is { IsReady: true } && clock.GetUtcNow() >= memberPausedUntil;

    internal void LimitQueries(int limit)
    {
        log($"[거래소] 검색 조건을 {limit}점까지로 줄임");
        queryLimit = (limit, clock.GetUtcNow());
    }

    /// <summary>
    /// 새 요청 제한 장치. 거래소는 인터넷 주소마다 세므로, 설정을 바꿔 이 클라이언트를 다시 만들 때는 쓰던 것을 넘겨준다.
    /// </summary>
    /// <param name="file">보낸 시각을 남길 파일. 껐다 켜도 이어서 센다.</param>
    public static RateLimiter CreateLimiter(string? file = null, DateTimeOffset? now = null, Action<string>? log = null) =>
        // 기준 데이터(data/*)는 프로그램을 켤 때 몇 번만 받으므로 처음부터 막지 않는다.
        new(new Dictionary<string, IReadOnlyList<RateLimitRule>> { [DataKey] = [] }, file, now, log);

    /// <summary>아이템 검색(exchange가 true면 화폐 거래소 검색)을 몇 번 더 할 수 있는지. 아직 모르면 null.</summary>
    public RequestAllowance? GetAllowance(bool exchange = false) => limiter.GetAllowance(exchange ? ExchangeKey : SearchKey, clock.GetUtcNow());

    /// <summary>1시간이 넘는 긴 한도(6시간에 300번)에서 남은 검색 횟수. 아직 모르거나 그런 한도가 없으면 null.</summary>
    public int? LongSearchesLeft => limiter.GetAllowance(SearchKey, clock.GetUtcNow(), RateLimitRule.LongPeriodSeconds)?.Left;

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
        using var response = await SendAsync(DataKey, () => new HttpRequestMessage(HttpMethod.Get, $"data/{kind}"), null, cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary>
    /// 검색한다. 로그인하지 않고도 되는 검색은 늘 로그인 없이 보내고, 조건이 많아 안 되는 것만 로그인한 브라우저로 보낸다.
    /// </summary>
    public async Task<SearchResponse> SearchAsync(string league, JsonObject body, CancellationToken cancellationToken = default, RequestWait? wait = null)
    {
        var cost = QueryCost.Of(body);
        using var response = await SendSearchAsync();
        var result = await ReadAsync<SearchResponse>(response, cancellationToken);
        log($"[거래소] 검색 결과: 전체 {result.Total}개, 받은 id {result.Result.Count}개, 검색 id {result.Id}");
        return result;

        async Task<HttpResponseMessage> SendSearchAsync()
        {
            if (cost > (GuestLimit ?? QueryCost.GuestLimit) && CanUseMember)
            {
                try
                {
                    return await SendAsMemberAsync();
                }
                catch (MemberUnavailableException)
                {
                    // 아래에서 로그인하지 않은 검색으로 보낸다. 조건이 많으면 거절당하고, 부른 쪽이 줄여서 다시 찾는다.
                    memberPausedUntil = clock.GetUtcNow() + MemberPause;
                    log("[거래소] 로그인한 검색을 쓸 수 없어 로그인 없이 찾음");
                }
            }

            if (GuestLimit is { } limit && cost > limit)
            {
                // 거절당할 요청으로 검색 횟수를 쓰지 않는다.
                log($"[거래소] 조건이 많아 보내지 않음 ({cost}점, 거래소가 받는 것은 {limit}점까지)");
                throw new QueryTooComplexException(limit);
            }

            try
            {
                return await SendAsync(SearchKey, CreateRequest, wait, cancellationToken);
            }
            catch (QueryTooComplexException) when (cost > QueryCost.GuestLimit)
            {
                LimitQueries(QueryCost.GuestLimit);
                throw new QueryTooComplexException(QueryCost.GuestLimit);
            }
        }

        async Task<HttpResponseMessage> SendAsMemberAsync()
        {
            var known = KnownMemberLimit;
            if (known is { } limit && cost >= limit.Refused)
            {
                log($"[거래소] 조건이 많아 보내지 않음 ({cost}점, 로그인한 검색도 {limit.Refused}점은 거절당함)");
                throw new QueryTooComplexException(member: true);
            }

            try
            {
                var sent = await SendAsync(SearchKey, CreateRequest, wait, cancellationToken, asMember: true);
                log($"[거래소] 로그인한 검색 {cost}점 받음");
                if (known is { } before && cost > before.Accepted)
                {
                    memberLimit = before with { Accepted = cost };
                }

                return sent;
            }
            catch (TradeApiException ex) when (ex is not RateLimitedException)
            {
                // 로그인이 풀려도 같은 말로 거절하므로, 로그인이 살아 있는지부터 본다.
                if (!await member!.CheckAsync(cancellationToken) || ex is not QueryTooComplexException)
                {
                    throw new MemberUnavailableException();
                }

                log($"[거래소] 로그인한 검색 {cost}점 거절당함");
                var accepted = Math.Min(known?.Accepted ?? QueryCost.GuestLimit, cost - 1);
                memberLimit = (accepted, cost, clock.GetUtcNow());
                throw new QueryTooComplexException(member: true);
            }
        }

        HttpRequestMessage CreateRequest() => Post($"search/{Uri.EscapeDataString(league)}", body);
    }

    /// <summary>로그인한 브라우저로 보내지 못했을 때. 밖으로 나가지 않는다.</summary>
    private sealed class MemberUnavailableException : Exception;

    public async Task<IReadOnlyList<FetchResult>> FetchAsync(string queryId, IReadOnlyList<string> ids, CancellationToken cancellationToken = default, RequestWait? wait = null, IReadOnlyList<string>? totals = null)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        // 거래소는 한 번에 최대 10개까지 조회한다.
        var joined = string.Join(',', ids.Take(10));
        var pseudos = string.Concat((totals ?? []).Select(id => $"&pseudos%5B%5D={Uri.EscapeDataString(id)}"));
        using var response = await SendAsync(
            FetchKey, () => new HttpRequestMessage(HttpMethod.Get, $"fetch/{joined}?query={Uri.EscapeDataString(queryId)}{pseudos}"), wait, cancellationToken);
        var result = await ReadAsync<FetchResponse>(response, cancellationToken);
        return result.Result.Where(item => item is not null).Select(item => item!).ToList();
    }

    public async Task<ExchangeResponse> ExchangeAsync(string league, JsonObject body, CancellationToken cancellationToken = default, RequestWait? wait = null)
    {
        using var response = await SendAsync(ExchangeKey, () => Post($"exchange/{Uri.EscapeDataString(league)}", body), wait, cancellationToken);
        return await ReadAsync<ExchangeResponse>(response, cancellationToken);
    }

    private static HttpRequestMessage Post(string path, JsonObject body) => new(HttpMethod.Post, path)
    {
        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    /// <summary>
    /// 요청을 보낸다. wait를 받았으면 그래도 막혔을 때(브라우저에서 함께 쓴 경우 등) 풀리기를 기다려 한 번 더 보낸다.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(string key, Func<HttpRequestMessage> create, RequestWait? wait, CancellationToken cancellationToken, bool asMember = false)
    {
        try
        {
            return await ReserveAndSendAsync();
        }
        catch (RateLimitedException ex) when (wait is not null && ex.RetryAfter <= RequestWait.Max)
        {
            return await ReserveAndSendAsync();
        }

        async Task<HttpResponseMessage> ReserveAndSendAsync()
        {
            var sentAt = await ReserveAsync(key, wait, cancellationToken);
            using var request = create();
            return await SendOnceAsync(key, sentAt, request, asMember, cancellationToken);
        }
    }

    /// <summary>요청 제한에 자리가 날 때까지 기다린 뒤, 보낸 것으로 적고 그 시각을 돌려준다.</summary>
    private async Task<DateTimeOffset> ReserveAsync(string key, RequestWait? wait, CancellationToken cancellationToken)
    {
        var max = wait is null ? MaxAutoWait : RequestWait.Max;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var now = clock.GetUtcNow();
                var needed = limiter.TryReserve(key, now);
                if (needed == TimeSpan.Zero)
                {
                    return now;
                }

                if (needed > max)
                {
                    throw new RateLimitedException(needed, limiter.GetAllowance(key, now)?.Rule);
                }

                needed += WaitMargin;
                log($"[거래소] 요청 제한을 지키려고 {needed.TotalSeconds:0.#}초 기다림 ({KindName(key)})");
                if (wait is not null)
                {
                    wait.Until = now + needed;
                }

                await Task.Delay(needed, clock, cancellationToken);
            }
        }
        finally
        {
            if (wait is not null)
            {
                wait.Until = null;
            }
        }
    }

    private async Task<HttpResponseMessage> SendOnceAsync(string key, DateTimeOffset sentAt, HttpRequestMessage request, bool asMember, CancellationToken cancellationToken)
    {
        var label = $"{request.Method} {request.RequestUri}{(asMember ? " (로그인)" : string.Empty)}";
        var requestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        log($"[거래소] 요청 {label}{(requestBody is null ? "" : $" 본문 {Shorten(requestBody, 1500)}")}");

        var watch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = asMember
                ? await member!.SendAsync(request, cancellationToken) ?? throw new MemberUnavailableException()
                : await http.SendAsync(request, cancellationToken);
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
        finally
        {
            limiter.Complete(key, sentAt, clock.GetUtcNow());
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
        ExchangeKey => "묶음 판매",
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
            HttpStatusCode.Unauthorized => new LoginRequiredException(),
            _ when message?.Contains("복잡", StringComparison.Ordinal) == true || message?.Contains("too complex", StringComparison.OrdinalIgnoreCase) == true =>
                new QueryTooComplexException(),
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
