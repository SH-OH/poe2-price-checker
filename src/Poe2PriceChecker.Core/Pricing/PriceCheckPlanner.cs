using System.Globalization;
using System.Text.RegularExpressions;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;
using Poe2PriceChecker.Core.Valuables;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>사용자 설정 중 검색에 쓰는 값.</summary>
public sealed record PriceCheckOptions(string League, string Status = ListingStatus.Securable, int StatMinPercent = 100);

/// <summary>읽은 아이템으로 검색 계획을 세운다. 네트워크를 쓰지 않는다.</summary>
public static partial class PriceCheckPlanner
{
    /// <summary>환전 검색에서 대가로 받을 화폐. 거래소 화폐 id다.</summary>
    public static readonly string[] DefaultHaveCurrencies = ["exalted", "divine", "chaos"];

    private static readonly HashSet<ModKind> EnabledByDefault = [ModKind.Explicit, ModKind.Fractured, ModKind.Desecrated, ModKind.Crafted];

    public static PriceCheckPlan Create(ParsedItem item, TradeCatalog catalog, ClientStrings strings, PriceCheckOptions options, ValuableCatalog? valuables = null)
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

            var rareUnique = valuables?.Find(item, unique?.Type ?? item.TypeLine, stats);
            return new PriceCheckPlan
            {
                Item = item,
                Mode = PriceCheckMode.Search,
                League = options.League,
                Status = options.Status,
                Valuable = rareUnique,
                ExcludeCorrupted = rareUnique is not null,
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
                Values = GemValues(item),
                UnmatchedMods = [],
            };
        }

        var baseType = catalog.ResolveBaseType(item) ?? (item.Rarity == ItemRarity.Rare ? item.TypeLine : null);
        var valuable = valuables?.Find(item, baseType, stats);
        var plain = item.Rarity is ItemRarity.Normal or ItemRarity.Magic && ItemClasses.IsGear(category);
        if (item.Rarity == ItemRarity.Magic)
        {
            KeepTier(stats, valuable?.Item.Stat);
        }

        var extraSockets = ItemClasses.ExtraSockets(category) is { } extra && item.Sockets >= extra ? item.Sockets : null;
        var target = valuable is { Unidentified: false } ? valuable.Item : null;
        List<ValueFilter> values = [];
        if (item.Rarity == ItemRarity.Rare)
        {
            values = category == Waystone ? WaystoneValues(item, strings) : WeaponValues(item, category, stats, strings, options);
        }

        var isWaystone = category == Waystone && values.Exists(value => value.Enabled);
        if (isWaystone)
        {
            // 경로석의 옵션은 몬스터를 강하게 하는 것이라, 값은 그 대가로 오르는 출현 확률과 희귀도가 정한다.
            stats.ForEach(stat => stat.Enabled = false);
        }

        return new PriceCheckPlan
        {
            Item = item,
            Mode = PriceCheckMode.Search,
            League = options.League,
            Status = options.Status,
            BaseType = baseType,
            Category = category,
            // 희귀까지 섞으면 옵션 단계가 낮은 값싼 희귀가 먼저 나와서, 흰 장비와 마법 장비는 같은 희귀도끼리만 견준다.
            RarityOption = plain ? (item.Rarity == ItemRarity.Normal ? "normal" : "magic") : "nonunique",
            Stats = stats,
            Values = values,
            UnmatchedMods = unmatched,
            // 옵션이 있는 장비는 같은 종류 전체에서 비교하는 편이 시세에 가깝다. 흰 장비에는 고정 옵션뿐이라 베이스로 찾는다.
            UseBaseType = baseType is not null && (category is null || stats.Count == 0 || item.Rarity == ItemRarity.Normal || target?.Base is not null
                // 경로석은 베이스가 곧 등급이다.
                || category == Waystone),
            // 흰 장비는 재료로 쓰므로 아이템 레벨과 홈의 수가 값을 정한다.
            MinItemLevel = target?.MinItemLevel ?? (item.ItemLevel is { } level && plain && item.Rarity == ItemRarity.Normal ? Math.Min(level, TopItemLevel(category)) : item.ItemLevel),
            UseItemLevel = item.ItemLevel is not null && plain && (item.Rarity == ItemRarity.Normal || target?.MinItemLevel is not null),
            MinSockets = extraSockets,
            UseSockets = extraSockets is not null && plain,
            ExcludeCorrupted = plain && !item.Corrupted,
            OnePerSeller = target is not null,
            Valuable = valuable,
        };
    }

    internal const string Waystone = "map.waystone";

    /// <summary>때려서 피해를 주는 무기. 나머지 무기는 주문이나 소환수 옵션이 값을 정한다.</summary>
    private static readonly HashSet<string> AttackWeapons = [.. ItemClasses.All.Select(entry => entry.TradeCategory)
        .Where(category => category.StartsWith("weapon.", StringComparison.Ordinal) && category is not ("weapon.wand" or "weapon.staff" or "weapon.sceptre"))];

    /// <summary>
    /// 물리 무기의 초당 물리 피해. 거래소는 퀄리티를 20%까지 올렸을 때의 값으로 견주므로 똑같이 계산한다.
    /// 처음에는 켜지 않는다. 옵션 대신 이것으로만 찾으면 값이 낮게 나오는 무기가 더 많아서, 옵션으로 찾은 무기가 훨씬 약할 때만 쓴다(PhysicalDps).
    /// </summary>
    private static List<ValueFilter> WeaponValues(ParsedItem item, string? category, List<StatFilter> stats, ClientStrings strings, PriceCheckOptions options)
    {
        if (category is null || !AttackWeapons.Contains(category) || item.Unidentified
            || Average(item, strings.PhysicalDamage) is not (> 0 and var physical)
            || !item.Properties.TryGetValue(strings.AttacksPerSecond, out var speedText) || Numbers(speedText) is not [> 0 and var speed, ..]
            || physical < strings.OtherDamage.Sum(label => Average(item, label)))
        {
            return [];
        }

        if (!stats.Exists(PhysicalDps.Includes))
        {
            return [];
        }

        var quality = item.Quality ?? 0;
        var dps = physical * speed * (100 + Math.Max(quality, 20)) / (100 + quality);
        return [new ValueFilter { Filter = TradeFilters.Get(PhysicalDps.FilterId), Min = Math.Floor(dps * options.StatMinPercent / 100.0), Note = "물리 피해와 공격 속도 옵션을 합친 값, 퀄리티 20% 기준" }];
    }

    /// <summary>
    /// 카카오 매물 11개로 견줘 보니(2026-12-31) 등급에 출현 확률과 희귀도만 더하면 비싼 경로석이 여전히 싸게 나왔고,
    /// 몬스터 희귀도까지 넣어야 올린 값에 가까워졌다. 로그인하지 않아도 셋까지는 거래소가 받는다.
    /// </summary>
    private static List<ValueFilter> WaystoneValues(ParsedItem item, ClientStrings strings) =>
    [
        .. strings.WaystoneProperties
            .Select(entry => (entry.FilterId, Value: item.Properties.TryGetValue(entry.Label, out var text) && Numbers(text) is [var value, ..] ? value : 0))
            .Where(entry => entry.Value > 0)
            .Select(entry => new ValueFilter { Filter = TradeFilters.Get(entry.FilterId), Enabled = entry.FilterId is "map_bonus" or "map_iir" or "map_rare_monsters", Min = entry.Value }),
    ];

    /// <summary>홈이 둘인 젬은 가장 흔한 젬이라 가릴 것이 없다.</summary>
    private static List<ValueFilter> GemValues(ParsedItem item) =>
        item.Sockets is > 2 and var sockets ? [new ValueFilter { Filter = TradeFilters.Get("gem_sockets"), Enabled = true, Min = sockets }] : [];

    /// <summary>"26-35 (augmented), 4-64" 같은 피해 줄의 평균을 모두 더한 값. 줄이 없으면 0.</summary>
    private static double Average(ParsedItem item, string label) =>
        item.Properties.TryGetValue(label, out var text) ? DamageRange().Matches(text).Sum(range => (double.Parse(range.Groups[1].Value, CultureInfo.InvariantCulture) + double.Parse(range.Groups[2].Value, CultureInfo.InvariantCulture)) / 2) : 0;

    private static double[] Numbers(string text) => [.. DecimalNumber().Matches(text).Select(number => double.Parse(number.Value, CultureInfo.InvariantCulture))];

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*[-–]\s*(\d+(?:\.\d+)?)")]
    private static partial Regex DamageRange();

    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex DecimalNumber();

    /// <summary>가장 높은 옵션 단계가 붙기 시작하는 아이템 레벨(1.0.1). 이보다 높아도 값은 거의 같다.</summary>
    private static int TopItemLevel(string? category) => category?.StartsWith("flask.", StringComparison.Ordinal) == true ? 83 : 82;

    /// <summary>
    /// 마법 아이템은 옵션이 한두 개뿐이라 옵션의 단계가 값을 정한다. 최솟값을 그 단계의 시작 값까지 올려 아래 단계가 섞이지 않게 한다.
    /// 비싼 아이템 목록의 옵션이면 그 옵션만 남긴다. 나머지 옵션은 대개 지우고 새로 붙이기 때문이다.
    /// </summary>
    private static void KeepTier(List<StatFilter> stats, ValuableStat? wanted)
    {
        foreach (var stat in stats)
        {
            if (wanted is not null)
            {
                stat.Enabled = stat.Match.Stat.Is(wanted.Id);
                if (stat.Enabled)
                {
                    stat.Min = wanted.Min;
                }
            }
            else if (stat.Min is { } min && stat.Match.Ranges is { Count: > 0 } ranges && ranges.All(range => range is not null))
            {
                stat.Min = Math.Max(min, ranges.Average(range => range!.Min));
            }
        }
    }

    /// <summary>비싼 아이템 목록에 있는 것 하나의 검색 계획. 이름이 거래소 데이터에 없으면 null을 돌려준다.</summary>
    public static PriceCheckPlan? CreateFor(ValuableItem target, TradeCatalog catalog, GameLanguage language, PriceCheckOptions options)
    {
        var baseType = target.Base?.NameFor(language);
        var name = target.Unique?.NameFor(language);
        if ((baseType is not null && !catalog.IsBaseType(baseType)) || (name is not null && catalog.FindUnique(name) is null))
        {
            return null;
        }

        return new PriceCheckPlan
        {
            Item = new ParsedItem
            {
                Language = language,
                RawText = string.Empty,
                Rarity = target.Rarity switch { "normal" => ItemRarity.Normal, "magic" => ItemRarity.Magic, _ => ItemRarity.Unique },
                TypeLine = target.Title,
            },
            Mode = PriceCheckMode.Search,
            League = options.League,
            Status = options.Status,
            Name = name,
            BaseType = baseType,
            Category = target.Category,
            RarityOption = target.Rarity,
            UseBaseType = baseType is not null,
            MinItemLevel = target.MinItemLevel,
            UseItemLevel = target.MinItemLevel is not null,
            MinSockets = target.MinSockets,
            UseSockets = target.MinSockets is not null,
            ExcludeCorrupted = true,
            OnePerSeller = true,
            Valuable = new ValuableMatch(target, Unidentified: false),
            Stats = target.Stat is not { } stat ? [] :
            [
                new StatFilter
                {
                    Match = new StatMatch(new ItemModLine(stat.Text, ModKind.Explicit), Definition(stat.Id, stat.Text, catalog), []),
                    Enabled = true,
                    Min = stat.Min,
                },
            ],
        };
    }

    /// <summary>
    /// 빌드 찾기의 "시세 보기" 계획. 아이템을 복사하지 않고 이름이나 아이템 종류로 찾는다.
    /// 이름은 고유 아이템, 화폐류, 베이스 유형 순서로 찾아보고, 거래소 데이터에 없으면 null을 돌려준다.
    /// maxLevel은 찰 수 있는 레벨이다.
    /// </summary>
    public static PriceCheckPlan? CreateFor(BuildPrice price, int? maxLevel, TradeCatalog catalog, ClientStrings strings, GameLanguage language, PriceCheckOptions options)
    {
        var name = price.Item?.NameFor(language);
        if (name is not null)
        {
            if (catalog.FindUnique(name) is { } unique)
            {
                var plan = Create(new ParsedItem { Language = language, RawText = string.Empty, Rarity = ItemRarity.Unique, Name = unique.Name, TypeLine = unique.Type }, catalog, strings, options);
                // 같은 고유 아이템이라도 이 옵션이 붙은 것만 쓸모 있을 때가 있다(저주 스킬 레벨이 붙은 최정점 등).
                plan.Stats.AddRange(FiltersFor(price, catalog));
                return plan;
            }

            if (catalog.FindExchangeItem(name) is not null)
            {
                return Create(new ParsedItem { Language = language, RawText = string.Empty, Rarity = ItemRarity.Currency, TypeLine = name }, catalog, strings, options);
            }

            if (!catalog.IsBaseType(name))
            {
                return null;
            }
        }

        return new PriceCheckPlan
        {
            Item = new ParsedItem { Language = language, RawText = string.Empty, Rarity = ItemRarity.Unknown, TypeLine = name ?? price.Label.Split(" (")[0] },
            Mode = PriceCheckMode.Search,
            League = options.League,
            Status = options.Status,
            BaseType = name,
            Category = price.Category,
            RarityOption = "nonunique",
            UseBaseType = name is not null,
            MinWearLevel = price.MinLevel,
            MaxWearLevel = maxLevel,
            UseWearLevel = (price.MinLevel ?? maxLevel) is not null,
            Stats = FiltersFor(price, catalog),
        };
    }

    private static List<StatFilter> FiltersFor(BuildPrice price, TradeCatalog catalog) =>
        (price.Stats ?? []).Select(stat =>
        {
            // 이름이 같은 옵션은 하나로 합쳐져 있으므로 id가 여럿이어도 옵션은 하나일 수 있다.
            var wanted = stat.Ids.Select(id => Definition(id, stat.Text, catalog)).DistinctBy(one => one.Id).ToList();
            return new StatFilter
            {
                Match = new StatMatch(new ItemModLine(stat.Text, ModKind.Explicit), wanted[0], []),
                Others = wanted[1..],
                Enabled = !stat.Off,
                Min = stat.Min,
                Max = stat.Max,
            };
        }).ToList();

    private static StatDefinition Definition(string id, string text, TradeCatalog catalog) =>
        catalog.FindStat(id) ?? new StatDefinition(id, id.Split('.')[0], text);

    private static bool IsExchangeCandidate(ParsedItem item) =>
        item.Rarity is ItemRarity.Currency or ItemRarity.Normal or ItemRarity.Unknown or ItemRarity.DivinationCard;

    /// <summary>
    /// 찾을 최솟값. 100%면 내 아이템의 수치 그대로(소수도 그대로) 찾고, 그보다 낮으면 정수로 내린다.
    /// 100%에서도 내리면 1.65가 1이 되어 훨씬 나쁜 매물까지 나온다.
    /// </summary>
    private static double Lowest(double value, int percent) =>
        percent >= 100 ? Math.Floor((value * 100) + 1e-6) / 100 : Math.Floor(value * percent / 100.0);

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
                Min = positive ? Lowest(value!.Value, options.StatMinPercent) : null,
            });
        }

        return (stats, unmatched);
    }
}
