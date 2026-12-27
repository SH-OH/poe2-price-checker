using System.Text.Json;
using System.Text.RegularExpressions;

namespace Poe2PriceChecker.Core.Search;

/// <summary>홈에 박힌 룬이나 영혼 핵, 우상. 같은 것이 여러 개면 하나로 묶는다.</summary>
public sealed record SocketedAugment(string Name, string? Icon, int Count)
{
    /// <summary>예: "상위 철 룬 ×2". 하나면 이름만.</summary>
    public string Label => Count > 1 ? $"{Name} ×{Count}" : Name;
}

/// <summary>
/// 증강물과 그것이 이 아이템에 준 효과. 거래소는 같은 효과를 더해서 주므로, 효과를 나눠 가진 증강물(예: 빙하 룬과 상위 빙하 룬)은 한 묶음이다.
/// </summary>
public sealed record AugmentGroup(IReadOnlyList<SocketedAugment> Augments, IReadOnlyList<ListedMod> Mods)
{
    public string Label => string.Join(" + ", Augments.Select(augment => augment.Label));
}

/// <summary>장비의 증강물 홈(소켓)과 거기에 박힌 것.</summary>
public sealed partial record ItemSockets
{
    /// <summary>홈의 수. 채운 홈과 빈 홈을 모두 센다.</summary>
    public int Count { get; init; }

    /// <summary>채운 홈에 박힌 것의 아이콘. 홈 순서대로다. 아이콘을 모르면 그 자리가 null.</summary>
    public IReadOnlyList<string?> FilledIcons { get; init; } = [];
    public IReadOnlyList<AugmentGroup> Groups { get; init; } = [];

    /// <summary>어느 증강물이 준 것인지 알아내지 못한 효과.</summary>
    public IReadOnlyList<ListedMod> OtherMods { get; init; } = [];

    /// <summary>"결속됨" 효과. 샤먼 전직의 "마지의 지혜"를 찍은 캐릭터만 받는다.</summary>
    public IReadOnlyList<ListedMod> BondedMods { get; init; } = [];

    public int Filled => FilledIcons.Count;
    public int Empty => Count - Filled;

    /// <summary>예: "2개 채움, 1개 비어 있음".</summary>
    public string StateText => Filled == 0 ? "모두 비어 있음" : Empty == 0 ? "모두 채움" : $"{Filled}개 채움, {Empty}개 비어 있음";

    /// <summary>한 줄로 줄인 글. 예: "소켓(홈) 3개: 상위 철 룬 ×2, 1개 비어 있음".</summary>
    public string Summary => $"소켓(홈) {Count}개: " + string.Join(", ", Groups.SelectMany(group => group.Augments).Select(augment => augment.Label)
        .Concat(Empty > 0 ? [Filled == 0 ? StateText : $"{Empty}개 비어 있음"] : []));

    /// <summary>매물의 홈을 읽는다. 홈이 없거나 젬이면 null. mods는 같은 매물에서 읽은 옵션이다.</summary>
    public static ItemSockets? Read(JsonElement item, IReadOnlyList<ListedMod> mods)
    {
        if (ItemSearchService.IsGem(item) || !item.TryGetProperty("sockets", out var sockets) || sockets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var augments = ReadAugments(item);
        var count = Math.Max(sockets.GetArrayLength(), augments.Count);
        if (count == 0)
        {
            return null;
        }

        var given = mods.Where(mod => mod.Category == "rune").ToList();
        var effects = given.Where(mod => !mod.Bonded).ToList();
        var groups = Match(augments, effects);
        var known = groups.SelectMany(group => group.Mods).ToHashSet();
        return new ItemSockets
        {
            Count = count,
            FilledIcons = [.. augments.Select(augment => augment.Icon)],
            Groups = groups,
            OtherMods = [.. effects.Where(mod => !known.Contains(mod))],
            BondedMods = [.. given.Where(mod => mod.Bonded)],
        };
    }

    /// <summary>박힌 것을 홈 순서대로 읽는다. 아이템이 주는 스킬 젬도 같은 목록에 있지만 홈 번호(socket)가 없다.</summary>
    private static List<Augment> ReadAugments(JsonElement item)
    {
        var found = new List<(int Socket, Augment Augment)>();
        if (item.TryGetProperty("socketedItems", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object
                    && entry.TryGetProperty("socket", out var socket) && socket.ValueKind == JsonValueKind.Number && socket.TryGetInt32(out var number)
                    && (Text(entry, "typeLine") ?? Text(entry, "baseType")) is { Length: > 0 } name)
                {
                    found.Add((number, new Augment(name, Text(entry, "icon"), ReadLines(entry))));
                }
            }
        }

        return [.. found.OrderBy(entry => entry.Socket).Select(entry => entry.Augment)];
    }

    /// <summary>
    /// 증강물의 설명을 읽는다. "무도 무기: 물리 피해 18% 증가", "방어구: ..."처럼 끼울 곳마다 효과가 다르다.
    /// 효과가 여럿이면 "무도 무기:"만 적힌 줄 아래에 효과가 이어진다.
    /// </summary>
    private static List<AugmentLine> ReadLines(JsonElement augment)
    {
        var lines = new List<AugmentLine>();
        if (!augment.TryGetProperty("explicitMods", out var mods) || mods.ValueKind != JsonValueKind.Array)
        {
            return lines;
        }

        var place = string.Empty;
        foreach (var mod in mods.EnumerateArray())
        {
            var raw = mod.ValueKind == JsonValueKind.String ? mod.GetString() : mod.ValueKind == JsonValueKind.Object ? Text(mod, "description") : null;
            var text = ItemSearchService.StripMarkup(raw ?? string.Empty).Trim();
            if (text.EndsWith(':'))
            {
                place = text[..^1];
                continue;
            }

            var colon = text.IndexOf(": ", StringComparison.Ordinal);
            if (colon > 0)
            {
                place = text[..colon];
            }

            if (text.Length > 0)
            {
                lines.Add(new AugmentLine(place, PatternOf(text), PatternOf(text[(colon > 0 ? colon + 2 : 0)..])));
            }
        }

        return lines;
    }

    /// <summary>
    /// 증강물과 아이템에 적힌 효과를 글로 짝짓는다. 수치는 여러 개를 더했거나 아이템이 키웠을 수 있어 보지 않는다.
    /// 다른 곳에 끼웠을 때의 설명이 우연히 아이템의 다른 효과와 같을 수 있으므로(예: 갑옷에 끼운 룬의 "지팡이" 설명), 증강물마다 끼운 곳을 하나만 고른다.
    /// </summary>
    private static List<AugmentGroup> Match(IReadOnlyList<Augment> augments, IReadOnlyList<ListedMod> effects)
    {
        var patterns = effects.Select(mod => PatternOf(mod.Text)).ToList();
        var groups = augments.GroupBy(augment => augment.Name).Select(same => (
            Augments: new List<SocketedAugment> { new(same.Key, same.First().Icon, same.Count()) },
            Mods: new HashSet<int>(),
            same.First().Lines,
            // 끼운 곳의 설명은 모두 아이템에 적혀 있다.
            Places: same.First().Lines.GroupBy(line => line.Place).Where(place => place.All(line => patterns.Any(line.Is))).ToList())).ToList();

        // 끼운 곳이 뻔한 것부터 정한다. 그다음은 아직 주인이 없는 효과를 설명하는 곳, 다른 증강물도 끼운 곳 순서로 고른다.
        var places = new HashSet<string>();
        foreach (var group in groups.Where(group => group.Places.Count > 0).OrderBy(group => group.Places.Count))
        {
            var place = group.Places.OrderByDescending(place => Find(place).Count(index => !IsOwned(index))).ThenByDescending(place => places.Contains(place.Key)).First();
            places.Add(place.Key);
            group.Mods.UnionWith(Find(place));
        }

        // 남은 효과는 설명이 맞는 것, 없으면 아직 효과를 찾지 못한 것이 준 것이다.
        foreach (var index in Enumerable.Range(0, effects.Count).Where(index => !IsOwned(index)).ToList())
        {
            var owners = groups.Where(group => group.Lines.Any(line => line.Is(patterns[index]))).ToList();
            foreach (var group in owners)
            {
                group.Mods.Add(index);
            }
        }

        var left = Enumerable.Range(0, effects.Count).Where(index => !IsOwned(index)).ToList();
        foreach (var group in groups.Where(group => group.Mods.Count == 0).ToList())
        {
            group.Mods.UnionWith(left);
        }

        // 효과를 나눠 가진 것끼리 합친다.
        for (var i = 0; i < groups.Count; i++)
        {
            for (var j = i + 1; j < groups.Count; j++)
            {
                if (groups[i].Mods.Overlaps(groups[j].Mods))
                {
                    groups[i].Augments.AddRange(groups[j].Augments);
                    groups[i].Mods.UnionWith(groups[j].Mods);
                    groups.RemoveAt(j);
                    j = i;
                }
            }
        }

        return [.. groups.Select(group => new AugmentGroup(group.Augments, [.. group.Mods.Order().Select(index => effects[index])]))];

        bool IsOwned(int index) => groups.Any(group => group.Mods.Contains(index));

        List<int> Find(IEnumerable<AugmentLine> lines) => [.. Enumerable.Range(0, effects.Count).Where(index => lines.Any(line => line.Is(patterns[index])))];
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string PatternOf(string text) => Numbers().Replace(text, "#");

    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex Numbers();

    private sealed record Augment(string Name, string? Icon, IReadOnlyList<AugmentLine> Lines);

    /// <param name="Place">끼울 곳. 예: "방어구".</param>
    /// <param name="Whole">줄 전체. "스킬 부여: ..."처럼 콜론이 효과의 일부일 때 쓴다.</param>
    private sealed record AugmentLine(string Place, string Whole, string Effect)
    {
        public bool Is(string pattern) => pattern == Effect || pattern == Whole;
    }
}
