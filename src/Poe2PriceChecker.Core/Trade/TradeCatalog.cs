using System.Text.Json;
using Poe2PriceChecker.Core.Parsing;

namespace Poe2PriceChecker.Core.Trade;

/// <summary>거래소 옵션 하나. 예: id "explicit.stat_3299347043", 분류 "explicit".</summary>
public sealed record StatDefinition(string Id, string Category, string Text)
{
    /// <summary>
    /// 분류와 문구가 똑같은 나머지 옵션의 id. 거래소는 "주문 피해 #% 증폭"을 지팡이, 마법봉, 집중구용으로 따로 등록해 두는데
    /// 화면에서는 가릴 수 없으므로, 하나로 보여 주고 찾을 때는 이 가운데 하나만 붙어 있어도 되게 한다.
    /// </summary>
    public IReadOnlyList<string> SameIds { get; init; } = [];

    /// <summary>이름이 같은 옵션까지 쳐서 이 id의 옵션인지.</summary>
    public bool Is(string id) => Id == id || SameIds.Contains(id);

    /// <summary>수치 자리를 뺀 옵션 이름. 예: "접근해 있는 동료가 주는 피해 증가".</summary>
    public string Name => string.Join(' ', Text.Replace("+#", "#").Replace("#%", "#").Replace("#", " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>아이템 옵션 줄과 거래소 옵션을 맞춘 결과.</summary>
/// <param name="Ranges">Values와 같은 순서의 굴림 범위(고급 복사일 때만). 모르면 null.</param>
public sealed record StatMatch(ItemModLine Line, StatDefinition Stat, IReadOnlyList<double> Values, IReadOnlyList<RollRange?>? Ranges = null)
{
    /// <summary>"40~49"처럼 보여 줄 범위 글. 범위를 모르면 null.</summary>
    public string? RangeText => Ranges is { } ranges && ranges.Any(range => range is not null)
        ? string.Join(", ", ranges.Select(range => range is null ? "?" : $"{Format(range.Min)}~{Format(range.Max)}"))
        : null;

    private static string Format(double value) => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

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
        // 거래소의 "일반" 옵션은 붙은 방법이 달라도 함께 찾는다. "훼손"으로 찾으면 훼손으로 붙은 매물만 나와서,
        // 똑같은 옵션이 붙은 매물 대부분이 빠지고 값이 높게 나온다(2026-12-31 카카오에서 확인).
        [ModKind.Crafted] = "explicit",
        [ModKind.Fractured] = "explicit",
        [ModKind.Desecrated] = "explicit",
    };

    /// <summary>
    /// 무기·방어구에만 붙는 "국지" 옵션의 거래소 번호(분류 접두어를 뺀 부분). 언어와 상관없이 같다.
    /// 거래소는 이 옵션들의 문구 끝에 "(Local)" 같은 꼬리표를 붙이지만, 게임에서 복사한 글에는 꼬리표가 없다.
    /// 꼬리표 글자는 언어마다 달라서, 이 번호들에 붙은 꼬리표를 읽어 국지 꼬리표로 삼는다.
    /// 번호는 공개 도구 Xiletrade의 POE2 옵션 목록에서 확인한 거래소 번호다(코드는 가져오지 않았다).
    /// </summary>
    private static readonly HashSet<string> KnownLocalStats =
    [
        "stat_1062208444", // #% increased Armour (Local)
        "stat_124859000",  // #% increased Evasion Rating (Local)
        "stat_210067635",  // #% increased Attack Speed (Local)
        "stat_53045048",   // # to Evasion Rating (Local)
        "stat_2481353198", // #% increased Block chance (Local)
        "stat_3484657501", // # to Armour (Local)
        "stat_4052037485", // # to maximum Energy Shield (Local)
        "stat_691932474",  // # to Accuracy Rating (Local)
    ];

    /// <summary>국지 옵션이지만 무기에서만 국지인 것. 장갑의 공격 속도·명중은 전역 옵션이다.</summary>
    private static readonly HashSet<string> WeaponOnlyLocalStats = ["stat_210067635", "stat_691932474"];

    private readonly Dictionary<string, List<StatCandidate>> statsByPattern = new(StringComparer.Ordinal);
    private readonly HashSet<string> localQualifiers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> baseTypeCategory = new(StringComparer.Ordinal);
    private readonly List<string> baseTypesLongestFirst;
    private readonly Dictionary<string, UniqueItem> uniquesByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ExchangeItem> exchangeByText = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ExchangeItem> exchangeById = new(StringComparer.Ordinal);
    private readonly List<StatDefinition> searchableStats = [];
    private readonly Dictionary<string, StatDefinition> statsById = new(StringComparer.Ordinal);

    private TradeCatalog(string statsJson, string itemsJson, string staticJson)
    {
        LoadStats(statsJson);
        LoadItems(itemsJson);
        LoadStatic(staticJson);
        baseTypesLongestFirst = baseTypeCategory.Keys.OrderByDescending(type => type.Length).ToList();
    }

    public int StatCount => statsByPattern.Values.Sum(list => list.Count(candidate => candidate.Qualifier is null));

    public static TradeCatalog Load(string statsJson, string itemsJson, string staticJson) =>
        new(statsJson, itemsJson, staticJson);

    /// <summary>
    /// 아이템 옵션 줄에 맞는 거래소 옵션을 찾는다. 못 찾으면 null.
    /// itemClass("한손 검", "Gloves" 등)를 주면 무기·방어구의 국지 옵션을 알맞게 고른다.
    /// </summary>
    public StatMatch? MatchStat(ItemModLine line, ClientStrings strings, string? itemClass = null)
    {
        var (pattern, values) = StatText.FromItemLine(line.Text);
        var match = Find(pattern, values, line, itemClass);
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
            match = Find(flipped, values.Select(value => -value).ToList(), line, itemClass);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private StatMatch? Find(string pattern, IReadOnlyList<double> values, ItemModLine line, string? itemClass)
    {
        if (!statsByPattern.TryGetValue(pattern, out var candidates))
        {
            return null;
        }

        var wanted = CategoryByKind[line.Kind];
        var inCategory = candidates.Where(candidate => candidate.Stat.Category == wanted).ToList();
        if (inCategory.Count == 0)
        {
            // 분류가 다른 옵션만 있으면 고정/추가 옵션이 아닌 일반 옵션 쪽을 고른다. 일반 옵션에 없으면 붙은 방법 그대로 찾는다.
            var other = wanted == "explicit" ? line.Kind.ToString().ToLowerInvariant() : "explicit";
            inCategory = candidates.Where(candidate => candidate.Stat.Category == other).ToList();
        }

        if (Choose(inCategory, itemClass) is not { } chosen)
        {
            return null;
        }

        var picked = new List<double>();
        var pickedRanges = new List<RollRange?>();
        for (var i = 0; i < chosen.Slots.Length && i < values.Count; i++)
        {
            if (chosen.Slots[i])
            {
                picked.Add(values[i]);
                pickedRanges.Add(line.Ranges is { } ranges && i < ranges.Count ? ranges[i] : null);
            }
        }

        return new StatMatch(line, chosen.Stat, picked, line.HasRanges ? pickedRanges : null);
    }

    /// <summary>
    /// 문구가 같은 거래소 옵션이 여럿일 때 아이템 종류에 맞는 것을 고른다.
    /// 무기는 국지 옵션(예: 이 무기의 공격 속도), 방어구는 방어 수치의 국지 옵션을 고르고,
    /// 그 밖에는 아이템 종류 이름이 든 꼬리표(예: 주얼의 "(Jewel)"), 없으면 꼬리표 없는 옵션을 고른다.
    /// </summary>
    private StatCandidate? Choose(List<StatCandidate> candidates, string? itemClass)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        var category = Pricing.ItemClasses.TradeCategory(itemClass) ?? string.Empty;
        var isWeapon = category.StartsWith("weapon.", StringComparison.Ordinal);
        var isArmour = category.StartsWith("armour.", StringComparison.Ordinal) && category != "armour.quiver";
        var locals = candidates.Where(IsLocal).ToList();
        if (isWeapon && locals.Count > 0)
        {
            return locals[0];
        }

        if (isArmour && locals.FirstOrDefault(candidate => !WeaponOnlyLocalStats.Contains(StatNumber(candidate.Stat.Id))) is { Stat: not null } armourLocal)
        {
            return armourLocal;
        }

        var others = candidates.Where(candidate => !IsLocal(candidate)).ToList();
        if (itemClass is not null
            && others.FirstOrDefault(candidate => candidate.Qualifier is not null && itemClass.Contains(candidate.Qualifier!, StringComparison.OrdinalIgnoreCase)) is { Stat: not null } sameKind)
        {
            return sameKind;
        }

        if (others.FirstOrDefault(candidate => candidate.Qualifier is null) is { Stat: not null } plain)
        {
            return plain;
        }

        return others.Count > 0 ? others[0] : locals[0];
    }

    private bool IsLocal(StatCandidate candidate) =>
        KnownLocalStats.Contains(StatNumber(candidate.Stat.Id))
        || (candidate.Qualifier is { } qualifier && localQualifiers.Contains(qualifier));

    private static string StatNumber(string id)
    {
        var dot = id.IndexOf('.');
        return dot < 0 ? id : id[(dot + 1)..];
    }

    /// <summary>찾은 국지 꼬리표. 기록용.</summary>
    public IReadOnlyCollection<string> LocalQualifiers => localQualifiers;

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

        // "특출난 대검"처럼 상태를 알리는 말이 붙은 이름.
        var name = item.TypeLine;
        foreach (var prefix in (item.Language == GameLanguage.Korean ? ClientStrings.Korean : ClientStrings.English).BasePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal) && baseTypeCategory.ContainsKey(name = name[prefix.Length..]))
            {
                return name;
            }
        }

        if (item.Rarity == ItemRarity.Magic)
        {
            return baseTypesLongestFirst.FirstOrDefault(type => item.TypeLine.Contains(type, StringComparison.Ordinal));
        }

        return null;
    }

    /// <summary>거래소에 있는 고유 아이템 이름.</summary>
    public IReadOnlyCollection<string> UniqueNames => uniquesByName.Keys;

    /// <summary>거래소에 있는 고유 아이템. 이름마다 하나씩이다.</summary>
    public IReadOnlyCollection<UniqueItem> Uniques => uniquesByName.Values;

    /// <summary>거래소에 있는 베이스 유형(장비, 젬, 화폐 등)과 큰 분류. 예: "사파이어 반지" → "accessory".</summary>
    public IReadOnlyDictionary<string, string> BaseTypes => baseTypeCategory;

    /// <summary>화폐 거래소에서 사고파는 아이템 (화폐, 룬, 에센스, 경로석 등).</summary>
    public IReadOnlyCollection<ExchangeItem> ExchangeItems => exchangeById.Values;

    /// <summary>검색 조건으로 고를 수 있는 옵션. 유사(합계) 옵션도 들어 있다. 이름이 같은 옵션은 하나로 합쳤고, 순서는 거래소와 같다.</summary>
    public IReadOnlyList<StatDefinition> SearchableStats => searchableStats;

    /// <summary>거래소 id로 옵션을 찾는다. 이름이 같은 옵션은 어느 id로 찾아도 같은 것이 나온다. 없으면 null.</summary>
    public StatDefinition? FindStat(string id) => statsById.GetValueOrDefault(id);

    public UniqueItem? FindUnique(string name) => uniquesByName.GetValueOrDefault(name);

    public bool IsBaseType(string name) => baseTypeCategory.ContainsKey(name);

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
            var byText = new Dictionary<string, StatDefinition>(StringComparer.Ordinal);
            foreach (var same in group.GetProperty("entries").EnumerateArray()
                .Select(entry => (Id: entry.GetProperty("id").GetString(), Text: entry.GetProperty("text").GetString()))
                .Where(entry => entry is { Id: not null, Text.Length: > 0 }).GroupBy(entry => entry.Text!, entry => entry.Id!))
            {
                var ids = same.Distinct().ToList();
                var stat = new StatDefinition(ids[0], category, same.Key) { SameIds = ids.Count > 1 ? ids[1..] : [] };
                searchableStats.Add(stat);
                byText[stat.Text] = stat;
                foreach (var id in ids)
                {
                    statsById.TryAdd(id, stat);
                }
            }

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

                // 이름이 같은 옵션은 첫 번째 것 하나로 다룬다.
                var stat = byText[text];
                if (stat.Id != id)
                {
                    continue;
                }

                var (pattern, slots) = StatText.FromTradeText(text);
                Add(pattern, new StatCandidate(stat, slots, null));

                // 거래소는 "#% increased Attack Speed (Local)"처럼 끝에 꼬리표를 붙여 같은 문구를 나눈다.
                // 게임에서 복사한 글에는 꼬리표가 없으므로, 꼬리표를 뗀 문구로도 찾을 수 있게 한다.
                if (StatText.SplitQualifier(text) is { } split)
                {
                    var (barePattern, bareSlots) = StatText.FromTradeText(split.Text);
                    Add(barePattern, new StatCandidate(stat, bareSlots, split.Qualifier));
                    if (KnownLocalStats.Contains(StatNumber(id)))
                    {
                        localQualifiers.Add(split.Qualifier);
                    }
                }
            }
        }
    }

    private void Add(string pattern, StatCandidate candidate)
    {
        if (!statsByPattern.TryGetValue(pattern, out var list))
        {
            list = [];
            statsByPattern[pattern] = list;
        }

        list.Add(candidate);
    }

    /// <summary>거래소 옵션 하나. Qualifier는 문구 끝 괄호 꼬리표("Local", "Jewel" 등)이고, 원래 문구로 찾았으면 null.</summary>
    private readonly record struct StatCandidate(StatDefinition Stat, bool[] Slots, string? Qualifier);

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
