using System.Text.Json;
using Poe2PriceChecker.Core.Parsing;

namespace Poe2PriceChecker.Core.Trade;

/// <summary>거래소 옵션 하나. 예: id "explicit.stat_3299347043", 분류 "explicit".</summary>
public sealed record StatDefinition(string Id, string Category, string Text);

/// <summary>아이템 옵션 줄과 거래소 옵션을 맞춘 결과.</summary>
public sealed record StatMatch(ItemModLine Line, StatDefinition Stat, IReadOnlyList<double> Values)
{
    /// <summary>거래소 검색에 쓰는 값. 값이 둘이면(예: 3~7 피해 추가) 평균을 쓴다.</summary>
    public double? SearchValue => Values.Count == 0 ? null : Values.Average();
}

/// <summary>환전(일괄 거래)으로 시세를 보는 아이템. 예: id "exalted", 이름 "엑잘티드 오브".</summary>
public sealed record ExchangeItem(string Id, string Text, string Category);

/// <summary>고유 아이템 이름과 베이스 유형.</summary>
public sealed record UniqueItem(string Name, string Type, string Category);

/// <summary>
/// 거래소의 data/stats, data/items, data/static 응답으로 만든 조회표.
/// 서버마다 언어가 달라서(카카오는 한국어) 서버별로 따로 만든다.
/// </summary>
public sealed class TradeCatalog
{
    private static readonly Dictionary<ModKind, string> CategoryByKind = new()
    {
        [ModKind.Explicit] = "explicit",
        [ModKind.Implicit] = "implicit",
        [ModKind.Enchant] = "enchant",
        [ModKind.Rune] = "rune",
        [ModKind.Crafted] = "crafted",
        [ModKind.Fractured] = "fractured",
        [ModKind.Desecrated] = "desecrated",
    };

    private readonly Dictionary<string, List<(StatDefinition Stat, bool[] Slots)>> statsByPattern = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> baseTypeCategory = new(StringComparer.Ordinal);
    private readonly List<string> baseTypesLongestFirst;
    private readonly Dictionary<string, UniqueItem> uniquesByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ExchangeItem> exchangeByText = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ExchangeItem> exchangeById = new(StringComparer.Ordinal);

    private TradeCatalog(string statsJson, string itemsJson, string staticJson)
    {
        LoadStats(statsJson);
        LoadItems(itemsJson);
        LoadStatic(staticJson);
        baseTypesLongestFirst = baseTypeCategory.Keys.OrderByDescending(type => type.Length).ToList();
    }

    public int StatCount => statsByPattern.Values.Sum(list => list.Count);

    public static TradeCatalog Load(string statsJson, string itemsJson, string staticJson) =>
        new(statsJson, itemsJson, staticJson);

    /// <summary>아이템 옵션 줄에 맞는 거래소 옵션을 찾는다. 못 찾으면 null.</summary>
    public StatMatch? MatchStat(ItemModLine line, ClientStrings strings)
    {
        var (pattern, values) = StatText.FromItemLine(line.Text);
        var match = Find(pattern, values, line);
        if (match is not null)
        {
            return match;
        }

        // "10% reduced X"는 거래소에서 "#% increased X"에 -10을 넣어 찾는다.
        foreach (var (negative, positive) in strings.NegationPairs)
        {
            if (!pattern.Contains(negative, StringComparison.Ordinal))
            {
                continue;
            }

            var flipped = pattern.Replace(negative, positive, StringComparison.Ordinal);
            match = Find(flipped, values.Select(value => -value).ToList(), line);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private StatMatch? Find(string pattern, IReadOnlyList<double> values, ItemModLine line)
    {
        if (!statsByPattern.TryGetValue(pattern, out var candidates))
        {
            return null;
        }

        var wanted = CategoryByKind[line.Kind];
        var chosen = candidates.FirstOrDefault(candidate => candidate.Stat.Category == wanted);
        if (chosen.Stat is null)
        {
            // 분류가 다른 옵션만 있으면 고정/추가 옵션이 아닌 일반 옵션 쪽을 고른다.
            chosen = candidates.FirstOrDefault(candidate => candidate.Stat.Category == "explicit");
        }

        if (chosen.Stat is null)
        {
            return null;
        }

        var picked = new List<double>();
        for (var i = 0; i < chosen.Slots.Length && i < values.Count; i++)
        {
            if (chosen.Slots[i])
            {
                picked.Add(values[i]);
            }
        }

        return new StatMatch(line, chosen.Stat, picked);
    }

    /// <summary>
    /// 거래소 검색에 쓸 베이스 유형을 찾는다.
    /// 마법 아이템은 이름에 접두·접미어가 붙어 있어 가장 긴 베이스 이름을 찾아 쓴다.
    /// </summary>
    public string? ResolveBaseType(ParsedItem item)
    {
        if (baseTypeCategory.ContainsKey(item.TypeLine))
        {
            return item.TypeLine;
        }

        if (item.Rarity == ItemRarity.Magic)
        {
            return baseTypesLongestFirst.FirstOrDefault(type => item.TypeLine.Contains(type, StringComparison.Ordinal));
        }

        return null;
    }

    public UniqueItem? FindUnique(string name) => uniquesByName.GetValueOrDefault(name);

    public ExchangeItem? FindExchangeItem(string text) => exchangeByText.GetValueOrDefault(text.Trim());

    /// <summary>"exalted" 같은 화폐 id를 "엑잘티드 오브"처럼 화면용 이름으로 바꾼다.</summary>
    /// <summary>거래소 화폐 id로 환전 아이템을 찾는다. 없으면 null.</summary>
    public ExchangeItem? FindExchangeById(string id) => exchangeById.GetValueOrDefault(id);

    public string CurrencyName(string id) => exchangeById.TryGetValue(id, out var item) ? item.Text : id;

    private void LoadStats(string json)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var group in document.RootElement.GetProperty("result").EnumerateArray())
        {
            var category = group.GetProperty("id").GetString() ?? string.Empty;
            if (category is "pseudo" or "skill" or "sanctum")
            {
                continue;
            }

            foreach (var entry in group.GetProperty("entries").EnumerateArray())
            {
                var id = entry.GetProperty("id").GetString();
                var text = entry.GetProperty("text").GetString();
                if (id is null || text is null || text.Contains('\n') || entry.TryGetProperty("option", out _))
                {
                    continue;
                }

                var (pattern, slots) = StatText.FromTradeText(text);
                if (!statsByPattern.TryGetValue(pattern, out var list))
                {
                    list = [];
                    statsByPattern[pattern] = list;
                }

                list.Add((new StatDefinition(id, category, text), slots));
            }
        }
    }

    private void LoadItems(string json)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var group in document.RootElement.GetProperty("result").EnumerateArray())
        {
            var category = group.GetProperty("id").GetString() ?? string.Empty;
            foreach (var entry in group.GetProperty("entries").EnumerateArray())
            {
                var type = entry.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
                if (string.IsNullOrEmpty(type))
                {
                    continue;
                }

                var isUnique = entry.TryGetProperty("flags", out var flags)
                    && flags.TryGetProperty("unique", out var unique)
                    && unique.ValueKind == JsonValueKind.True;

                if (isUnique && entry.TryGetProperty("name", out var nameElement) && nameElement.GetString() is { Length: > 0 } name)
                {
                    uniquesByName.TryAdd(name, new UniqueItem(name, type, category));
                }
                else
                {
                    baseTypeCategory.TryAdd(type, category);
                }
            }
        }
    }

    private void LoadStatic(string json)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var group in document.RootElement.GetProperty("result").EnumerateArray())
        {
            var category = group.GetProperty("id").GetString() ?? string.Empty;
            foreach (var entry in group.GetProperty("entries").EnumerateArray())
            {
                var id = entry.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                var text = entry.TryGetProperty("text", out var textElement) ? textElement.GetString() : null;
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(text) || id == "sep")
                {
                    continue;
                }

                var item = new ExchangeItem(id, text, category);
                exchangeByText.TryAdd(text, item);
                exchangeById.TryAdd(id, item);
            }
        }
    }
}
