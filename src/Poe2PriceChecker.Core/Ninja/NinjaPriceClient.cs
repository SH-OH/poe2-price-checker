using System.Text.Json;
using System.Text.Json.Serialization;

namespace Poe2PriceChecker.Core.Ninja;

/// <summary>시세표에서 찾은 참고 시세. FetchedAt은 시세표를 받은 시각이다.</summary>
public sealed record NinjaReference(double Value, string CurrencyId, DateTimeOffset FetchedAt);

/// <summary>
/// 시세표 한 줄. Value는 CurrencyId 화폐 기준 가격이다.
/// Name, Icon, Change, Trend는 시세표 화면에서 쓰는 정보로, 영어 이름, 아이콘 주소, 최근 7일 변동(%),
/// 그 7일 동안의 변동(%, 7일 전 가격 기준, 오래된 것부터)이다. Trend는 화폐류에만 있다.
/// </summary>
public sealed record PriceEntry(double Value, string CurrencyId, string? Name = null, string? Icon = null, double? Change = null, IReadOnlyList<double>? Trend = null);

/// <summary>시세표 화면에 보여 줄 한 줄.</summary>
public sealed record CurrencyRow(string Id, string Type, string EnglishName, string? Icon, double ExaltedValue, double DivineValue, double? Change, IReadOnlyList<double>? Trend = null);

/// <summary>
/// 디스크에 저장하는 시세표. 종류(Currency, UniqueArmours 등)별로 이름이나 거래소 id → 가격을 담는다.
/// poe.ninja 원본에서 가격과 화면에 쓰는 것만 남겨 작게 유지한다.
/// </summary>
public sealed class PriceTable
{
    /// <summary>파일에 담는 것이 바뀌면 올린다. 2: 7일 흐름(Trend)을 넣음.</summary>
    public const int CurrentVersion = 2;

    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("league")] public string League { get; set; } = string.Empty;
    [JsonPropertyName("fetchedAt")] public DateTimeOffset FetchedAt { get; set; }
    [JsonPropertyName("types")] public Dictionary<string, Dictionary<string, PriceEntry>> Types { get; set; } = new(StringComparer.Ordinal);

    /// <summary>기준 화폐(디바인) 1개가 다른 화폐 몇 개인지. 예: exalted → 300.</summary>
    [JsonPropertyName("rates")] public Dictionary<string, double> Rates { get; set; } = new(StringComparer.Ordinal);

    /// <summary>기준 화폐(디바인, 엑잘티드, 카오스)의 이름과 아이콘. 값은 쓰지 않는다.</summary>
    [JsonPropertyName("coreItems")] public Dictionary<string, PriceEntry> CoreItems { get; set; } = new(StringComparer.Ordinal);

    /// <summary>1 디바인보다 싸면 엑잘티드 오브 기준으로 바꿔 읽기 쉽게 한다.</summary>
    public NinjaReference ToReference(PriceEntry entry)
    {
        if (entry.Value < 1 && entry.CurrencyId != "exalted" && Rates.TryGetValue("exalted", out var exaltedPerUnit) && exaltedPerUnit > 0)
        {
            return new NinjaReference(entry.Value * exaltedPerUnit, "exalted", FetchedAt);
        }

        return new NinjaReference(entry.Value, entry.CurrencyId, FetchedAt);
    }
}

/// <summary>
/// poe.ninja POE2 경제 API(비공식)로 만든 시세표. 해외 서버 평균이지만 카카오 거래소에도 해외 판매자의 매물이 함께 나와
/// 값이 이어져 있으므로(2026-12-26 비싼 고유 아이템 4개를 견줘 확인), 두 서버 모두에서 거래소에 묻기 전에 먼저 보여 준다.
/// 시세표는 파일로 저장해 프로그램을 다시 켜도 바로 쓰고, 30분이 지나면 뒤에서 새로 받는다.
/// 조회는 메모리에서만 하므로 단축키를 누를 때 poe.ninja에 요청하지 않는다.
/// </summary>
public sealed class NinjaPriceClient : IDisposable
{
    /// <summary>이 시간이 지나면 시세표를 새로 받는다. poe.ninja는 약 1시간마다 갱신된다.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(30);

    /// <summary>받기에 실패하면 이만큼 기다렸다 다시 시도한다.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    /// <summary>최근 이 시간 안에 시세 확인을 쓴 경우에만 주기적으로 새로 받는다.</summary>
    public static readonly TimeSpan InterestSpan = TimeSpan.FromHours(1);

    /// <summary>환전 시세 종류. poe.ninja 문서와 화면에 나오는 이름이다.</summary>
    public static readonly string[] ExchangeTypes =
    [
        "Currency", "Fragments", "Runes", "Essences", "SoulCores", "Idols", "Ritual", "Expedition",
        "Delirium", "Breach", "Abyss", "UncutGems", "LineageSupportGems", "Verisium", "Forgemarks",
    ];

    private static readonly Dictionary<string, string> UniqueTypeByCategory = new(StringComparer.Ordinal)
    {
        ["accessory"] = "UniqueAccessories",
        ["armour"] = "UniqueArmours",
        ["weapon"] = "UniqueWeapons",
        ["jewel"] = "UniqueJewels",
        ["flask"] = "UniqueFlasks",
        ["sanctum"] = "UniqueSanctumRelics",
        ["map"] = "UniqueTablets",
    };

    private static readonly JsonSerializerOptions FileJson = new() { WriteIndented = false };

    private readonly HttpClient http;
    private readonly TimeProvider clock;
    private readonly string directory;
    private readonly Action<string> log;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ITimer? timer;
    private PriceTable? table;
    private string? league;
    private DateTimeOffset lastAttempt = DateTimeOffset.MinValue;
    private DateTimeOffset lastInterest;
    private Task? refreshing;

    public NinjaPriceClient(
        string userAgent,
        string cacheRoot,
        HttpMessageHandler? handler = null,
        TimeProvider? clock = null,
        Action<string>? log = null,
        bool periodicRefresh = true)
    {
        this.clock = clock ?? TimeProvider.System;
        this.log = log ?? (_ => { });
        directory = Path.Combine(cacheRoot, "international");
        lastInterest = this.clock.GetUtcNow();
        http = new HttpClient(handler ?? new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All });
        http.BaseAddress = new Uri("https://poe.ninja/poe2/api/economy/");
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        if (periodicRefresh)
        {
            timer = this.clock.CreateTimer(_ => OnTimer(), null, RefreshAfter, RefreshAfter);
        }
    }

    /// <summary>지금 들고 있는 시세표. 없으면 null.</summary>
    public PriceTable? Table => table;

    /// <summary>리그를 정하고 저장된 시세표를 읽는다. 오래됐으면 뒤에서 새로 받기 시작한다.</summary>
    public void Use(string leagueName)
    {
        league = leagueName;
        table = LoadFromDisk(leagueName);
        log(table is null
            ? $"[시세표] 저장된 시세표 없음 ({leagueName})"
            : $"[시세표] 저장된 시세표 읽음 ({leagueName}, {table.FetchedAt.ToLocalTime():yyyy-MM-dd HH:mm} 기준, {table.Types.Sum(type => type.Value.Count)}개 품목)");
        RefreshInBackgroundIfStale();
    }

    /// <summary>환전 아이템(거래소 화폐 id 기준)의 시세. 엑잘티드는 디바인으로, 나머지는 엑잘티드나 디바인으로 매긴다.</summary>
    public NinjaReference? FindExchange(string tradeId)
    {
        MarkInterest();
        var current = table;
        if (current is null)
        {
            return null;
        }

        // 값을 매기는 화폐 자신은 서로로 매긴다. "엑잘티드 1개는 1 엑잘티드"는 아무것도 알려 주지 않는다.
        if (tradeId is "exalted" or "divine")
        {
            return current.Rates.TryGetValue("exalted", out var exaltedPerDivine) && exaltedPerDivine > 0
                ? tradeId == "divine" ? new NinjaReference(exaltedPerDivine, "exalted", current.FetchedAt) : new NinjaReference(1 / exaltedPerDivine, "divine", current.FetchedAt)
                : null;
        }

        foreach (var type in ExchangeTypes)
        {
            if (current.Types.TryGetValue(type, out var entries) && entries.TryGetValue(tradeId, out var entry))
            {
                return current.ToReference(entry);
            }
        }

        return null;
    }

    /// <summary>고유 아이템의 시세. 이름은 한글이나 영어다. 같은 이름이 여럿이면(변형) 가장 싼 값이다.</summary>
    public NinjaReference? FindUnique(string name, string? tradeCategory)
    {
        MarkInterest();
        var current = table;
        var group = tradeCategory?.Split('.')[0];
        if (current is null || group is null || !UniqueTypeByCategory.TryGetValue(group, out var type))
        {
            return null;
        }

        return current.Types.TryGetValue(type, out var entries) && entries.TryGetValue(UniqueNames.English(name), out var entry)
            ? current.ToReference(entry)
            : null;
    }

    /// <summary>
    /// 화폐 1개가 엑잘티드 오브 몇 개인지. 매물 가격을 한 화폐로 바꿀 때 쓴다. 시세표에 없으면 null.
    /// </summary>
    public double? ExaltedPerUnit(string currencyId)
    {
        var current = table;
        if (current is null || !current.Rates.TryGetValue("exalted", out var exaltedPerDivine) || exaltedPerDivine <= 0)
        {
            return currencyId == "exalted" ? 1 : null;
        }

        if (currencyId == "exalted")
        {
            return 1;
        }

        if (currencyId == "divine")
        {
            return exaltedPerDivine;
        }

        return current.Types.TryGetValue("Currency", out var currencies)
               && currencies.TryGetValue(currencyId, out var entry)
               && entry.CurrencyId == "divine"
            ? entry.Value * exaltedPerDivine
            : null;
    }

    /// <summary>
    /// 화폐류(환전 시세 15종) 전체를 시세표 화면용으로 돌려준다. 시세표가 없으면 빈 목록.
    /// </summary>
    public IReadOnlyList<CurrencyRow> CurrencyRows()
    {
        MarkInterest();
        var current = table;
        if (current is null || !current.Rates.TryGetValue("exalted", out var exaltedPerDivine) || exaltedPerDivine <= 0)
        {
            return [];
        }

        var rows = new List<CurrencyRow>();
        foreach (var type in ExchangeTypes)
        {
            if (!current.Types.TryGetValue(type, out var entries))
            {
                continue;
            }

            foreach (var (id, entry) in entries)
            {
                if (entry.CurrencyId != "divine")
                {
                    continue;
                }

                rows.Add(new CurrencyRow(id, type, entry.Name ?? id, entry.Icon, entry.Value * exaltedPerDivine, entry.Value, entry.Change, entry.Trend));
            }
        }

        // 기준 화폐인 디바인은 목록에 없으므로 직접 넣는다.
        if (!rows.Any(row => row.Id == "divine"))
        {
            current.CoreItems.TryGetValue("divine", out var divine);
            rows.Add(new CurrencyRow("divine", "Currency", divine?.Name ?? "Divine Orb", divine?.Icon, exaltedPerDivine, 1, null));
        }

        return rows;
    }

    /// <summary>시세표를 받은 시각. 없으면 null.</summary>
    public DateTimeOffset? FetchedAt => table?.FetchedAt;

    /// <summary>시세표가 없거나 30분이 지났으면 뒤에서 새로 받는다. 이미 받는 중이면 아무것도 하지 않는다.</summary>
    public void RefreshInBackgroundIfStale()
    {
        var now = clock.GetUtcNow();
        if (league is null || refreshing is { IsCompleted: false })
        {
            return;
        }

        var stale = table is null || now - table.FetchedAt >= RefreshAfter;
        if (!stale || now - lastAttempt < RetryAfter)
        {
            return;
        }

        refreshing = RefreshAsync(CancellationToken.None);
    }

    /// <summary>
    /// 시세표가 없거나 오래됐으면 새로 받고 끝날 때까지 기다린다. 이미 받는 중이면 그것을 기다린다.
    /// 시세표 창을 열 때 쓴다.
    /// </summary>
    public async Task EnsureFreshAsync(CancellationToken cancellationToken)
    {
        MarkInterest();
        if (refreshing is { IsCompleted: false } current)
        {
            await current.WaitAsync(cancellationToken);
            return;
        }

        var now = clock.GetUtcNow();
        if (league is null || (table is not null && now - table.FetchedAt < RefreshAfter) || now - lastAttempt < TimeSpan.FromSeconds(30))
        {
            return;
        }

        refreshing = RefreshAsync(CancellationToken.None);
        await refreshing.WaitAsync(cancellationToken);
    }

    /// <summary>지금 쓰는 리그 이름. Use를 부르기 전에는 null.</summary>
    public string? League => league;

    /// <summary>모든 종류를 차례로 받아 시세표를 새로 만들고 저장한다. 실패한 종류는 이전 값을 유지한다.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (league is not { } leagueName)
        {
            return;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            lastAttempt = clock.GetUtcNow();
            var started = System.Diagnostics.Stopwatch.StartNew();
            var next = new PriceTable { Version = PriceTable.CurrentVersion, League = leagueName, FetchedAt = clock.GetUtcNow() };
            var failed = new List<string>();
            var escaped = Uri.EscapeDataString(leagueName);

            foreach (var type in ExchangeTypes)
            {
                var entries = await TryGetAsync($"exchange/current/overview?league={escaped}&type={type}", json => ParseExchange(json, next.Rates, next.CoreItems), cancellationToken);
                Keep(next, type, entries, failed);
            }

            foreach (var type in UniqueTypeByCategory.Values)
            {
                var entries = await TryGetAsync($"stash/current/item/overview?league={escaped}&type={type}", json => ParseUnique(json, next.Rates), cancellationToken);
                Keep(next, type, entries, failed);
            }

            if (next.Rates.Count == 0 && table is not null)
            {
                next.Rates = table.Rates;
                next.CoreItems = table.CoreItems;
            }

            var total = ExchangeTypes.Length + UniqueTypeByCategory.Count;
            if (failed.Count == total)
            {
                log($"[시세표] 새로 받기 실패 ({started.ElapsedMilliseconds}ms). 이전 시세표를 계속 씁니다.");
                return;
            }

            table = next;
            Save(next);
            log($"[시세표] 새로 받음 ({started.ElapsedMilliseconds}ms, {next.Types.Sum(type => type.Value.Count)}개 품목"
                + (failed.Count > 0 ? $", 실패한 종류 {string.Join(",", failed)}는 이전 값 유지)" : ")"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[시세표] 저장 실패: {ex.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    private void Keep(PriceTable next, string type, Dictionary<string, PriceEntry>? entries, List<string> failed)
    {
        if (entries is not null)
        {
            next.Types[type] = entries;
            return;
        }

        failed.Add(type);
        if (table?.Types.TryGetValue(type, out var previous) == true)
        {
            next.Types[type] = previous;
        }
    }

    private void MarkInterest()
    {
        lastInterest = clock.GetUtcNow();
        RefreshInBackgroundIfStale();
    }

    private void OnTimer()
    {
        if (clock.GetUtcNow() - lastInterest <= InterestSpan)
        {
            RefreshInBackgroundIfStale();
        }
    }

    private async Task<Dictionary<string, PriceEntry>?> TryGetAsync(
        string path,
        Func<string, Dictionary<string, PriceEntry>> parse,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(path, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                log($"[시세표] {path} 응답 {(int)response.StatusCode}");
                return null;
            }

            return parse(await response.Content.ReadAsStringAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
                                   || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            log($"[시세표] {path} 실패: {ex.Message}");
            return null;
        }
    }

    internal static Dictionary<string, PriceEntry> ParseExchange(
        string json, Dictionary<string, double> rates, Dictionary<string, PriceEntry>? coreItems = null)
    {
        var overview = JsonSerializer.Deserialize<Overview<ExchangeLine>>(json);
        var result = new Dictionary<string, PriceEntry>(StringComparer.Ordinal);
        if (overview?.Core?.Primary is not { } primary)
        {
            return result;
        }

        CopyRates(overview.Core, rates);
        foreach (var item in overview.Core.Items)
        {
            if (coreItems is not null && !string.IsNullOrEmpty(item.Id))
            {
                coreItems.TryAdd(item.Id, new PriceEntry(0, item.Id, item.Name, item.Image));
            }
        }

        foreach (var line in overview.Lines)
        {
            if (!string.IsNullOrEmpty(line.Id) && line.PrimaryValue > 0)
            {
                var item = overview.Items.FirstOrDefault(candidate => candidate.Id == line.Id);
                result[line.Id] = new PriceEntry(line.PrimaryValue, primary, item?.Name, item?.Image, line.Sparkline?.TotalChange, Trend(line.Sparkline));
            }
        }

        return result;
    }

    /// <summary>
    /// 고유 아이템 시세. 같은 이름의 변형(타락 등)이 여럿이면 타락하지 않은 것 중 가장 싼 값을 쓴다.
    /// 값은 core.primary(보통 디바인) 기준이다.
    /// </summary>
    internal static Dictionary<string, PriceEntry> ParseUnique(string json, Dictionary<string, double> rates)
    {
        var overview = JsonSerializer.Deserialize<Overview<StashLine>>(json);
        var result = new Dictionary<string, PriceEntry>(StringComparer.Ordinal);
        if (overview?.Core?.Primary is not { } primary)
        {
            return result;
        }

        CopyRates(overview.Core, rates);
        var lines = overview.Lines.Where(line => !string.IsNullOrEmpty(line.Name) && line.PrimaryValue > 0);
        foreach (var group in lines.GroupBy(line => line.Name!))
        {
            var candidates = group.Any(line => !line.Corrupted) ? group.Where(line => !line.Corrupted) : group;
            var cheapest = candidates.MinBy(line => line.PrimaryValue)!;
            result[group.Key] = new PriceEntry(cheapest.PrimaryValue, primary, group.Key, cheapest.Icon, cheapest.Sparkline?.TotalChange);
        }

        return result;
    }

    /// <summary>선을 그릴 수 있게 빈 값을 뺀다. 점이 둘이 안 되면 null.</summary>
    private static double[]? Trend(Sparkline? sparkline)
    {
        var points = sparkline?.Data?.OfType<double>().Select(value => Math.Round(value, 1)).ToArray();
        return points is { Length: >= 2 } ? points : null;
    }

    private static void CopyRates(OverviewCore core, Dictionary<string, double> rates)
    {
        foreach (var (currency, rate) in core.Rates ?? [])
        {
            rates.TryAdd(currency, rate);
        }
    }

    private string FilePath(string leagueName)
    {
        var safe = string.Concat(leagueName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch == ' ' ? '_' : ch));
        return Path.Combine(directory, $"prices-{safe}.json");
    }

    private PriceTable? LoadFromDisk(string leagueName)
    {
        var path = FilePath(leagueName);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var loaded = JsonSerializer.Deserialize<PriceTable>(File.ReadAllText(path));
            // 예전 판이 저장한 파일에는 7일 흐름이 없어서 쓰지 않고 새로 받는다.
            return loaded?.League == leagueName && loaded.Version == PriceTable.CurrentVersion ? loaded : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            log($"[시세표] 저장된 시세표를 읽지 못함: {ex.Message}");
            return null;
        }
    }

    private void Save(PriceTable saved)
    {
        Directory.CreateDirectory(directory);
        var path = FilePath(saved.League);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(saved, FileJson));
        File.Move(temp, path, overwrite: true);
    }

    public void Dispose()
    {
        timer?.Dispose();
        http.Dispose();
    }

    private sealed class Overview<TLine>
    {
        [JsonPropertyName("core")] public OverviewCore? Core { get; set; }
        [JsonPropertyName("lines")] public List<TLine> Lines { get; set; } = [];
        [JsonPropertyName("items")] public List<OverviewItem> Items { get; set; } = [];
    }

    private sealed class OverviewItem
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("image")] public string? Image { get; set; }
    }

    private sealed class Sparkline
    {
        [JsonPropertyName("totalChange")] public double? TotalChange { get; set; }
        [JsonPropertyName("data")] public List<double?>? Data { get; set; }
    }

    private sealed class OverviewCore
    {
        [JsonPropertyName("primary")] public string? Primary { get; set; }
        [JsonPropertyName("rates")] public Dictionary<string, double>? Rates { get; set; }
        [JsonPropertyName("items")] public List<OverviewItem> Items { get; set; } = [];
    }

    private sealed class ExchangeLine
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("primaryValue")] public double PrimaryValue { get; set; }
        [JsonPropertyName("sparkline")] public Sparkline? Sparkline { get; set; }
    }

    private sealed class StashLine
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("primaryValue")] public double PrimaryValue { get; set; }
        [JsonPropertyName("corrupted")] public bool Corrupted { get; set; }
        [JsonPropertyName("icon")] public string? Icon { get; set; }

        // 고유 아이템 응답은 sparkLine(L 대문자)이다.
        [JsonPropertyName("sparkLine")] public Sparkline? Sparkline { get; set; }
    }
}
