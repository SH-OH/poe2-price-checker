namespace Poe2PriceChecker.Core.Pricing;

/// <summary>
/// 매물 목록을 한 줄 결론으로 줄인 것. "보통 얼마"와 "가장 싼 매물"을 보여 준다.
/// </summary>
/// <param name="TypicalAmount">보통 가격. 싼 매물 몇 개의 가운데 값이다.</param>
/// <param name="TypicalCurrencyId">보통 가격의 화폐 id.</param>
/// <param name="Cheapest">가장 싼 매물.</param>
/// <param name="SampleSize">보통 가격을 낼 때 쓴 매물 수.</param>
/// <param name="Converted">화폐가 섞여 있어 시세표 환율로 한 화폐로 바꿔 계산했는지.</param>
public sealed record PriceSummary(double TypicalAmount, string TypicalCurrencyId, PriceListing Cheapest, int SampleSize, bool Converted)
{
    /// <summary>보통 가격을 낼 때 쓰는 싼 매물 수. 가장 싼 한두 개는 미끼 매물일 수 있어 몇 개를 함께 본다.</summary>
    public const int SampleLimit = 5;

    /// <summary>
    /// 싼 순서로 정렬된 매물에서 결론을 낸다.
    /// exaltedPerUnit이 모든 화폐의 엑잘티드 환산값을 알려 주면 하나로 바꿔 계산하고,
    /// 아니면 가장 많이 쓰인 화폐의 매물만으로 계산한다.
    /// </summary>
    public static PriceSummary? From(IReadOnlyList<PriceListing> listings, Func<string, double?>? exaltedPerUnit = null)
    {
        if (listings.Count == 0)
        {
            return null;
        }

        var cheapest = listings[0];
        if (exaltedPerUnit is not null && TryConvert(listings, exaltedPerUnit) is { } converted)
        {
            return converted with { Cheapest = cheapest };
        }

        // 화폐별로 묶어 가장 많은 쪽을 고른다. 같으면 더 싼 매물이 먼저 나온 쪽.
        var dominant = listings
            .Select((listing, index) => (listing, index))
            .GroupBy(entry => entry.listing.CurrencyId)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Min(entry => entry.index))
            .First();
        var sample = dominant.Select(entry => entry.listing.UnitPrice).Take(SampleLimit).ToList();
        return new PriceSummary(Median(sample), dominant.Key, cheapest, sample.Count, Converted: false);
    }

    private static PriceSummary? TryConvert(IReadOnlyList<PriceListing> listings, Func<string, double?> exaltedPerUnit)
    {
        var values = new List<double>();
        foreach (var listing in listings.Take(SampleLimit))
        {
            if (exaltedPerUnit(listing.CurrencyId) is not { } rate || rate <= 0)
            {
                return null;
            }

            values.Add(listing.UnitPrice * rate);
        }

        var typical = Median(values);
        var mixed = listings.Take(SampleLimit).Select(listing => listing.CurrencyId).Distinct().Count() > 1;

        // 1 디바인 이상이면 디바인으로 보여 준다.
        if (exaltedPerUnit("divine") is { } divine && divine > 0 && typical >= divine)
        {
            return new PriceSummary(typical / divine, "divine", listings[0], values.Count, mixed);
        }

        return new PriceSummary(typical, "exalted", listings[0], values.Count, mixed);
    }

    private static double Median(IReadOnlyList<double> values)
    {
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
