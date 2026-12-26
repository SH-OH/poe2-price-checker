using System.Text.Json;
using System.Text.RegularExpressions;
using Poe2PriceChecker.Core.Ninja;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Search;

/// <summary>매물을 사는 곳.</summary>
public enum MarketVenue
{
    /// <summary>즉시 구입. 판매자가 접속하지 않아도 된다.</summary>
    Instant,

    /// <summary>판매자에게 귓속말을 보내 만나서 산다.</summary>
    InPerson,

    /// <summary>화폐류를 묶음으로 파는 판매자. 귓속말을 보내 만나서 산다.</summary>
    Bulk,

    /// <summary>게임 안 화폐 거래소(골드 수수료). 매물이 아니라 최근 평균 비율이다.</summary>
    InGameExchange,
}

/// <summary>매물에 적힌 옵션 한 줄. Category는 implicit, explicit 등.</summary>
public sealed record ListedMod(string Category, string Text);

/// <summary>매물 하나.</summary>
/// <param name="Amount">낼 화폐 개수. 묶음 거래면 묶음 전체 값이다.</param>
/// <param name="ItemAmount">받는 개수. 묶음 거래가 아니면 1.</param>
public sealed record MarketListing(
    MarketVenue Venue,
    double Amount,
    string CurrencyId,
    string CurrencyName,
    double ItemAmount = 1)
{
    public string Name { get; init; } = string.Empty;

    /// <summary>베이스 유형. 이름과 같으면 null.</summary>
    public string? TypeLine { get; init; }
    public string? Rarity { get; init; }
    public int? ItemLevel { get; init; }
    public bool Corrupted { get; init; }

    /// <summary>피해, 방어도, 요구치처럼 옵션 위에 적힌 수치를 한 줄로 이은 글. 없으면 null.</summary>
    public string? Properties { get; init; }
    public string? Icon { get; init; }
    public IReadOnlyList<ListedMod> Mods { get; init; } = [];
    public string? Seller { get; init; }
    public bool IsAfk { get; init; }

    /// <summary>판매자가 접속해 있지 않다. 지금은 살 수 없다.</summary>
    public bool IsOffline { get; init; }

    /// <summary>판매자가 값을 정하지 않은 매물. 물어봐야 한다.</summary>
    public bool HasPrice => CurrencyId.Length > 0;

    /// <summary>판매자가 "참고 가격"으로 올린 매물. 그 값에 바로 살 수 있는 것은 아니다.</summary>
    public bool IsPriceHint { get; init; }
    public DateTimeOffset? Indexed { get; init; }
    public double? GoldFee { get; init; }
    public int? Stock { get; init; }
    public string? Whisper { get; init; }

    /// <summary>1개 값을 엑잘티드 오브로 바꾼 값. 환율을 모르면 null.</summary>
    public double? ExaltedValue { get; init; }

    public double UnitPrice => ItemAmount > 0 ? Amount / ItemAmount : Amount;
}

/// <summary>검색 결과. "더 보기"를 누르면 같은 검색의 다음 매물이 Listings에 더해진다.</summary>
public sealed class ItemSearchResult
{
    internal ItemSearchResult(ItemSearchQuery query) => Query = query;

    public ItemSearchQuery Query { get; }

    public IReadOnlyList<MarketListing> Listings { get; internal set; } = [];

    /// <summary>거래소가 찾은 매물 수. 아이템 거래소는 10,000에서 세기를 멈춘다.</summary>
    public int Total { get; internal set; }

    public Uri? SearchPage { get; internal set; }
    public Uri? ExchangePage { get; internal set; }

    /// <summary>두 거래소 중 한쪽만 실패했을 때의 안내. 모두 성공했으면 null.</summary>
    public string? Warning { get; internal set; }

    public bool HasMore => PendingIds.Count > 0;

    internal string QueryId { get; set; } = string.Empty;
    internal Queue<string> PendingIds { get; } = new();
}

/// <summary>
/// 이름이나 종류로 거래소 매물을 찾는다. 장비는 아이템 거래소(즉시 구입 + 직접 거래)에서,
/// 화폐류는 화폐 거래소와 즉시 구입, 게임 안 화폐 거래소 평균까지 모아 한 목록으로 보여 준다.
/// </summary>
public sealed partial class ItemSearchService(TradeApiClient api, TradeDataStore store, NinjaPriceClient? rates = null, Action<string>? log = null, TimeProvider? clock = null)
{
    /// <summary>거래소가 한 번에 자세히 알려 주는 매물 수.</summary>
    public const int PageSize = 10;

    /// <summary>묶음 거래 매물은 한 번에 모두 오므로 싼 것부터 이만큼만 보여 준다.</summary>
    public const int MaxBulkListings = 40;

    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>요청 제한이 이 안에 풀리면 오류를 보여 주지 않고 기다렸다가 한 번 더 보낸다.</summary>
    public static readonly TimeSpan MaxLimitWait = TimeSpan.FromSeconds(15);

    private readonly Action<string> log = log ?? (_ => { });

    /// <summary>자동 완성에 쓸 목록을 만든다.</summary>
    public async Task<ItemSearchIndex> CreateIndexAsync(CancellationToken cancellationToken = default)
    {
        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var english = (rates?.CurrencyRows() ?? []).GroupBy(row => row.Id).ToDictionary(group => group.Key, group => group.First().EnglishName);
        return new ItemSearchIndex(catalog, english);
    }

    public async Task<ItemSearchResult> SearchAsync(ItemSearchQuery query, string league, CancellationToken cancellationToken = default)
    {
        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var result = new ItemSearchResult(query);
        var listings = new List<MarketListing>();
        TradeApiException? failure = null;

        if (query.UsesExchange)
        {
            await RefreshRatesAsync(cancellationToken);
            if (InGameExchange(query, catalog) is { } average)
            {
                listings.Add(average);
            }

            try
            {
                var response = await WaitOutLimitAsync(() => api.ExchangeAsync(league, query.BuildExchange(), cancellationToken), cancellationToken);
                listings.AddRange(BulkListings(response, query, catalog));
                result.Total += response.Total;
                result.ExchangePage = string.IsNullOrEmpty(response.Id) ? null : api.Server.ExchangePage(league, response.Id);
            }
            catch (TradeApiException ex) when (query.UsesItemSearch)
            {
                failure = ex;
                result.Warning = $"화폐 거래소 매물은 받지 못했습니다. {ex.Message}";
            }
        }

        if (query.UsesItemSearch)
        {
            try
            {
                var response = await WaitOutLimitAsync(() => api.SearchAsync(league, query.BuildSearch(), cancellationToken), cancellationToken);
                result.QueryId = response.Id;
                foreach (var id in response.Result)
                {
                    result.PendingIds.Enqueue(id);
                }

                result.Total += response.Total;
                result.SearchPage = string.IsNullOrEmpty(response.Id) ? null : api.Server.SearchPage(league, response.Id);
                listings.AddRange(await FetchNextAsync(result, catalog, cancellationToken));
            }
            catch (TradeApiException ex) when (query.UsesExchange && failure is null)
            {
                result.Warning = $"즉시 구입 매물은 받지 못했습니다. {ex.Message}";
            }
        }

        result.Listings = Arrange(listings, query);
        return result;
    }

    /// <summary>같은 검색의 다음 매물을 받아 목록에 더한다.</summary>
    public async Task LoadMoreAsync(ItemSearchResult result, CancellationToken cancellationToken = default)
    {
        if (!result.HasMore)
        {
            return;
        }

        var catalog = await store.GetCatalogAsync(cancellationToken: cancellationToken);
        var next = await FetchNextAsync(result, catalog, cancellationToken);
        result.Listings = Arrange([.. result.Listings, .. next], result.Query);
    }

    private async Task<List<MarketListing>> FetchNextAsync(ItemSearchResult result, TradeCatalog catalog, CancellationToken cancellationToken)
    {
        var ids = result.PendingIds.Take(PageSize).ToList();
        var fetched = await WaitOutLimitAsync(() => api.FetchAsync(result.QueryId, ids, cancellationToken), cancellationToken);
        // 조회에 성공한 뒤에 뺀다. 실패하면 "더 보기"를 다시 눌러 같은 매물부터 받을 수 있다.
        foreach (var _ in ids)
        {
            result.PendingIds.Dequeue();
        }

        return fetched.Select(item => ToListing(item, catalog, result.Query)).OfType<MarketListing>().ToList();
    }

    /// <summary>조건을 바꿔 가며 잇달아 찾으면 요청 제한(10초에 5번)에 금방 걸린다. 곧 풀리면 기다렸다가 보낸다.</summary>
    private async Task<T> WaitOutLimitAsync<T>(Func<Task<T>> send, CancellationToken cancellationToken)
    {
        try
        {
            return await send();
        }
        catch (RateLimitedException ex) when (ex.RetryAfter <= MaxLimitWait)
        {
            log($"[거래소 검색] 요청 제한으로 {ex.RetryAfter.TotalSeconds:0.#}초 기다림");
            await Task.Delay(ex.RetryAfter + TimeSpan.FromMilliseconds(200), clock, cancellationToken);
            return await send();
        }
    }

    /// <summary>환율과 화폐 영어 이름을 미리 받아 둔다. 실패하면 있는 것을 쓴다.</summary>
    public Task WarmUpAsync(CancellationToken cancellationToken = default) => RefreshRatesAsync(cancellationToken);

    private async Task RefreshRatesAsync(CancellationToken cancellationToken)
    {
        if (rates is null)
        {
            return;
        }

        try
        {
            await rates.EnsureFreshAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            log($"[거래소 검색] 환율을 새로 받지 못함: {ex.Message}");
        }
    }

    /// <summary>
    /// 아이템 거래소 결과는 거래소가 화폐를 환산해 정렬해 주므로 순서를 지킨다.
    /// 화폐류는 여러 곳의 매물을 합쳤으므로 엑잘티드로 바꾼 1개 값으로 다시 정렬한다.
    /// </summary>
    private static List<MarketListing> Arrange(IReadOnlyList<MarketListing> listings, ItemSearchQuery query)
    {
        if (query.Target.Kind != SearchTargetKind.Exchange)
        {
            return [.. listings];
        }

        // 환율을 모르는 매물은 맨 뒤에 화폐별로 모은다.
        return query.Sort switch
        {
            SearchSort.PriceDescending => [.. listings.OrderBy(entry => entry.ExaltedValue is null).ThenByDescending(entry => entry.ExaltedValue)
                .ThenBy(entry => entry.CurrencyId, StringComparer.Ordinal).ThenByDescending(entry => entry.UnitPrice)],
            SearchSort.Newest => [.. listings.OrderByDescending(entry => entry.Indexed ?? DateTimeOffset.MinValue)],
            _ => [.. listings.OrderBy(entry => entry.ExaltedValue is null).ThenBy(entry => entry.ExaltedValue)
                .ThenBy(entry => entry.CurrencyId, StringComparer.Ordinal).ThenBy(entry => entry.UnitPrice)],
        };
    }

    private MarketListing? InGameExchange(ItemSearchQuery query, TradeCatalog catalog)
    {
        if (rates?.ExaltedPerUnit("divine") is not { } exaltedPerDivine || exaltedPerDivine <= 0)
        {
            return null;
        }

        if (query.Target.Value == "exalted")
        {
            // 엑잘티드 자체는 디바인 1개로 몇 개를 사는지로 보여 준다.
            return new MarketListing(MarketVenue.InGameExchange, 1, "divine", catalog.CurrencyName("divine"), exaltedPerDivine)
            {
                Name = query.Target.Text,
                ExaltedValue = 1,
                Indexed = rates.FetchedAt,
            };
        }

        return rates.FindExchange(query.Target.Value) is { } reference
            ? new MarketListing(MarketVenue.InGameExchange, reference.Value, reference.CurrencyId, catalog.CurrencyName(reference.CurrencyId))
            {
                Name = query.Target.Text,
                ExaltedValue = rates.ExaltedPerUnit(reference.CurrencyId) is { } rate ? reference.Value * rate : null,
                Indexed = reference.FetchedAt,
            }
            : null;
    }

    private IEnumerable<MarketListing> BulkListings(ExchangeResponse response, ItemSearchQuery query, TradeCatalog catalog)
    {
        // 거래소는 묶음 매물을 값 순서대로 주지 않는다. 모두 읽어 정렬한 뒤 앞에서부터 보여 준다.
        var all = new List<MarketListing>();
        foreach (var entry in response.GetResults())
        {
            foreach (var offer in entry.Listing?.Offers ?? [])
            {
                if (offer.Exchange?.Currency is not { } currency || offer.Item is not { Amount: > 0 } item || offer.Exchange.Amount <= 0)
                {
                    continue;
                }

                // 한 묶음도 채우지 못하거나 필요한 개수보다 적은 매물은 뺀다.
                if (item.Stock is { } stock && (stock < item.Amount || stock < query.Quantity))
                {
                    continue;
                }

                var listing = new MarketListing(MarketVenue.Bulk, offer.Exchange.Amount, currency, catalog.CurrencyName(currency), item.Amount)
                {
                    Name = query.Target.Text,
                    Seller = entry.Listing!.Account?.LastCharacterName ?? entry.Listing.Account?.Name,
                    IsAfk = entry.Listing.Account?.Online?.Status == "afk",
                    IsOffline = query.Method == BuyMethod.IncludeOffline && entry.Listing.Account?.Online is null,
                    Indexed = entry.Listing.Indexed,
                    Stock = item.Stock,
                    Whisper = BulkWhisper(entry.Listing.Whisper, offer),
                };
                all.Add(listing with { ExaltedValue = rates?.ExaltedPerUnit(currency) is { } rate ? listing.UnitPrice * rate : null });
            }
        }

        return Arrange(all, query).Take(MaxBulkListings);
    }

    private static string? BulkWhisper(string? template, ExchangeOffer offer)
    {
        if (template is null || offer.Item?.Whisper is not { } item || offer.Exchange?.Whisper is not { } price)
        {
            return null;
        }

        return template
            .Replace("{0}", item.Replace("{0}", Plain(offer.Item.Amount), StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("{1}", price.Replace("{0}", Plain(offer.Exchange.Amount), StringComparison.Ordinal), StringComparison.Ordinal);

        static string Plain(double value) => value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
    }

    private MarketListing? ToListing(FetchResult fetched, TradeCatalog catalog, ItemSearchQuery query)
    {
        if (fetched.Listing is not { } listing || fetched.Item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var price = listing.Price ?? new ListingPrice();

        var item = fetched.Item;
        var name = Text(item, "name");
        var type = Text(item, "typeLine");
        // 즉시 구입 매물에만 골드 수수료가 있다. 접속하지 않은 판매자의 직접 거래 매물은 그것까지 찾아 달라고 했을 때만 나온다.
        var offline = listing.GoldFee is null && listing.Account?.Online is null && (query.Method == BuyMethod.IncludeOffline || listing.Price is null);
        var instant = !offline && (listing.GoldFee is not null || listing.Account?.Online is null);
        return new MarketListing(instant ? MarketVenue.Instant : MarketVenue.InPerson, price.Amount, price.Currency, catalog.CurrencyName(price.Currency))
        {
            Name = string.IsNullOrEmpty(name) ? type ?? query.Target.Text : name,
            TypeLine = string.IsNullOrEmpty(name) ? null : type,
            Rarity = Text(item, "rarity"),
            ItemLevel = item.TryGetProperty("ilvl", out var level) && level.TryGetInt32(out var number) && number > 0 ? number : null,
            Corrupted = item.TryGetProperty("corrupted", out var corrupted) && corrupted.ValueKind == JsonValueKind.True,
            Properties = ReadProperties(item),
            Icon = Text(item, "icon"),
            Mods = ReadMods(item),
            Seller = listing.Account?.LastCharacterName ?? listing.Account?.Name,
            IsAfk = listing.Account?.Online?.Status == "afk",
            IsOffline = offline,
            IsPriceHint = price.Type == "~info",
            Indexed = listing.Indexed,
            GoldFee = listing.GoldFee,
            Stock = item.TryGetProperty("stackSize", out var stack) && stack.TryGetInt32(out var count) ? count : null,
            Whisper = instant ? null : listing.Whisper,
            ExaltedValue = rates?.ExaltedPerUnit(price.Currency) is { } rate ? price.Amount * rate : null,
        };
    }

    private static string? Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>젬에서 보여 줄 수치(레벨, 퀄리티)의 번호. 나머지는 스킬 설명이라 길기만 하다.</summary>
    private static readonly HashSet<int> GemProperties = [5, 6];

    /// <summary>거래소가 젬에 붙이는 테두리 번호(frameType).</summary>
    private const int GemFrame = 4;

    /// <summary>아이템의 수치와 초당 피해, 홈, 착용 요구치를 읽는다.</summary>
    public static string? ReadProperties(JsonElement item)
    {
        var lines = new List<string>();
        Add(ReadValues(item, "properties", item.TryGetProperty("frameType", out var frame) && frame.TryGetInt32(out var kind) && kind == GemFrame ? GemProperties : null));

        if (item.TryGetProperty("extended", out var extended) && extended.ValueKind == JsonValueKind.Object && Number("dps") is { } dps)
        {
            var parts = new[] { Number("pdps") is > 0 and var physical ? $"물리 {physical:0.#}" : null, Number("edps") is > 0 and var elemental ? $"원소 {elemental:0.#}" : null };
            Add([$"초당 피해 {dps:0.#} ({string.Join(", ", parts.Where(part => part is not null))})"]);
        }

        if (item.TryGetProperty("sockets", out var sockets) && sockets.ValueKind == JsonValueKind.Array && sockets.GetArrayLength() is > 0 and var count)
        {
            Add([$"홈 {count}개"]);
        }

        if (ReadValues(item, "requirements", null) is { Count: > 0 } needs)
        {
            lines.Add($"요구치: {string.Join(", ", needs)}");
        }

        return lines.Count == 0 ? null : string.Join(" · ", lines);

        void Add(IReadOnlyList<string> values) => lines.AddRange(values);

        double? Number(string name) => extended.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : null;
    }

    private static List<string> ReadValues(JsonElement item, string property, HashSet<int>? types)
    {
        var lines = new List<string>();
        if (!item.TryGetProperty(property, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return lines;
        }

        foreach (var entry in list.EnumerateArray())
        {
            if (Text(entry, "name") is not { } name || !entry.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array
                || (types is not null && !(entry.TryGetProperty("type", out var type) && type.TryGetInt32(out var id) && types.Contains(id))))
            {
                continue;
            }

            // 값은 ["181-421", 색 번호] 모양이다. 이름에 {0}이 있으면 그 자리에 넣는다.
            var texts = values.EnumerateArray()
                .Where(value => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 && value[0].ValueKind == JsonValueKind.String)
                .Select(value => StripMarkup(value[0].GetString()!)).ToList();
            if (texts.Count == 0)
            {
                continue;
            }

            name = StripMarkup(name);
            lines.Add(name.Contains("{0}", StringComparison.Ordinal)
                ? texts.Select((text, index) => (text, index)).Aggregate(name, (line, value) => line.Replace($"{{{value.index}}}", value.text, StringComparison.Ordinal))
                : $"{name} {string.Join(", ", texts)}");
        }

        return lines;
    }

    private static readonly (string Property, string Category)[] ModLists =
    [
        ("enchantMods", "enchant"),
        ("runeMods", "rune"),
        ("implicitMods", "implicit"),
        ("fracturedMods", "fractured"),
        ("explicitMods", "explicit"),
        ("desecratedMods", "desecrated"),
        ("craftedMods", "crafted"),
    ];

    /// <summary>옵션 목록을 읽는다. 거래소는 옵션을 글자 하나로 주기도 하고 { description } 객체로 주기도 한다.</summary>
    public static IReadOnlyList<ListedMod> ReadMods(JsonElement item)
    {
        var mods = new List<ListedMod>();
        foreach (var (property, category) in ModLists)
        {
            if (!item.TryGetProperty(property, out var list) || list.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var mod in list.EnumerateArray())
            {
                var text = mod.ValueKind == JsonValueKind.String ? mod.GetString()
                    : mod.ValueKind == JsonValueKind.Object ? Text(mod, "description")
                    : null;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    mods.Add(new ListedMod(category, StripMarkup(text)));
                }
            }
        }

        return mods;
    }

    /// <summary>"[Resistances|화염] 저항"처럼 도움말 표시가 든 글을 "화염 저항"으로 바꾼다.</summary>
    public static string StripMarkup(string text) => Markup().Replace(text, "$1").ReplaceLineEndings(" ");

    [GeneratedRegex(@"\[(?:[^\]|]*\|)?([^\]|]*)\]")]
    private static partial Regex Markup();
}
