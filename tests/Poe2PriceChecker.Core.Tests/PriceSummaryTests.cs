using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.Core.Tests;

public sealed class PriceSummaryTests
{
    private static PriceListing Listing(double amount, string currency) =>
        new(amount, currency, currency, "seller", IsOnline: false, IsAfk: false, Indexed: null);

    [Fact]
    public void NoListingsMeansNoSummary() => Assert.Null(PriceSummary.From([]));

    [Fact]
    public void WithoutRatesUsesMostCommonCurrency()
    {
        // 스크린샷과 같은 경우: 제왕의 오브 4개, 엑잘티드 오브 6개.
        var listings = new[]
        {
            Listing(1, "regal"), Listing(1, "regal"), Listing(1, "regal"), Listing(1, "regal"),
            Listing(1, "exalted"), Listing(1, "exalted"), Listing(1, "exalted"), Listing(2, "exalted"), Listing(3, "exalted"), Listing(4, "exalted"),
        };

        var summary = PriceSummary.From(listings)!;

        Assert.Equal("exalted", summary.TypicalCurrencyId);
        Assert.Equal(1, summary.TypicalAmount);
        Assert.Equal("regal", summary.Cheapest.CurrencyId);
        Assert.Equal(5, summary.SampleSize);
        Assert.False(summary.Converted);
    }

    [Fact]
    public void TieGoesToTheCurrencySeenFirst()
    {
        var summary = PriceSummary.From([Listing(2, "chaos"), Listing(1, "exalted"), Listing(3, "chaos"), Listing(2, "exalted")])!;
        Assert.Equal("chaos", summary.TypicalCurrencyId);
        Assert.Equal(2.5, summary.TypicalAmount);
    }

    [Fact]
    public void WithRatesConvertsToExaltedAndUsesMedianOfCheapestFive()
    {
        double? Rate(string id) => id switch { "exalted" => 1, "chaos" => 10, "divine" => 300, _ => null };
        var listings = new[] { Listing(5, "exalted"), Listing(1, "chaos"), Listing(8, "exalted"), Listing(1, "chaos"), Listing(30, "exalted"), Listing(1, "divine") };

        var summary = PriceSummary.From(listings, Rate)!;

        // 앞 5개를 엑잘티드로: 5, 10, 8, 10, 30 → 가운데 값 10
        Assert.Equal("exalted", summary.TypicalCurrencyId);
        Assert.Equal(10, summary.TypicalAmount);
        Assert.True(summary.Converted);
    }

    [Fact]
    public void ExpensiveItemsAreShownInDivine()
    {
        double? Rate(string id) => id switch { "exalted" => 1, "divine" => 300, _ => null };
        var summary = PriceSummary.From([Listing(2, "divine"), Listing(3, "divine"), Listing(900, "exalted")], Rate)!;
        Assert.Equal("divine", summary.TypicalCurrencyId);
        Assert.Equal(3, summary.TypicalAmount);
    }

    [Fact]
    public void UnknownCurrencyFallsBackToMostCommon()
    {
        double? Rate(string id) => id == "exalted" ? 1 : null;
        var summary = PriceSummary.From([Listing(1, "mystery"), Listing(4, "exalted"), Listing(6, "exalted")], Rate)!;
        Assert.Equal("exalted", summary.TypicalCurrencyId);
        Assert.Equal(5, summary.TypicalAmount);
        Assert.False(summary.Converted);
    }

    [Fact]
    public void ExchangeListingsUseUnitPrice()
    {
        var bundle = new PriceListing(30, "exalted", "exalted", "s", true, false, null, ItemAmount: 10);
        var summary = PriceSummary.From([bundle])!;
        Assert.Equal(3, summary.TypicalAmount);
    }
}
