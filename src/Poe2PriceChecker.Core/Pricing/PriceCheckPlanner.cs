using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>사용자 설정 중 검색에 쓰는 값.</summary>
public sealed record PriceCheckOptions(string League, string Status = ListingStatus.Securable, int StatMinPercent = 90);

/// <summary>읽은 아이템으로 검색 계획을 세운다. 네트워크를 쓰지 않는다.</summary>
public static class PriceCheckPlanner
{
    /// <summary>환전 검색에서 대가로 받을 화폐. 거래소 화폐 id다.</summary>
    public static readonly string[] DefaultHaveCurrencies = ["exalted", "divine", "chaos"];

    private static readonly HashSet<ModKind> EnabledByDefault = [ModKind.Explicit, ModKind.Fractured, ModKind.Desecrated, ModKind.Crafted];

    public static PriceCheckPlan Create(ParsedItem item, TradeCatalog catalog, ClientStrings strings, PriceCheckOptions options)
    {
        if (IsExchangeCandidate(item) && catalog.FindExchangeItem(item.TypeLine) is { } exchangeItem)
        {
            return new PriceCheckPlan
            {
                Item = item,
                Mode = PriceCheckMode.Exchange,
                League = options.League,
                Status = ListingStatus.Online,
                ExchangeWant = exchangeItem,
                ExchangeHave = DefaultHaveCurrencies.Where(id => id != exchangeItem.Id).ToList(),
            };
        }

        var (stats, unmatched) = MatchStats(item, catalog, strings, options);
        var category = ItemClasses.TradeCategory(item.ItemClass);

        if (item.Rarity == ItemRarity.Unique)
        {
            var unique = item.Name is null ? null : catalog.FindUnique(item.Name);
            foreach (var stat in stats)
            {
                // 고유 아이템은 이름만으로 먼저 찾고, 옵션은 사용자가 켤 때만 넣는다.
                stat.Enabled = false;
            }

            return new PriceCheckPlan
            {
                Item = item,
                Mode = PriceCheckMode.Search,
                League = options.League,
                Status = options.Status,
                Name = item.Unidentified ? null : item.Name,
                BaseType = unique?.Type ?? item.TypeLine,
                Category = category,
                RarityOption = "unique",
                Stats = stats,
                // 고유 아이템은 이름으로 찾으므로, 옵션으로 못 바꾼 줄(대개 배경 이야기 글)은 보여 주지 않는다.
                UnmatchedMods = [],
            };
        }

        if (item.Rarity == ItemRarity.Gem)
        {
            return new PriceCheckPlan
            {
                Item = item,
                Mode = PriceCheckMode.Search,
                League = options.League,
                Status = options.Status,
                BaseType = item.TypeLine,
                Stats = [],
                UnmatchedMods = [],
            };
        }

        var baseType = catalog.ResolveBaseType(item) ?? (item.Rarity == ItemRarity.Rare ? item.TypeLine : null);
        return new PriceCheckPlan
        {
            Item = item,
            Mode = PriceCheckMode.Search,
            League = options.League,
            Status = options.Status,
            BaseType = baseType,
            Category = category,
            RarityOption = "nonunique",
            Stats = stats,
            UnmatchedMods = unmatched,
            // 옵션이 있는 장비는 같은 종류 전체에서 비교하는 편이 시세에 가깝다.
            UseBaseType = baseType is not null && (category is null || stats.Count == 0),
        };
    }

    private static bool IsExchangeCandidate(ParsedItem item) =>
        item.Rarity is ItemRarity.Currency or ItemRarity.Normal or ItemRarity.Unknown or ItemRarity.DivinationCard;

    private static (List<StatFilter> Stats, List<ItemModLine> Unmatched) MatchStats(
        ParsedItem item, TradeCatalog catalog, ClientStrings strings, PriceCheckOptions options)
    {
        var stats = new List<StatFilter>();
        var unmatched = new List<ItemModLine>();
        foreach (var line in item.Mods)
        {
            var match = catalog.MatchStat(line, strings, item.ItemClass);
            if (match is null)
            {
                unmatched.Add(line);
                continue;
            }

            var value = match.SearchValue;
            var positive = value is > 0;
            stats.Add(new StatFilter
            {
                Match = match,
                Enabled = positive && EnabledByDefault.Contains(line.Kind),
                Min = positive ? Math.Floor(value!.Value * options.StatMinPercent / 100.0) : null,
            });
        }

        return (stats, unmatched);
    }
}
