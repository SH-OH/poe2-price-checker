using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>매물 하나.</summary>
public sealed record PriceListing(
    double Amount,
    string CurrencyId,
    string CurrencyName,
    string? Seller,
    bool IsOnline,
    bool IsAfk,
    DateTimeOffset? Indexed,
    double? ItemAmount = null,
    int? Stock = null)
{
    /// <summary>환전 매물에서 아이템 1개당 가격.</summary>
    public double UnitPrice => ItemAmount is > 0 ? Amount / ItemAmount.Value : Amount;
}

public sealed class PriceCheckResult
{
    public required PriceCheckMode Mode { get; init; }
    public required int Total { get; init; }
    public required IReadOnlyList<PriceListing> Listings { get; init; }
    public Uri? TradePage { get; init; }
    public NinjaReference? Reference { get; init; }
    public string? ReferenceCurrencyName { get; init; }
}

/// <summary>클립보드 텍스트를 받아 검색 계획을 세우고 거래소에서 시세를 가져온다.</summary>
public sealed class PriceCheckService(TradeApiClient api, TradeDataStore store, NinjaPriceClient? ninja = null)
{
    public const int ListingsToShow = 10;

    public ServerInfo Server => api.Server;

    public async Task<PriceCheckPlan> PlanAsync(string clipboardText, PriceCheckOptions options, CancellationToken cancellationToken = default)
    {
        var item = ItemParser.Parse(clipboardText);
        if (item.Language != api.Server.Language)
        {
            throw new ItemParseException(api.Server.Server == GameServer.Kakao
                ? "영어 아이템 텍스트입니다. 설정에서 서버를 '해외 서버'로 바꾸세요."
                : "한국어 아이템 텍스트입니다. 설정에서 서버를 '카카오 서버'로 바꾸세요.");
        }

        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var strings = item.Language == GameLanguage.Korean ? ClientStrings.Korean : ClientStrings.English;
        return PriceCheckPlanner.Create(item, catalog, strings, options);
    }

    public async Task<PriceCheckResult> RunAsync(PriceCheckPlan plan, CancellationToken cancellationToken = default)
    {
        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var referenceTask = GetReferenceAsync(plan, cancellationToken);

        PriceCheckResult result;
        if (plan.Mode == PriceCheckMode.Exchange)
        {
            var response = await api.ExchangeAsync(plan.League, TradeQueryBuilder.BuildExchange(plan), cancellationToken);
            var listings = new List<PriceListing>();
            foreach (var entry in response.GetResults())
            {
                var listing = entry.Listing;
                var offer = listing?.Offers.FirstOrDefault();
                if (offer?.Exchange?.Currency is not { } currency || offer.Item is null)
                {
                    continue;
                }

                listings.Add(new PriceListing(
                    offer.Exchange.Amount,
                    currency,
                    catalog.CurrencyName(currency),
                    listing!.Account?.LastCharacterName ?? listing.Account?.Name,
                    listing.Account?.Online is not null,
                    listing.Account?.Online?.Status == "afk",
                    listing.Indexed,
                    offer.Item.Amount,
                    offer.Item.Stock));

                if (listings.Count >= ListingsToShow)
                {
                    break;
                }
            }

            result = new PriceCheckResult
            {
                Mode = plan.Mode,
                Total = response.Total,
                Listings = listings,
                TradePage = string.IsNullOrEmpty(response.Id) ? null : api.Server.ExchangePage(plan.League, response.Id),
            };
        }
        else
        {
            var response = await api.SearchAsync(plan.League, TradeQueryBuilder.BuildSearch(plan), cancellationToken);
            var fetched = await api.FetchAsync(response.Id, response.Result.Take(ListingsToShow).ToList(), cancellationToken);
            var listings = fetched
                .Where(item => item.Listing?.Price is not null)
                .Select(item => new PriceListing(
                    item.Listing!.Price!.Amount,
                    item.Listing.Price.Currency,
                    catalog.CurrencyName(item.Listing.Price.Currency),
                    item.Listing.Account?.LastCharacterName ?? item.Listing.Account?.Name,
                    item.Listing.Account?.Online is not null,
                    item.Listing.Account?.Online?.Status == "afk",
                    item.Listing.Indexed))
                .ToList();

            result = new PriceCheckResult
            {
                Mode = plan.Mode,
                Total = response.Total,
                Listings = listings,
                TradePage = string.IsNullOrEmpty(response.Id) ? null : api.Server.SearchPage(plan.League, response.Id),
            };
        }

        var reference = await referenceTask;
        return new PriceCheckResult
        {
            Mode = result.Mode,
            Total = result.Total,
            Listings = result.Listings,
            TradePage = result.TradePage,
            Reference = reference,
            ReferenceCurrencyName = reference is null ? null : catalog.CurrencyName(reference.CurrencyId),
        };
    }

    private async Task<NinjaReference?> GetReferenceAsync(PriceCheckPlan plan, CancellationToken cancellationToken)
    {
        if (ninja is null || !api.Server.HasPoeNinja)
        {
            return null;
        }

        try
        {
            if (plan.Mode == PriceCheckMode.Exchange && plan.ExchangeWant is not null)
            {
                return await ninja.FindExchangeAsync(plan.League, plan.ExchangeWant.Id, cancellationToken);
            }

            if (plan.Item.Rarity == ItemRarity.Unique && plan.Name is not null)
            {
                return await ninja.FindUniqueAsync(plan.League, plan.Name, plan.Category, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 참고 시세는 없어도 된다.
        }

        return null;
    }
}
