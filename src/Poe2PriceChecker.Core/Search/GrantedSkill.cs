using System.Text.Json;
using System.Text.RegularExpressions;

namespace Poe2PriceChecker.Core.Search;

/// <summary>아이템이 주는 스킬. 고유 아이템뿐 아니라 지팡이, 셉터, 마법봉, 방패에도 있다.</summary>
/// <param name="Name">레벨을 붙인 이름. 예: "18레벨 자기 희생". 방패의 "방패 올리기"처럼 레벨이 없는 것도 있다.</param>
/// <param name="Mod">매물의 옵션 목록에 든 같은 스킬. 검색 조건과 정렬에 쓴다.</param>
public sealed partial record GrantedSkill(string Name, ListedMod Mod)
{
    public string? Icon { get; init; }

    /// <summary>이름에 레벨이 있는지. "방패 올리기", "창 투척"처럼 그 장비라면 다 있는 기본 스킬에는 없다.</summary>
    public bool HasOwnLevel => HasLevel(Name);

    /// <summary>이 스킬에 보조 젬을 끼울 수 있는 홈의 수. 매물마다 다르다.</summary>
    public int SupportSockets { get; init; }

    /// <summary>무엇을 하는 스킬인지. 거래소가 알려 주지 않았으면 null.</summary>
    public string? Description { get; init; }

    /// <summary>이 레벨에서의 소모, 시전 속도, 피해 같은 자세한 수치. 한 줄에 하나씩이다.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary>
    /// 매물이 주는 스킬을 읽는다. grantedSkills에는 이름과 레벨만 있고, 설명과 수치는 socketedItems의 스킬 젬에 있다.
    /// 둘은 순서가 같다(2026-12-29 카카오 매물의 스킬 175개에서 확인). 젬의 수가 다르면 아이콘으로 짝짓는다.
    /// </summary>
    public static IReadOnlyList<GrantedSkill> Read(JsonElement item)
    {
        var granted = List(item, "grantedSkills").Select(entry => (Entry: entry, Name: ValueOf(entry), Hash: Text(entry, "hash"))).Where(skill => skill.Name.Length > 0).ToList();
        if (granted.Count == 0)
        {
            return [];
        }

        // 박힌 룬도 같은 목록에 있지만 홈 번호(socket)가 있다.
        var gems = List(item, "socketedItems").Where(gem => !gem.TryGetProperty("socket", out _)).ToList();

        // 거래소의 스킬 옵션에는 모두 레벨이 있다. "역류"는 레벨이 없는 "창 투척"에 다른 스킬의 id를 붙여 주므로, id가 없는 쪽에 돌려준다.
        var astray = granted.Where(skill => skill.Hash is not null && !HasLevel(skill.Name)).Select(skill => skill.Hash).ToList();
        var missing = granted.Count(skill => skill.Hash is null && HasLevel(skill.Name));

        return [.. granted.Select((skill, index) =>
        {
            var hash = !HasLevel(skill.Name) ? null : skill.Hash ?? (astray.Count == 1 && missing == 1 ? astray[0] : null);
            var icon = Text(skill.Entry, "icon");
            var gem = gems.Count == granted.Count ? gems[index] : gems.FirstOrDefault(gem => icon is not null && Text(gem, "gemSkill") == icon);
            var name = ItemSearchService.StripMarkup(Text(skill.Entry, "name") ?? string.Empty);
            var known = gem.ValueKind == JsonValueKind.Object;
            return new GrantedSkill(skill.Name, new ListedMod("skill", name.Length > 0 ? $"{name}: {skill.Name}" : skill.Name)
            {
                SearchId = hash is not null && hash.StartsWith("stat.", StringComparison.Ordinal) ? hash["stat.".Length..] : hash,
            })
            {
                Icon = icon,
                SupportSockets = known ? List(gem, "sockets", JsonValueKind.Object).Count() : 0,
                Description = known && Text(gem, "secDescrText") is { Length: > 0 } text ? ItemSearchService.StripMarkup(text) : null,
                Details = known ? DetailsOf(gem) : [],
            };
        })];
    }

    private static List<string> DetailsOf(JsonElement gem)
    {
        // 레벨은 이름에 있다.
        var lines = ItemSearchService.ReadValues(gem, "properties", null, LevelProperty);
        var tabs = List(gem, "gemTabs").ToList();
        foreach (var tab in tabs)
        {
            if (tabs.Count > 1 && Text(tab, "name") is { Length: > 0 } title)
            {
                lines.Add($"[{ItemSearchService.StripMarkup(title)}]");
            }

            foreach (var page in List(tab, "pages"))
            {
                if (Text(page, "description") is { Length: > 0 } description)
                {
                    lines.Add(ItemSearchService.StripMarkup(description));
                }

                lines.AddRange(ItemSearchService.ReadValues(page, "properties", null, LevelProperty));
                lines.AddRange(List(page, "stats", JsonValueKind.String).Select(stat => ItemSearchService.StripMarkup(stat.GetString()!)));
            }
        }

        return lines;
    }

    /// <summary>거래소가 젬 레벨에 붙이는 번호.</summary>
    private const int LevelProperty = 5;

    /// <summary>값은 [["18레벨 자기 희생", 색 번호]] 모양이다.</summary>
    private static string ValueOf(JsonElement entry) =>
        List(entry, "values", JsonValueKind.Array).Where(value => value.GetArrayLength() > 0 && value[0].ValueKind == JsonValueKind.String)
            .Select(value => ItemSearchService.StripMarkup(value[0].GetString()!)).FirstOrDefault() ?? string.Empty;

    private static IEnumerable<JsonElement> List(JsonElement element, string property, JsonValueKind kind = JsonValueKind.Object) =>
        element.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(entry => entry.ValueKind == kind) : [];

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool HasLevel(string name) => AnyNumber().IsMatch(name);

    [GeneratedRegex(@"\d")]
    private static partial Regex AnyNumber();
}
