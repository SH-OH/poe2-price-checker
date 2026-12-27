using System.IO.Compression;
using System.Text.Json.Nodes;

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
}
