using System.Text.Json;
using System.Text.Json.Serialization;

namespace Poe2PriceChecker.Core.Ninja;

/// <summary>poe.ninja에서 가져온 참고 시세.</summary>
public sealed record NinjaReference(double Value, string CurrencyId, DateTimeOffset FetchedAt);

/// <summary>
/// poe.ninja POE2 경제 API(비공식) 참고 시세. 해외 서버 경제만 다루므로 해외 서버에서만 쓴다.
/// 데이터가 약 1시간마다 바뀌어 종류별 응답을 1시간 동안 보관해 요청을 줄인다.
/// 실패해도 거래소 시세 표시는 계속되도록 오류를 밖으로 던지지 않는다.
/// </summary>
public sealed class NinjaPriceClient : IDisposable
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);

    /// <summary>환전 시세 종류. poe.ninja 문서와 화면에 나오는 이름이다.</summary>
    public static readonly string[] ExchangeTypes =
    [
        "Currency", "Fragments", "Runes", "Essences", "SoulCores", "Idols", "Ritual", "Expedition",
        "Delirium", "Breach", "Abyss", "UncutGems", "LineageSupportGems", "Verisium",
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

    private readonly HttpClient http;
    private readonly TimeProvider clock;
    private readonly Dictionary<string, (DateTimeOffset At, JsonDocument? Document)> cache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);

    public NinjaPriceClient(string userAgent, HttpMessageHandler? handler = null, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.BaseAddress = new Uri("https://poe.ninja/poe2/api/economy/");
        http.Timeout = TimeSpan.FromSeconds(10);
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }

    /// <summary>환전 아이템(거래소 화폐 id 기준)의 참고 시세.</summary>
    public async Task<NinjaReference?> FindExchangeAsync(string league, string tradeId, CancellationToken cancellationToken = default)
    {
        foreach (var type in ExchangeTypes)
        {
            var document = await GetAsync($"exchange/current/overview?league={Uri.EscapeDataString(league)}&type={type}", cancellationToken);
            if (document is null)
            {
                continue;
            }

            var overview = document.RootElement.Deserialize<ExchangeOverview>();
            var line = overview?.Lines.FirstOrDefault(candidate => candidate.Id == tradeId);
            if (line is not null && overview?.Core?.Primary is { } primary)
            {
                return new NinjaReference(line.PrimaryValue, primary, clock.GetUtcNow());
            }
        }

        return null;
    }

    /// <summary>고유 아이템의 참고 시세. 엑잘티드 오브 기준이다.</summary>
    public async Task<NinjaReference?> FindUniqueAsync(string league, string name, string? tradeCategory, CancellationToken cancellationToken = default)
    {
        var group = tradeCategory?.Split('.')[0];
        if (group is null || !UniqueTypeByCategory.TryGetValue(group, out var type))
        {
            return null;
        }

        var document = await GetAsync($"stash/current/item/overview?league={Uri.EscapeDataString(league)}&type={type}", cancellationToken);
        var overview = document?.RootElement.Deserialize<StashOverview>();
        var line = overview?.Lines
            .Where(candidate => candidate.Name == name)
            .OrderBy(candidate => candidate.ExaltedValue)
            .FirstOrDefault();

        return line is null ? null : new NinjaReference(line.ExaltedValue, "exalted", clock.GetUtcNow());
    }

    private async Task<JsonDocument?> GetAsync(string path, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(path, out var cached) && clock.GetUtcNow() - cached.At < CacheDuration)
            {
                return cached.Document;
            }

            JsonDocument? document = null;
            try
            {
                using var response = await http.GetAsync(path, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    var json = await response.Content.ReadAsStringAsync(cancellationToken);
                    document = JsonDocument.Parse(json);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                document = null;
            }

            // 실패한 응답도 잠시 보관해 같은 요청을 반복하지 않는다.
            cache[path] = (clock.GetUtcNow(), document);
            return document;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        http.Dispose();
        foreach (var (_, document) in cache.Values)
        {
            document?.Dispose();
        }
    }

    private sealed class ExchangeOverview
    {
        [JsonPropertyName("core")] public ExchangeCore? Core { get; set; }
        [JsonPropertyName("lines")] public List<ExchangeLine> Lines { get; set; } = [];
    }

    private sealed class ExchangeCore
    {
        [JsonPropertyName("primary")] public string? Primary { get; set; }
    }

    private sealed class ExchangeLine
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("primaryValue")] public double PrimaryValue { get; set; }
    }

    private sealed class StashOverview
    {
        [JsonPropertyName("lines")] public List<StashLine> Lines { get; set; } = [];
    }

    private sealed class StashLine
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("exaltedValue")] public double ExaltedValue { get; set; }
    }
}
