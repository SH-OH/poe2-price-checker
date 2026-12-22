using System.Text.Json;
using System.Text.Json.Serialization;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>카카오 서버 화폐 시세 한 개. 엑잘티드 1개 기준 값과 받은 시각.</summary>
/// <param name="ExaltedValue">이 화폐 1개가 엑잘티드 몇 개인지.</param>
/// <param name="CheckedAt">거래소에서 확인한 시각.</param>
/// <param name="Source">어떻게 얻었는지. <see cref="KakaoPriceBook.FromButton"/> 또는 <see cref="KakaoPriceBook.FromCheck"/>.</param>
/// <param name="SampleSize">계산에 쓴 매물 수.</param>
public sealed record KakaoPrice(double ExaltedValue, DateTimeOffset CheckedAt, string Source, int SampleSize);

/// <summary>
/// 카카오 서버 화폐 시세를 모아 두는 곳. 카카오 서버 시세를 모아 둔 사이트가 없어서, 프로그램이 거래소 화폐 교환
/// 매물을 직접 보고 계산한 값을 저장한다. 값은 두 곳에서 들어온다.
/// 1) 화폐 시세표의 "카카오 시세 받기" 버튼 (주요 화폐 몇 개를 천천히 조회)
/// 2) 평소 단축키로 화폐 시세를 확인한 결과 (거래소 요청을 더 하지 않는다)
/// 리그별로 %LOCALAPPDATA%\Poe2PriceChecker\cache\kakao\prices-{리그}.json 에 저장한다.
/// </summary>
public sealed class KakaoPriceBook
{
    public const string FromButton = "button";
    public const string FromCheck = "check";

    private static readonly JsonSerializerOptions FileJson = new() { WriteIndented = false };

    private readonly string directory;
    private readonly TimeProvider clock;
    private readonly Action<string> log;
    private readonly Lock gate = new();
    private Dictionary<string, KakaoPrice> prices = new(StringComparer.Ordinal);
    private string? league;

    public KakaoPriceBook(string cacheRoot, TimeProvider? clock = null, Action<string>? log = null)
    {
        directory = Path.Combine(cacheRoot, "kakao");
        this.clock = clock ?? TimeProvider.System;
        this.log = log ?? (_ => { });
    }

    /// <summary>값이 바뀔 때. 시세표 창을 새로 그리는 데 쓴다.</summary>
    public event Action? Changed;

    public string? League => league;

    /// <summary>리그를 정하고 저장된 값을 읽는다.</summary>
    public void Use(string leagueName)
    {
        lock (gate)
        {
            league = leagueName;
            prices = Load(leagueName);
        }

        log($"[카카오 시세] 저장된 값 {prices.Count}개 읽음 ({leagueName})");
    }

    /// <summary>지금 가진 값 전체 (화폐 id → 시세).</summary>
    public IReadOnlyDictionary<string, KakaoPrice> All
    {
        get
        {
            lock (gate)
            {
                return new Dictionary<string, KakaoPrice>(prices, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>
    /// 화폐 1개가 엑잘티드 몇 개인지. 엑잘티드는 1. 모르면 null.
    /// </summary>
    public double? ExaltedPerUnit(string currencyId)
    {
        if (currencyId == "exalted")
        {
            return 1;
        }

        lock (gate)
        {
            return prices.TryGetValue(currencyId, out var price) ? price.ExaltedValue : null;
        }
    }

    /// <summary>값을 넣고 저장한다.</summary>
    public void Record(string currencyId, double exaltedValue, string source, int sampleSize)
    {
        if (currencyId == "exalted" || exaltedValue <= 0 || double.IsNaN(exaltedValue) || double.IsInfinity(exaltedValue))
        {
            return;
        }

        lock (gate)
        {
            if (league is null)
            {
                return;
            }

            prices[currencyId] = new KakaoPrice(exaltedValue, clock.GetUtcNow(), source, sampleSize);
            Save();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// 화폐 교환 매물(싼 순서)에서 이 화폐 1개의 엑잘티드 값을 계산한다. 싼 매물 5개의 가운데 값이다.
    /// 엑잘티드가 아닌 화폐로 낸 매물은 이미 아는 카카오 시세로 바꾸고, 모르는 화폐의 매물은 뺀다.
    /// 쓸 매물이 없으면 null.
    /// </summary>
    public (double Value, int SampleSize)? Estimate(IReadOnlyList<PriceListing> listings)
    {
        var values = new List<double>();
        foreach (var listing in listings)
        {
            if (ExaltedPerUnit(listing.CurrencyId) is { } rate && rate > 0 && listing.UnitPrice > 0)
            {
                values.Add(listing.UnitPrice * rate);
                if (values.Count >= PriceSummary.SampleLimit)
                {
                    break;
                }
            }
        }

        if (values.Count == 0)
        {
            return null;
        }

        values.Sort();
        var middle = values.Count / 2;
        var median = values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
        return (median, values.Count);
    }

    private Dictionary<string, KakaoPrice> Load(string leagueName)
    {
        var path = PathFor(leagueName);
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<SavedBook>(File.ReadAllText(path), FileJson);
                if (loaded?.Prices is { } saved)
                {
                    return new Dictionary<string, KakaoPrice>(saved, StringComparer.Ordinal);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            log($"[카카오 시세] 저장된 값을 읽지 못함: {ex.Message}");
        }

        return new Dictionary<string, KakaoPrice>(StringComparer.Ordinal);
    }

    // gate 안에서 부른다.
    private void Save()
    {
        if (league is null)
        {
            return;
        }

        var path = PathFor(league);
        try
        {
            Directory.CreateDirectory(directory);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new SavedBook { League = league, Prices = prices }, FileJson));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[카카오 시세] 저장 실패: {ex.Message}");
        }
    }

    private string PathFor(string leagueName)
    {
        var safe = string.Concat(leagueName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        return Path.Combine(directory, $"prices-{safe}.json");
    }

    private sealed class SavedBook
    {
        [JsonPropertyName("league")] public string League { get; set; } = string.Empty;
        [JsonPropertyName("prices")] public Dictionary<string, KakaoPrice> Prices { get; set; } = new(StringComparer.Ordinal);
    }
}
