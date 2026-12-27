using System.Text.Json.Nodes;
using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.Core.Search;

/// <summary>
/// 받은 매물 하나를 웹 거래소에서 다시 찾는 검색. 거래소는 매물 번호로 찾아 주지 않아서 판매자, 베이스, 아이템 레벨, 가격으로 좁힌다.
/// 2026-12-28 카카오 거래소의 매물 10개로 해 보니 모두 그 매물 하나만 나왔다. 판매자가 똑같은 물건을 같은 값에 여러 개 올렸으면 함께 나온다.
/// </summary>
public static class ListingSearch
{
    /// <summary>즉시 구입 매물이 아니거나 판매자를 모르면 null.</summary>
    public static JsonObject? For(MarketListing listing)
    {
        if (listing is not { Venue: MarketVenue.Instant, Account: { Length: > 0 } account })
        {
            return null;
        }

        var trade = new JsonObject { ["account"] = new JsonObject { ["input"] = account } };
        if (listing.HasPrice)
        {
            trade["price"] = new JsonObject { ["option"] = listing.CurrencyId, ["min"] = listing.Amount, ["max"] = listing.Amount };
        }

        var filters = new JsonObject { ["trade_filters"] = new JsonObject { ["filters"] = trade } };
        if (listing.ItemLevel is { } level)
        {
            filters["type_filters"] = new JsonObject
            {
                ["filters"] = new JsonObject { ["ilvl"] = new JsonObject { ["min"] = level, ["max"] = level } },
            };
        }

        var query = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = ListingStatus.Securable },
            ["stats"] = new JsonArray(new JsonObject { ["type"] = "and", ["filters"] = new JsonArray() }),
            ["filters"] = filters,
        };
        if ((listing.BaseType ?? listing.TypeLine) is { } type)
        {
            query["type"] = type;
        }

        // 희귀 아이템의 이름은 거래소에서 찾을 수 없다. 미확인 고유 아이템은 이름이 없다.
        if (listing.Rarity == "Unique" && listing.TypeLine is not null)
        {
            query["name"] = listing.Name;
        }

        return new JsonObject { ["query"] = query, ["sort"] = new JsonObject { ["price"] = "asc" } };
    }
}
