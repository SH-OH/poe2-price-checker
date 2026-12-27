using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>매물 예는 2026-12-27 카카오 거래소에서 본 것이다 (가격, 올라온 지 지난 시간).</summary>
public sealed class SellPriceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 13, 30, 0, TimeSpan.Zero);

    private static double? Rate(string id) => id switch { "exalted" => 1, "chaos" => 14, "divine" => 355, _ => null };

    private static PriceListing Listing(double amount, string currency, double hours) =>
        new(amount, currency, currency, "seller", IsOnline: false, IsAfk: false, Indexed: Now - TimeSpan.FromHours(hours));

    private static SellPrice Sell(string currency, params (double Amount, double Hours)[] listings) =>
        SellPrice.From([.. listings.Select(listing => Listing(listing.Amount, currency, listing.Hours))], Rate, Now)!;

    [Fact]
    public void FastItemIsPricedJustBelowWhereListingsPileUp()
    {
        // 화염·냉기·번개 저항 반지: 7 카오스까지는 금방 사라지고 8 카오스부터 조금씩 남는다.
        var sell = Sell("chaos",
            (3, 0), (5, 0.1), (5, 0), (7, 0), (8, 0.6), (8, 1.1), (9, 0.1), (9, 1.1), (10, 1.1), (10, 0.4), (10, 0.2), (10, 1.0),
            (10, 3.4), (10, 1.8), (10, 1.4), (10, 3.1), (10, 0.8), (11, 19.8), (11, 5.1), (12, 0.2));

        Assert.Equal((7, "chaos", SellSpeed.Fast), (sell.Amount, sell.CurrencyId, sell.Speed));
    }

    [Fact]
    public void OneOldListingDoesNotHideAFastItem()
    {
        var sell = Sell("chaos", (5, 0), (5, 68.8), (5, 0), (6, 0), (6, 0), (8, 0.1), (9, 0), (9, 2.1), (9, 1.2), (9, 1.7));

        Assert.Equal((8, SellSpeed.Fast), (sell.Amount, sell.Speed));
    }

    [Fact]
    public void CheaperFreshListingsDoNotLiftAPriceThatStays()
    {
        // 1은 금방 사라지지만 2는 남아 있다. 합치면 70%가 방금 올라온 것이어도 2를 추천하지 않는다.
        var sell = Sell("exalted", (1, 0), (1, 0), (1, 0.1), (1, 0.1), (1, 0.2), (1, 0.1), (1, 0.2), (2, 1.4), (2, 1.3), (2, 4));

        Assert.Equal((1, SellSpeed.Fast), (sell.Amount, sell.Speed));
    }

    [Fact]
    public void ItemThatTakesHoursMatchesTheCheapest()
    {
        var sell = Sell("divine", (5, 1.7), (6, 1.2), (6, 1.3), (7, 7.3), (7, 7.2), (7, 2.2));

        Assert.Equal((5, "divine", SellSpeed.Normal), (sell.Amount, sell.CurrencyId, sell.Speed));
    }

    [Fact]
    public void SlowItemGoesBelowTheCheapest()
    {
        var many = Sell("exalted", (40, 30), (41, 50), (45, 90), (50, 100));
        Assert.Equal((36, "exalted", SellSpeed.Slow), (many.Amount, many.CurrencyId, many.Speed));

        // 1 디바인은 더 낮출 수 없어 엑잘티드로 바꾼다. 355 x 0.9 = 319.5
        var divine = Sell("divine", (1, 30), (1, 50), (2, 90));
        Assert.Equal((310, "exalted", SellSpeed.Slow), (divine.Amount, divine.CurrencyId, divine.Speed));

        var floor = Sell("exalted", (1, 45.3), (1, 16.1), (2, 14.3), (2, 68.7), (3, 57.4));
        Assert.Equal((1, "exalted", SellSpeed.Slow), (floor.Amount, floor.CurrencyId, floor.Speed));
    }

    [Fact]
    public void SingleFarCheaperListingIsIgnored()
    {
        var sell = Sell("divine", (1, 3), (10, 5), (10, 6), (11, 7), (12, 8));

        Assert.Equal((10, SellSpeed.Normal), (sell.Amount, sell.Speed));
    }

    [Fact]
    public void MixedCurrenciesAreComparedByValue()
    {
        var sell = SellPrice.From([Listing(1, "divine", 3), Listing(20, "chaos", 4), Listing(300, "exalted", 5)], Rate, Now)!;

        Assert.Equal((20, "chaos"), (sell.Amount, sell.CurrencyId));
    }

    [Fact]
    public void WithoutRatesUsesTheMostCommonCurrency()
    {
        var sell = SellPrice.From([Listing(1, "divine", 3), Listing(20, "chaos", 4), Listing(25, "chaos", 5)], null, Now)!;

        Assert.Equal((20, "chaos"), (sell.Amount, sell.CurrencyId));
    }

    [Fact]
    public void NoAgeMeansNoAdvice()
    {
        Assert.Null(SellPrice.From([], Rate, Now));
        Assert.Null(SellPrice.From([new PriceListing(1, "divine", "divine", "s", true, false, null)], Rate, Now));
    }
}
