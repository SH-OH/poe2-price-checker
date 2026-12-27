namespace Poe2PriceChecker.Core.Pricing;

/// <summary>추천 판매가로 올렸을 때 얼마나 빨리 팔릴지.</summary>
public enum SellSpeed
{
    /// <summary>이 가격까지의 매물은 대부분 방금 올라온 것이다. 오래 남지 않고 팔린다는 뜻이다.</summary>
    Fast,

    /// <summary>싼 매물도 몇 시간씩 남아 있다.</summary>
    Normal,

    /// <summary>가장 싼 매물도 하루 넘게 남아 있다.</summary>
    Slow,
}

/// <summary>
/// 팔 때 올릴 만한 가격. 거래소는 팔린 가격을 알려 주지 않으므로, 매물이 올라온 지 얼마나 됐는지로 짐작한다.
/// 잘 팔리는 가격의 매물은 금방 사라져 방금 올라온 것만 남고, 안 팔리는 가격의 매물은 며칠씩 쌓인다.
/// 2026-12-27에 카카오 거래소 매물 500여 개(28가지 조건)를 10~20분 뒤 다시 보니, "잘 팔림"으로 추천한 가격의 매물은 60%가
/// 사라졌고 그보다 비싼 것은 12%만 사라졌다. 하루 넘게 남아 있던 매물은 3%만 사라졌다. 아래 기준은 그때 맞춘 것이다.
/// </summary>
/// <param name="Amount">추천 가격. 그대로 입력할 수 있는 정수다.</param>
/// <param name="CurrencyId">추천 가격의 화폐 id.</param>
/// <param name="Speed">얼마나 빨리 팔릴지.</param>
/// <param name="CheapestAge">싼 매물 몇 개가 올라온 지 지난 시간의 가운데 값.</param>
public sealed record SellPrice(double Amount, string CurrencyId, SellSpeed Speed, TimeSpan CheapestAge)
{
    /// <summary>이보다 최근에 올라왔으면 아직 팔릴 틈이 없었던 매물로 친다.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30);

    /// <summary>가장 싼 매물도 이보다 오래 남아 있으면 잘 안 팔리는 아이템이다.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromDays(1);

    /// <summary>어떤 가격까지의 매물 가운데 이만큼이 방금 올라온 것이면, 그 가격까지는 팔린다고 본다.</summary>
    private const double FreshShare = 0.7;

    /// <summary>방금 올라온 것이 이보다 적으면 우연일 수 있어 근거로 쓰지 않는다.</summary>
    private const int MinFresh = 3;

    /// <summary>다음으로 싼 매물의 이 비율도 안 되는 매물 하나는 실수로 싸게 올린 것으로 보고 뺀다.</summary>
    private const double OutlierShare = 0.7;

    /// <summary>잘 안 팔리는 아이템은 가장 싼 매물보다 이만큼 싸게 올린다.</summary>
    private const double Undercut = 0.9;

    /// <summary>환산하면서 생긴 아주 작은 차이는 같은 가격으로 본다.</summary>
    private const double SamePrice = 1.0001;

    private sealed record Entry(double Value, PriceListing Listing, TimeSpan Age);

    /// <summary>싼 매물 목록에서 추천 가격을 정한다. 올라온 때를 아는 매물이 없으면 null.</summary>
    public static SellPrice? From(IReadOnlyList<PriceListing> listings, Func<string, double?>? exaltedPerUnit, DateTimeOffset now)
    {
        var entries = Comparable(listings, exaltedPerUnit, now);
        if (entries.Count == 0)
        {
            return null;
        }

        if (entries.Count > MinFresh && entries[0].Value < entries[1].Value * OutlierShare)
        {
            entries.RemoveAt(0);
        }

        // 같은 가격의 매물은 거래소가 늘어놓은 순서에 뜻이 없으므로 모두 넣는다.
        var limit = entries[Math.Min(PriceSummary.SampleLimit, entries.Count) - 1].Value * SamePrice;
        var typicalAge = Median(entries.TakeWhile(entry => entry.Value <= limit));

        if (HighestClearing(entries) is { } clearing)
        {
            return Round(clearing.Listing, SellSpeed.Fast, typicalAge);
        }

        var cheapest = entries[0];
        return typicalAge < Stale
            ? Round(cheapest.Listing, SellSpeed.Normal, typicalAge)
            : Lower(cheapest, exaltedPerUnit, typicalAge);
    }

    /// <summary>한 화폐로 바꿔 싼 순서로 늘어놓는다. 환율을 모르는 화폐가 있으면 가장 많이 쓰인 화폐의 매물만 본다.</summary>
    private static List<Entry> Comparable(IReadOnlyList<PriceListing> listings, Func<string, double?>? exaltedPerUnit, DateTimeOffset now)
    {
        var known = listings.Where(listing => listing.Indexed is not null && listing.UnitPrice > 0).ToList();
        if (known.Count == 0)
        {
            return [];
        }

        double? Rate(PriceListing listing) => exaltedPerUnit?.Invoke(listing.CurrencyId) is { } rate and > 0 ? rate : null;
        if (known.Any(listing => Rate(listing) is null))
        {
            var dominant = known.GroupBy(listing => listing.CurrencyId).MaxBy(group => group.Count())!.Key;
            known = known.Where(listing => listing.CurrencyId == dominant).ToList();
        }

        return known
            .Select(listing => new Entry(listing.UnitPrice * (Rate(listing) ?? 1), listing, now - listing.Indexed!.Value))
            .OrderBy(entry => entry.Value)
            .ToList();
    }

    /// <summary>그 가격까지의 매물이 대부분 방금 올라온 것인, 가장 높은 가격. 매물이 쌓이기 시작하는 가격의 바로 아래다.</summary>
    private static Entry? HighestClearing(List<Entry> entries)
    {
        Entry? best = null;
        var fresh = 0;
        var levelStart = 0;
        for (var index = 0; index < entries.Count; index++)
        {
            if (entries[index].Age < Fresh)
            {
                fresh++;
            }

            // 같은 가격의 매물은 모두 센 뒤에 판단한다.
            if (index < entries.Count - 1 && entries[index + 1].Value <= entries[index].Value * SamePrice)
            {
                continue;
            }

            // 더 싼 매물만 금방 팔리고 이 가격의 매물은 남아 있을 수 있어, 이 가격만도 따로 본다.
            var level = entries.Skip(levelStart).Take(index + 1 - levelStart);
            if (fresh >= MinFresh && fresh >= (index + 1) * FreshShare && Median(level) < Fresh)
            {
                best = entries[index];
            }

            levelStart = index + 1;
        }

        return best;
    }

    private static TimeSpan Median(IEnumerable<Entry> entries)
    {
        var ages = entries.Select(entry => entry.Age).Order().ToList();
        return ages[ages.Count / 2];
    }

    private static SellPrice Round(PriceListing listing, SellSpeed speed, TimeSpan age) =>
        new(Math.Max(1, Math.Floor(listing.UnitPrice)), listing.CurrencyId, speed, age);

    /// <summary>가장 싼 매물보다 조금 낮춘다. 숫자가 작아 낮출 수 없으면 엑잘티드로 바꿔 낮추고, 그래도 안 되면 그대로 둔다.</summary>
    private static SellPrice Lower(Entry cheapest, Func<string, double?>? exaltedPerUnit, TimeSpan age)
    {
        var amount = cheapest.Listing.UnitPrice;
        if (amount >= 10)
        {
            return new SellPrice(Math.Floor(amount * Undercut), cheapest.Listing.CurrencyId, SellSpeed.Slow, age);
        }

        if (exaltedPerUnit?.Invoke(cheapest.Listing.CurrencyId) is not null && cheapest.Listing.CurrencyId != "exalted" && cheapest.Value >= 10)
        {
            return new SellPrice(Neat(cheapest.Value * Undercut), "exalted", SellSpeed.Slow, age);
        }

        return Round(cheapest.Listing, SellSpeed.Slow, age);
    }

    /// <summary>319.5 → 310처럼 앞 두 자리만 남긴다.</summary>
    private static double Neat(double value)
    {
        var step = Math.Pow(10, Math.Max(0, Math.Floor(Math.Log10(value)) - 1));
        return Math.Floor(value / step) * step;
    }
}
