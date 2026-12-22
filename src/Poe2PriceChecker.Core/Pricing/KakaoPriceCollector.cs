using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>"카카오 시세 받기" 진행 상황. Done/Total개 중 지금 받는 화폐 이름.</summary>
public sealed record KakaoCollectProgress(int Done, int Total, string? Current, int Saved);

/// <summary>
/// 카카오 거래소 화폐 교환에서 주요 화폐 몇 개의 시세를 차례로 받는다. 사용자가 버튼을 누를 때만 돈다.
/// 화폐 하나에 교환 검색 1번만 하고(매물 조회가 따로 없다), 요청 사이를 넉넉히 띄워
/// 같은 때 하는 시세 확인이 요청 제한에 걸리지 않게 한다.
/// </summary>
public static class KakaoPriceCollector
{
    /// <summary>
    /// 받을 주요 화폐 (거래소 id). 거래량이 많은 것 위주. 디바인과 카오스를 먼저 받아
    /// 디바인으로 거래되는 비싼 화폐를 엑잘티드로 바꿀 때 쓴다.
    /// </summary>
    public static readonly string[] MainCurrencies =
    [
        "divine", "chaos", "annul", "mirror", "perfect-exalted-orb", "perfect-chaos-orb", "fracturing-orb",
        "perfect-jewellers-orb", "perfect-orb-of-augmentation", "greater-chaos-orb", "architects-orb", "vaal",
        "chance", "gcp", "alch",
    ];

    /// <summary>요청 사이 최소 간격. 1분에 10번을 넘지 않는다.</summary>
    public static readonly TimeSpan MinGap = TimeSpan.FromSeconds(6);

    /// <summary>요청 제한으로 이보다 오래 기다려야 하면 멈춘다.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(2);

    /// <summary>
    /// 차례로 받아 book에 저장한다. 이미 받은 값은 중간에 멈춰도 남는다. 저장한 개수를 돌려준다.
    /// expectedExalted는 해외 시세 같은 대략값으로, 100 엑잘티드가 넘을 것 같은 화폐는 디바인 매물로 찾는다.
    /// </summary>
    public static async Task<int> CollectAsync(
        TradeApiClient api,
        TradeCatalog catalog,
        KakaoPriceBook book,
        string league,
        Func<string, double?> expectedExalted,
        IProgress<KakaoCollectProgress>? progress,
        Action<string> log,
        TimeProvider? clock = null,
        CancellationToken cancellationToken = default,
        TimeSpan? minGap = null)
    {
        clock ??= TimeProvider.System;
        var gapBetween = minGap ?? MinGap;
        var ids = MainCurrencies.Where(id => catalog.FindExchangeById(id) is not null).ToList();
        var saved = 0;
        var last = DateTimeOffset.MinValue;
        log($"[카카오 시세] 받기 시작: {ids.Count}개 ({league})");

        for (var index = 0; index < ids.Count; index++)
        {
            var id = ids[index];
            progress?.Report(new KakaoCollectProgress(index, ids.Count, catalog.CurrencyName(id), saved));

            var gap = last + gapBetween - clock.GetUtcNow();
            if (gap > TimeSpan.Zero)
            {
                await Task.Delay(gap, clock, cancellationToken);
            }

            var have = id != "divine" && expectedExalted(id) is >= 100 ? "divine" : "exalted";
            var body = Body(id, have);
            ExchangeResponse response;
            try
            {
                response = await SendWithWaitAsync(api, league, body, clock, cancellationToken);
            }
            catch (RateLimitedException ex)
            {
                log($"[카카오 시세] 요청 제한 때문에 멈춤 ({ex.RetryAfter.TotalSeconds:0}초 기다려야 함). {saved}개 저장");
                throw;
            }
            catch (TradeApiException ex)
            {
                // 화폐 하나가 실패해도 나머지는 계속 받는다.
                log($"[카카오 시세] {id} 실패: {ex.Message}");
                last = clock.GetUtcNow();
                continue;
            }

            last = clock.GetUtcNow();
            var listings = PriceCheckService.ExchangeListings(response, catalog, PriceSummary.SampleLimit * 2);
            if (book.Estimate(listings) is { } estimate)
            {
                book.Record(id, estimate.Value, KakaoPriceBook.FromButton, estimate.SampleSize);
                saved++;
                log($"[카카오 시세] {id} = {estimate.Value:0.####} 엑잘티드 (매물 {estimate.SampleSize}개, {have}로 찾음)");
            }
            else
            {
                log($"[카카오 시세] {id}: 쓸 수 있는 매물 없음 ({have}로 찾음, 결과 {response.Total}개)");
            }
        }

        progress?.Report(new KakaoCollectProgress(ids.Count, ids.Count, null, saved));
        log($"[카카오 시세] 받기 끝: {saved}/{ids.Count}개 저장");
        return saved;
    }

    /// <summary>want 화폐를 have 화폐로 사는 교환 매물 검색.</summary>
    public static JsonObject Body(string want, string have) => new()
    {
        ["query"] = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = ListingStatus.Online },
            ["have"] = new JsonArray(have),
            ["want"] = new JsonArray(want),
        },
        ["sort"] = new JsonObject { ["have"] = "asc" },
        ["engine"] = "new",
    };

    private static async Task<ExchangeResponse> SendWithWaitAsync(TradeApiClient api, string league, JsonObject body, TimeProvider clock, CancellationToken cancellationToken)
    {
        try
        {
            return await api.ExchangeAsync(league, body, cancellationToken);
        }
        catch (RateLimitedException ex) when (ex.RetryAfter <= MaxWait)
        {
            await Task.Delay(ex.RetryAfter + TimeSpan.FromSeconds(1), clock, cancellationToken);
            return await api.ExchangeAsync(league, (JsonObject)body.DeepClone(), cancellationToken);
        }
    }
}
