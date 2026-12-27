using System.IO.Compression;
using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.Core.Tests;

public class SearchPageTests
{
    private static JsonObject Search(int stats) => new()
    {
        ["query"] = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = "securable" },
            ["name"] = "헤드헌터 +1 & 2",
            ["stats"] = new JsonArray(new JsonObject
            {
                ["type"] = "and",
                ["filters"] = new JsonArray([.. Enumerable.Range(0, stats).Select(at => (JsonNode)new JsonObject { ["id"] = $"explicit.stat_{at}" })]),
            }),
        },
        ["sort"] = new JsonObject { ["price"] = "desc" },
    };

    [Fact]
    public void PutsConditionsAndSortInAddress()
    {
        var search = Search(3);
        var page = ServerInfo.Kakao.SearchPage("Rise of the Abyssal", search);

        Assert.StartsWith("https://poe.kakaogames.com/trade2/search/poe2/Rise%20of%20the%20Abyssal?q=", page.AbsoluteUri);
        Assert.DoesNotContain('+', page.AbsoluteUri);
        Assert.DoesNotContain('&', page.AbsoluteUri);
        Assert.True(JsonNode.DeepEquals(search, TestData.SearchIn(page)));
    }

    /// <summary>윈도우는 2083자가 넘는 주소를 브라우저로 넘기지 못한다.</summary>
    [Fact]
    public void UsesCompressedIdWhenAddressIsTooLong()
    {
        var search = Search(60);
        var page = ServerInfo.International.SearchPage("Standard", search);

        Assert.StartsWith("https://www.pathofexile.com/trade2/search/poe2/Standard/H4sI", page.AbsoluteUri);
        Assert.InRange(page.AbsoluteUri.Length, 1, ServerInfo.MaxPageLength);
        Assert.Empty(page.Query);

        var id = page.Segments[^1].Replace('-', '+').Replace('_', '/');
        using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(id.PadRight((id.Length + 3) / 4 * 4, '='))), CompressionMode.Decompress);
        Assert.True(JsonNode.DeepEquals(search["query"], JsonNode.Parse(gzip)));
    }

    /// <summary>희귀 아이템의 이름은 거래소가 찾지 못한다. 판매자가 캐릭터 이름으로 보여도 계정으로 찾는다.</summary>
    [Fact]
    public void FindsOneRareListingByAccountAndBase()
    {
        var listing = new MarketListing(MarketVenue.Instant, 1.5, "exalted", "엑잘티드 오브")
        {
            Name = "영충 손톱", TypeLine = "기사의 미트", BaseType = "기사의 미트", Rarity = "Rare", Seller = "캐릭터", Account = "Seller#5573",
        };

        var query = ListingSearch.For(listing)!["query"]!;
        Assert.Null(query["name"]);
        Assert.Equal("기사의 미트", (string?)query["type"]);
        Assert.Equal("Seller#5573", (string?)query["filters"]!["trade_filters"]!["filters"]!["account"]!["input"]);
        Assert.Equal(1.5, (double?)query["filters"]!["trade_filters"]!["filters"]!["price"]!["max"]);
        Assert.Null(query["filters"]!["type_filters"]);
        Assert.Null(ListingSearch.For(listing with { Account = null }));
    }
}
