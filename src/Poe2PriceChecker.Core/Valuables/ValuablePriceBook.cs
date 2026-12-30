using System.Text.Json;
using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.Core.Valuables;

/// <summary>거래소에서 받은 시세 하나. Exalted는 엑잘티드 값, Total은 올라온 매물 수다.</summary>
public sealed record ValuablePrice(double Exalted, DateTimeOffset CheckedAt, int Total);

/// <summary>"시세 새로 받기" 진행 상황.</summary>
public sealed record ValuableProgress(int Done, int Total, string? Current);

/// <summary>비싼 아이템 목록의 시세를 서버와 리그별로 저장한다.</summary>
public sealed class ValuablePriceBook(string cacheRoot, TimeProvider? clock = null, Action<string>? log = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Action<string> log = log ?? (_ => { });
    private Dictionary<string, ValuablePrice> prices = new(StringComparer.Ordinal);
    private string? path;

    public void Use(GameServer server, string league)
    {
        var safe = string.Concat(league.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        path = Path.Combine(cacheRoot, server.ToString().ToLowerInvariant(), $"valuables-{safe}.json");
        prices = Load(path);
    }

    public ValuablePrice? Find(string id) => prices.GetValueOrDefault(id);

    public void Record(string id, double exalted, int total)
    {
        if (path is null || !double.IsFinite(exalted) || exalted <= 0)
        {
            return;
        }

        prices[id] = new ValuablePrice(exalted, clock.GetUtcNow(), total);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(prices));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[비싼 아이템] 시세를 저장하지 못함: {ex.Message}");
        }
    }

    private Dictionary<string, ValuablePrice> Load(string file)
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, ValuablePrice>>(File.ReadAllText(file)) is { } saved)
            {
                return new Dictionary<string, ValuablePrice>(saved, StringComparer.Ordinal);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            log($"[비싼 아이템] 저장된 시세를 읽지 못함: {ex.Message}");
        }

        return new Dictionary<string, ValuablePrice>(StringComparer.Ordinal);
    }
}

/// <param name="Saved">시세를 저장한 아이템 수.</param>
/// <param name="Stopped">검색 횟수를 남기려고 도중에 멈췄는지.</param>
public sealed record CollectResult(int Saved, bool Stopped);

/// <summary>
/// 목록의 아이템을 거래소에서 하나씩 천천히 찾아 시세를 저장한다. 사용자가 버튼을 누를 때만 돈다.
/// 하나에 검색 1번을 쓰므로, 받는 동안에도 F2를 쓸 수 있게 검색 횟수를 남겨 가며 보낸다.
/// </summary>
public static class ValuablePriceCollector
{
    /// <summary>
    /// 6시간 한도에서 이만큼 남으면 멈춘다. 카카오 거래소가 2026-12-30에 600번을 300번으로 줄여서, 끝까지 받으면 F2를 쓰지 못하게 될 수 있다.
    /// </summary>
    public const int Reserve = 100;

    /// <summary>검색 사이 간격. 카카오 거래소는 5분에 30번까지 받으므로 5분에 약 23번만 쓴다.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(13);

    public static async Task<CollectResult> CollectAsync(
        PriceCheckService service,
        IReadOnlyList<ValuableItem> items,
        PriceCheckOptions options,
        ValuablePriceBook book,
        Func<string, double?> exaltedPerUnit,
        IProgress<ValuableProgress>? progress,
        Action<string> log,
        TimeProvider? clock = null,
        Func<int?>? searchesLeft = null,
        CancellationToken cancellationToken = default)
    {
        clock ??= TimeProvider.System;
        var saved = 0;
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (searchesLeft?.Invoke() is <= Reserve and var left)
            {
                log($"[비싼 아이템] 6시간 한도가 {left}번 남아 멈춤. 시세 {saved}/{items.Count}개 저장");
                return new CollectResult(saved, Stopped: true);
            }

            progress?.Report(new ValuableProgress(index, items.Count, item.Label));
            var started = clock.GetUtcNow();
            try
            {
                if (await service.PlanForAsync(item, options, cancellationToken) is not { } plan)
                {
                    log($"[비싼 아이템] 거래소 데이터에 없음: {item.Id}");
                    continue;
                }

                if (IsIncomplete(plan))
                {
                    log($"[비싼 아이템] 거래소가 조건을 다 받지 않아 건너뜀: {item.Id}");
                    continue;
                }

                var result = await service.RunAsync(plan, cancellationToken, wait: new Trade.RequestWait());
                if (!IsIncomplete(plan) && result.Summary is { } summary && exaltedPerUnit(summary.TypicalCurrencyId) is { } rate)
                {
                    book.Record(item.Id, summary.TypicalAmount * rate, result.Total);
                    saved++;
                }

                if (result.CachedAt is not null)
                {
                    continue;
                }
            }
            catch (Trade.RateLimitedException)
            {
                throw;
            }
            catch (Trade.TradeApiException ex)
            {
                // 하나가 실패해도 나머지는 계속 받는다.
                log($"[비싼 아이템] {item.Id} 실패: {ex.Message}");
            }

            var rest = started + Gap - clock.GetUtcNow();
            if (rest > TimeSpan.Zero && index < items.Count - 1)
            {
                await Task.Delay(rest, clock, cancellationToken);
            }
        }

        log($"[비싼 아이템] 시세 {saved}/{items.Count}개 저장");
        return new CollectResult(saved, Stopped: false);

        // 조건을 빼고 찾은 값은 다른 아이템의 값이다. 저장하면 있던 시세까지 틀리게 된다.
        static bool IsIncomplete(PriceCheckPlan plan) => plan.LeftOut.Count > 0 || plan.LeftOutConditions.Count > 0;
    }
}
