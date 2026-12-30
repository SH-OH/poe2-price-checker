using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Poe2PriceChecker.Core.Trade;

/// <summary>거래소 요청 제한 규칙 하나. 예: 10초에 최대 5번.</summary>
public sealed record RateLimitRule(int MaxHits, int PeriodSeconds)
{
    public const int LongPeriodSeconds = 3600;

    /// <summary>6시간에 300번처럼, 다 쓰면 기다리기 어려운 긴 규칙인지.</summary>
    [JsonIgnore]
    public bool IsLong => PeriodSeconds >= LongPeriodSeconds;
}

/// <summary>지금 더 보낼 수 있는 요청 수.</summary>
/// <param name="Left">기다리지 않고 더 보낼 수 있는 횟수.</param>
/// <param name="Rule">그 횟수를 정한 규칙. 예: 5분에 30번.</param>
/// <param name="NextFree">횟수가 다시 하나 늘어날 때까지 남은 시간. 다 차 있으면 0.</param>
public sealed record RequestAllowance(int Left, RateLimitRule Rule, TimeSpan NextFree);

/// <summary>응답 헤더(X-Rate-Limit-*)에서 읽은 규칙과 현재 상태.</summary>
public sealed record RateLimitSnapshot(IReadOnlyList<RateLimitRule> Rules, IReadOnlyList<int> CurrentHits, int RestrictedSeconds);

/// <summary>
/// 거래소 요청 제한을 지키기 위한 장치. GGG 정책에 따라 응답의 X-Rate-Limit-* 헤더를 따르고,
/// 429 응답이면 Retry-After 만큼 기다린다. 요청 종류(검색, 조회, 환전, 데이터)별로 따로 센다.
/// </summary>
public sealed class RateLimiter
{
    // 첫 응답으로 실제 규칙을 받기 전에는 보수적으로 2초에 1번만 보낸다.
    private static readonly RateLimitRule[] DefaultRules = [new(1, 2)];

    /// <summary>
    /// 같은 인터넷 주소로 브라우저에서도 거래소를 쓸 수 있고, 그 횟수는 다음 응답을 받을 때까지 모른다.
    /// 5분에 30번을 넘기면 30분 동안 막히므로(2026-12-26 카카오 거래소 응답 헤더), 횟수가 넉넉한 규칙은 이만큼 남겨 둔다.
    /// </summary>
    private const int Spare = 2;

    private const int SpareFrom = 15;

    /// <summary>
    /// 언제 보냈는지 짐작한 요청 때문에 오래 막혀 있으면 이만큼마다 한 번은 보내 본다. 거래소가 실제로 센 횟수는 응답을 받아야만 알 수 있다.
    /// 마지막으로 들은 횟수로 보아 한도를 넘지 않을 때만 보낸다.
    /// </summary>
    private static readonly TimeSpan ProbeGap = TimeSpan.FromMinutes(10);

    /// <summary>이보다 짧은 규칙은 몇 초만 기다리면 풀리므로 남은 횟수로 보여 주지 않는다.</summary>
    private const int ShownPeriodSeconds = 300;

    private readonly Dictionary<string, Bucket> buckets = new(StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<string, IReadOnlyList<RateLimitRule>> initialRules;
    private readonly Lock gate = new();
    private readonly string? file;
    private readonly Action<string> log;

    /// <param name="initialRules">요청 종류별 첫 규칙. 없으면 2초에 1번.</param>
    /// <param name="file">
    /// 보낸 시각을 남길 파일. 거래소는 여섯 시간 동안 보낸 것까지 세므로, 껐다 켜도 언제 보냈는지 알아야 풀리는 때를 맞게 셀 수 있다.
    /// </param>
    /// <param name="now">파일을 읽는 시각. 이미 풀린 요청을 버리는 데 쓴다.</param>
    public RateLimiter(
        IReadOnlyDictionary<string, IReadOnlyList<RateLimitRule>>? initialRules = null, string? file = null, DateTimeOffset? now = null, Action<string>? log = null)
    {
        this.initialRules = initialRules ?? new Dictionary<string, IReadOnlyList<RateLimitRule>>();
        this.file = file;
        this.log = log ?? (_ => { });
        Load(now ?? DateTimeOffset.UtcNow);
    }

    /// <summary>보낸 요청 하나.</summary>
    /// <param name="At">보낸 시각. 거래소가 알려 준 횟수로 채워 넣은 것은 짐작한 시각이다.</param>
    /// <param name="Pending">아직 답을 받지 못했는지. 거래소가 아직 세지 않았을 수 있다.</param>
    /// <param name="Guessed">시각을 짐작했는지.</param>
    private sealed record Hit(DateTimeOffset At, bool Pending = false, bool Guessed = false);

    /// <summary>가장 긴 규칙에서 거래소가 센 횟수와 그 답을 받은 시각.</summary>
    private sealed record Count(int Hits, DateTimeOffset At);

    private sealed class Bucket(IReadOnlyList<RateLimitRule> rules)
    {
        public IReadOnlyList<RateLimitRule> Rules = rules;
        public bool RulesFromServer;
        public List<Hit> Hits = [];
        public Count? Counted;
        public DateTimeOffset BlockedUntil = DateTimeOffset.MinValue;
    }

    private sealed record SavedBucket(List<RateLimitRule> Rules, List<Hit> Hits, Count? Counted, DateTimeOffset BlockedUntil);

    /// <summary>지금 요청을 보내려면 얼마나 기다려야 하는지 돌려준다.</summary>
    public TimeSpan GetRequiredWait(string key, DateTimeOffset now)
    {
        lock (gate)
        {
            return RequiredWait(GetBucket(key), now);
        }
    }

    private static TimeSpan RequiredWait(Bucket bucket, DateTimeOffset now)
    {
        var wait = bucket.BlockedUntil > now ? bucket.BlockedUntil - now : TimeSpan.Zero;
        var longest = Longest(bucket.Rules);

        foreach (var rule in bucket.Rules)
        {
            var max = Usable(rule);
            var inWindow = InWindow(bucket, rule, now);
            if (inWindow.Count >= max)
            {
                // 창 안에서 가장 오래된 요청이 빠질 때까지 기다린다.
                var release = inWindow[inWindow.Count - max].At + TimeSpan.FromSeconds(rule.PeriodSeconds);
                if (rule.PeriodSeconds == longest && ProbeAt(bucket, rule, inWindow) is { } probe && probe < release)
                {
                    release = probe;
                }

                if (release - now > wait)
                {
                    wait = release - now;
                }
            }
        }

        return wait;
    }

    private static int Longest(IReadOnlyList<RateLimitRule> rules) => rules.Select(rule => rule.PeriodSeconds).DefaultIfEmpty().Max();

    /// <summary>풀리는 때를 짐작만 할 때, 한 번 보내서 확인해 볼 시각. 확인할 필요가 없거나 한도를 넘길 수 있으면 null.</summary>
    private static DateTimeOffset? ProbeAt(Bucket bucket, RateLimitRule rule, List<Hit> inWindow)
    {
        if (rule.PeriodSeconds <= ShownPeriodSeconds || bucket.Counted is not { } counted || !inWindow.Any(hit => hit.Guessed))
        {
            return null;
        }

        var since = inWindow.Where(hit => !hit.Guessed && hit.At > counted.At).ToList();
        var last = since.Count > 0 ? since[^1].At : counted.At;
        return counted.Hits + since.Count < rule.MaxHits ? last + ProbeGap : null;
    }

    private static int Usable(RateLimitRule rule) => rule.MaxHits >= SpareFrom ? rule.MaxHits - Spare : rule.MaxHits;

    private static List<Hit> InWindow(Bucket bucket, RateLimitRule rule, DateTimeOffset now)
    {
        var start = now - TimeSpan.FromSeconds(rule.PeriodSeconds);
        return bucket.Hits.Where(hit => hit.At > start).OrderBy(hit => hit.At).ToList();
    }

    /// <summary>
    /// 지금 보낼 수 있으면 보낸 것으로 적고 0을, 아니면 기다려야 할 시간을 돌려준다.
    /// 확인과 기록을 한 번에 하므로, 동시에 기다리던 요청 둘이 한 자리를 함께 쓰지 않는다.
    /// </summary>
    public TimeSpan TryReserve(string key, DateTimeOffset now)
    {
        lock (gate)
        {
            var bucket = GetBucket(key);
            var wait = RequiredWait(bucket, now);
            if (wait == TimeSpan.Zero)
            {
                Record(bucket, new Hit(now, Pending: true));
            }

            return wait;
        }
    }

    public void RecordHit(string key, DateTimeOffset now)
    {
        lock (gate)
        {
            Record(GetBucket(key), new Hit(now));
        }
    }

    private static void Record(Bucket bucket, Hit hit)
    {
        bucket.Hits.Add(hit);
        var longest = bucket.Rules.Count == 0 ? 60 : Longest(bucket.Rules);
        bucket.Hits.RemoveAll(old => old.At < hit.At - TimeSpan.FromSeconds(longest));
    }

    /// <summary>
    /// 요청이 끝난 시각으로 기록을 옮긴다. 거래소는 요청이 닿은 때부터 세는데 그때를 알 수 없으므로 가장 늦은 때로 친다.
    /// 보낸 시각으로 세면 응답이 느린 날에 우리 시계로는 풀렸는데 거래소에서는 아직인 때가 생겨 막힌다.
    /// </summary>
    public void Complete(string key, DateTimeOffset sentAt, DateTimeOffset now)
    {
        lock (gate)
        {
            var bucket = GetBucket(key);
            if (bucket.Hits.Remove(new Hit(sentAt, Pending: true)))
            {
                bucket.Hits.Add(new Hit(now));
            }
        }
    }

    /// <summary>더 보낼 수 있는 횟수. 아직 거래소가 규칙을 알려 주지 않았으면 null.</summary>
    /// <param name="period">이 초보다 짧은 규칙은 보지 않는다.</param>
    public RequestAllowance? GetAllowance(string key, DateTimeOffset now, int period = ShownPeriodSeconds)
    {
        lock (gate)
        {
            var bucket = GetBucket(key);
            if (!bucket.RulesFromServer)
            {
                return null;
            }

            RequestAllowance? tightest = null;
            var blocked = bucket.BlockedUntil > now;
            foreach (var rule in bucket.Rules.Where(rule => rule.PeriodSeconds >= period))
            {
                var hits = InWindow(bucket, rule, now);
                var left = blocked ? 0 : Math.Max(0, Usable(rule) - hits.Count);
                // 둘 다 찼으면 늦게 풀리는 긴 규칙이 까닭이다.
                if (tightest is null || left < tightest.Left || (left == 0 && !blocked && rule.PeriodSeconds > tightest.Rule.PeriodSeconds))
                {
                    var next = left == 0 ? RequiredWait(bucket, now)
                        : hits.Count > 0 ? hits[0].At + TimeSpan.FromSeconds(rule.PeriodSeconds) - now
                        : TimeSpan.Zero;
                    tightest = new RequestAllowance(left, rule, next);
                }
            }

            return tightest;
        }
    }

    /// <summary>서버가 알려 준 규칙과 상태로 맞춘다.</summary>
    public void Update(string key, RateLimitSnapshot snapshot, DateTimeOffset now)
    {
        lock (gate)
        {
            var bucket = GetBucket(key);
            if (snapshot.Rules.Count > 0)
            {
                bucket.Rules = snapshot.Rules;
                bucket.RulesFromServer = true;
            }

            // 서버가 센 횟수가 더 많으면(다른 프로그램, 브라우저, 껐다 켜기 전의 요청 등) 그만큼 채워 넣는다.
            // 긴 창에만 더 있는 요청은 짧은 창보다 앞서 보낸 것이다. 방금 보낸 것으로 치면 짧은 창까지 꽉 찬 줄 알고 괜히 막는다.
            // 기간이 같은 규칙(IP와 계정)은 많은 쪽을 따른다.
            var shorter = TimeSpan.Zero;
            var longest = Longest(snapshot.Rules);
            foreach (var same in snapshot.Rules.Zip(snapshot.CurrentHits).GroupBy(pair => pair.First.PeriodSeconds, pair => pair.Second).OrderBy(group => group.Key))
            {
                var period = TimeSpan.FromSeconds(same.Key);
                var hits = same.Max();
                var known = bucket.Hits.Count(hit => hit.At > now - period);
                for (var extra = hits - known; extra > 0; extra--)
                {
                    bucket.Hits.Add(new Hit(now - shorter, Guessed: true));
                }

                if (same.Key == longest)
                {
                    // 거래소가 센 것이 더 적으면 우리가 아는 것 가운데 일부는 이미 풀렸다. 그대로 두면 풀린 검색 때문에 계속 막는다.
                    // 시각을 짐작한 것부터, 그다음 오래된 것부터 지운다. 답을 기다리는 것은 거래소가 아직 세지 않았을 수 있어 남긴다.
                    var gone = bucket.Hits.Where(hit => hit.At > now - period && !hit.Pending)
                        .OrderByDescending(hit => hit.Guessed).ThenBy(hit => hit.At).Take(Math.Max(0, known - hits)).ToList();
                    foreach (var hit in gone)
                    {
                        bucket.Hits.Remove(hit);
                    }

                    bucket.Counted = new Count(hits, now);
                }

                shorter = period;
            }

            if (snapshot.RestrictedSeconds > 0)
            {
                Block(bucket, now + TimeSpan.FromSeconds(snapshot.RestrictedSeconds));
            }

            Save();
        }
    }

    public void Block(string key, TimeSpan duration, DateTimeOffset now)
    {
        lock (gate)
        {
            Block(GetBucket(key), now + duration);
            Save();
        }
    }

    private void Load(DateTimeOffset now)
    {
        if (file is null)
        {
            return;
        }

        try
        {
            if (!File.Exists(file) || JsonSerializer.Deserialize<Dictionary<string, SavedBucket>>(File.ReadAllText(file)) is not { } saved)
            {
                return;
            }

            foreach (var (key, old) in saved)
            {
                if (old is not { Rules.Count: > 0, Hits: not null })
                {
                    continue;
                }

                var longest = TimeSpan.FromSeconds(Longest(old.Rules));
                buckets[key] = new Bucket(old.Rules)
                {
                    RulesFromServer = true,
                    // 컴퓨터 시계를 뒤로 돌렸으면 앞날에 보낸 것이 남아 있을 수 있다.
                    Hits = [.. old.Hits.Where(hit => hit.At > now - longest && hit.At <= now).Select(hit => hit with { Pending = false })],
                    Counted = old.Counted is { } counted && counted.At > now - longest && counted.At <= now ? counted : null,
                    BlockedUntil = old.BlockedUntil <= now + longest ? old.BlockedUntil : DateTimeOffset.MinValue,
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // 없어도 거래소가 답할 때마다 횟수를 알려 준다.
            log($"[거래소] 보낸 횟수를 읽지 못함: {ex.Message}");
        }
    }

    private void Save()
    {
        if (file is null)
        {
            return;
        }

        try
        {
            var saved = buckets.Where(pair => pair.Value.RulesFromServer)
                .ToDictionary(pair => pair.Key, pair => new SavedBucket([.. pair.Value.Rules], pair.Value.Hits, pair.Value.Counted, pair.Value.BlockedUntil));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // 쓰는 도중에 꺼져도 앞의 것이 남게 한다.
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(saved));
            File.Move(file + ".new", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[거래소] 보낸 횟수를 저장하지 못함: {ex.Message}");
        }
    }

    private static void Block(Bucket bucket, DateTimeOffset until)
    {
        if (until > bucket.BlockedUntil)
        {
            bucket.BlockedUntil = until;
        }
    }

    private Bucket GetBucket(string key)
    {
        if (!buckets.TryGetValue(key, out var bucket))
        {
            bucket = new Bucket(initialRules.GetValueOrDefault(key) ?? DefaultRules);
            buckets[key] = bucket;
        }

        return bucket;
    }

    /// <summary>
    /// 응답 헤더를 읽는다. 예:
    /// X-Rate-Limit-Rules: Ip
    /// X-Rate-Limit-Ip: 5:10:60,15:60:300
    /// X-Rate-Limit-Ip-State: 1:10:0,1:60:0
    /// </summary>
    public static RateLimitSnapshot? ParseHeaders(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("X-Rate-Limit-Rules", out var ruleNames))
        {
            return null;
        }

        var rules = new List<RateLimitRule>();
        var current = new List<int>();
        var restricted = 0;

        foreach (var name in string.Join(',', ruleNames).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!headers.TryGetValues($"X-Rate-Limit-{name}", out var limitValues)
                || !headers.TryGetValues($"X-Rate-Limit-{name}-State", out var stateValues))
            {
                continue;
            }

            var limits = ParseTriples(string.Join(',', limitValues));
            var states = ParseTriples(string.Join(',', stateValues));
            for (var i = 0; i < limits.Count; i++)
            {
                rules.Add(new RateLimitRule(limits[i].A, limits[i].B));
                current.Add(i < states.Count ? states[i].A : 0);
                if (i < states.Count && states[i].C > restricted)
                {
                    restricted = states[i].C;
                }
            }
        }

        return new RateLimitSnapshot(rules, current, restricted);
    }

    private static List<(int A, int B, int C)> ParseTriples(string value)
    {
        var result = new List<(int, int, int)>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var numbers = part.Split(':');
            if (numbers.Length == 3
                && int.TryParse(numbers[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var a)
                && int.TryParse(numbers[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var b)
                && int.TryParse(numbers[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var c))
            {
                result.Add((a, b, c));
            }
        }

        return result;
    }
}
