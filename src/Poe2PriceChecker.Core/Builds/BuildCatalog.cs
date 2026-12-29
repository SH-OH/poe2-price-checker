using System.Text.Json;

namespace Poe2PriceChecker.Core.Builds;

/// <summary>목록을 만들 때 확인한 게임의 최신 패치.</summary>
public sealed record GamePatch(string Version, DateOnly Released);

/// <summary>바로 시세를 볼 아이템의 이름. 서버 언어에 맞는 이름으로 찾는다.</summary>
public sealed record BuildItem(string Ko, string En)
{
    public string NameFor(GameLanguage language) => language == GameLanguage.Korean ? Ko : En;
}

/// <summary>할 일. Item은 시세를 바로 볼 고유 아이템 하나만 알던 v1.12.0까지의 자리이고, 지금은 Prices를 쓴다.</summary>
public sealed record BuildTodo(string What, string Why, BuildItem? Item = null, IReadOnlyList<BuildPrice>? Prices = null);

/// <summary>이름과 설명 한 쌍. 싸우는 순서, 캐릭터 만드는 순서, 예산, 전직 시험, 엔드게임 단계에 쓴다.</summary>
public sealed record BuildNote(string Name, string How, string? When = null);

/// <summary>스킬 젬 하나와 거기에 끼울 보조 젬. Learn은 배울 수 있는 레벨, WeaponSet은 넣을 무기 세트(정해져 있을 때만). FromItem이면 젬이 아니라 장비에 붙은 스킬이다.</summary>
public sealed record BuildSkill(string Ko, string En, IReadOnlyList<string> Supports, string Use, int? Learn = null, int? WeaponSet = null, bool FromItem = false);

/// <summary>주요 패시브. Node는 패시브 트리(data/passive-tree.json)의 노드 번호.</summary>
public sealed record BuildNotable(int Node, string Ko, string En, string Why);

/// <summary>
/// 이어서 찍을 패시브 묶음. Notables는 찍는 순서, Route는 지나가는 칸까지 포함한 노드 번호다.
/// Reset이면 지금까지 찍은 것을 모두 되돌리고 시작점부터 새로 찍는다. WeaponSet이 있으면 그 무기 세트에만 찍는다.
/// Refund는 새로 찍기 전에 되돌릴 칸이다. 같은 칸을 다른 무기 세트로 옮길 때도 먼저 되돌린다.
/// </summary>
public sealed record BuildPassives(
    string Name, IReadOnlyList<BuildNotable> Notables, IReadOnlyList<int> Route, bool Reset = false, int? WeaponSet = null, string? Note = null,
    IReadOnlyList<int>? Refund = null);

/// <summary>지금까지 찍은 패시브. 무기 세트에만 찍은 칸은 따로 센다.</summary>
public sealed class TakenPassives
{
    private readonly HashSet<int> shared = [];
    private readonly Dictionary<int, HashSet<int>> sets = [];

    public IReadOnlySet<int> Shared => shared;

    /// <summary>모든 무기 세트를 합친 것.</summary>
    public IReadOnlySet<int> All => sets.Values.Aggregate(new HashSet<int>(shared), (all, set) =>
    {
        all.UnionWith(set);
        return all;
    });

    /// <summary>이 무기 세트를 들었을 때 켜지는 칸. null이면 세트와 상관없이 켜지는 칸.</summary>
    public IReadOnlySet<int> ActiveIn(int? weaponSet)
    {
        var active = new HashSet<int>(shared);
        if (weaponSet is { } number && sets.TryGetValue(number, out var set))
        {
            active.UnionWith(set);
        }

        return active;
    }

    /// <summary>묶음 하나를 찍는다. 되돌릴 칸부터 뺀다.</summary>
    public void Apply(BuildPassives group)
    {
        if (group.Reset)
        {
            shared.Clear();
            sets.Clear();
        }

        foreach (var set in sets.Values.Append(shared))
        {
            set.ExceptWith(group.Refund ?? []);
        }

        if (group.WeaponSet is not { } number)
        {
            shared.UnionWith(group.Route);
            return;
        }

        if (!sets.TryGetValue(number, out var own))
        {
            sets[number] = own = [];
        }

        own.UnionWith(group.Route);
    }
}

/// <summary>
/// 장비 부위 하나. Stats는 먼저 볼 옵션부터 적는다. Note는 따라가는 가이드의 설명이고,
/// Tips는 다른 가이드와 공통 장비 정보에서 고른 보충 설명이다.
/// </summary>
public sealed record BuildGear(
    string Slot, IReadOnlyList<string> Stats, string? Note = null, BuildItem? Item = null, IReadOnlyList<string>? Tips = null,
    IReadOnlyList<BuildPrice>? Prices = null);

/// <summary>레벨 구간 하나. From과 To를 모두 포함한다.</summary>
public sealed record BuildStage(
    int From,
    int To,
    string Name,
    IReadOnlyList<BuildTodo> Todos,
    IReadOnlyList<BuildNote> Fight,
    IReadOnlyList<BuildSkill> Skills,
    IReadOnlyList<BuildPassives> Passives,
    IReadOnlyList<BuildGear> Gear,
    IReadOnlyList<BuildDrop>? Drops = null);

/// <summary>
/// 앞 구간까지 쓰다가 이 구간에서 빼는 스킬의 까닭. Instead는 대신 쓰는 스킬이고,
/// Guess는 따라가는 가이드에 까닭이 없어서 짐작해 적었다는 뜻이다.
/// </summary>
public sealed record BuildDrop(string Ko, string Why, string? Instead = null, bool Guess = false);

/// <summary>미리 준비해야 하는 것.</summary>
public sealed record BuildNeed(string Name, string Detail, BuildItem? Item = null, IReadOnlyList<BuildPrice>? Prices = null);

/// <summary>빌드를 시작하는 조건과 순서. Requirement는 "없음"처럼 한마디로 적는다.</summary>
public sealed record BuildStart(
    string Requirement,
    string Detail,
    IReadOnlyList<BuildNote> Steps,
    IReadOnlyList<BuildNote> Budget,
    string BudgetNote,
    IReadOnlyList<BuildNeed>? Needs = null);

/// <summary>어떤 레벨 구간에서 본 전직 패시브의 상태. Gone은 앞 구간에서 이미 되돌린 것.</summary>
public enum AscendancyState
{
    Done,
    Now,
    Refund,
    Later,
    Gone,
}

/// <summary>
/// 전직 패시브. Trial은 몇 번째 전직 시험 뒤에 찍는지(1부터), From은 찍는 레벨, Until은 되돌리는 레벨(되돌릴 때만)이다.
/// Nodes는 전직 트리(data/ascendancy-tree.json)에서 찍을 칸을 순서대로 적은 것이다.
/// Free는 전직하는 순간 포인트 없이 저절로 켜지는 칸이다(블러드 메이지의 혈액술).
/// </summary>
public sealed record BuildAscendancyStep(
    string Ko, string En, int Trial, string Why, int From = 1, int? Until = null, IReadOnlyList<int>? Nodes = null, IReadOnlyList<int>? Free = null)
{
    /// <summary>"첫 번째 전직"처럼 화면에 적는 이름.</summary>
    public string TrialName => Trial switch { 1 => "첫", 2 => "두", 3 => "세", _ => "네" } + " 번째 전직";

    public AscendancyState StateIn(BuildStage stage) =>
        Until < stage.From ? AscendancyState.Gone
        : Until <= stage.To ? AscendancyState.Refund
        : From > stage.To ? AscendancyState.Later
        : From >= stage.From ? AscendancyState.Now
        : AscendancyState.Done;
}

/// <summary>
/// 레벨을 올리는 동안만 쓰는 다른 전직. Until 레벨까지는 이 전직의 Steps를 찍고, 다음 레벨부터 빌드의 원래 전직으로 바꾼다.
/// Swap은 전직을 바꾸는 구간에서 보여 줄 설명이다.
/// </summary>
public sealed record BuildLeveling(string Ascendancy, int Until, string Swap, IReadOnlyList<BuildAscendancyStep> Steps);

/// <summary>캠페인에서 한 번만 받는 영구 보상. 모든 빌드가 같이 쓴다.</summary>
public sealed record CampaignQuest(
    string Id, int Act, string Area, int AreaLevel, string Todo, string Reward, IReadOnlyList<string>? Choices = null, string? Tip = null);

public sealed record BuildTerm(string Term, string Meaning);

public sealed record BuildGuide(string Title, string Site, string Language, DateOnly Updated, string Url, string Levels, string? Author = null);

/// <summary>
/// 빌드 가이드 하나. Patch와 CheckedOn은 목록 전체보다 나중에 확인한 빌드에만 적고, 없으면 목록의 값을 쓴다.
/// </summary>
public sealed record Build(
    string Id,
    string Name,
    string Nickname,
    string ClassName,
    string Ascendancy,
    string Summary,
    IReadOnlyList<string> Pros,
    IReadOnlyList<string> Cons,
    BuildStart Start,
    IReadOnlyList<BuildAscendancyStep> AscendancySteps,
    IReadOnlyDictionary<string, string> QuestPicks,
    IReadOnlyList<BuildStage> Stages,
    IReadOnlyList<BuildTerm> Terms,
    IReadOnlyList<BuildGuide> Guides,
    string? SourceNote = null,
    JsonElement? Planner = null,
    BuildLeveling? Leveling = null,
    string? Patch = null,
    DateOnly? CheckedOn = null)
{
    /// <summary>이 구간에서 쓰는 전직과 찍을 순서. 레벨을 올리는 동안 다른 전직을 쓰는 빌드는 구간마다 다르다.</summary>
    public (string Name, IReadOnlyList<BuildAscendancyStep> Steps) AscendancyIn(BuildStage stage) =>
        Leveling is { } leveling && stage.To <= leveling.Until ? (leveling.Ascendancy, leveling.Steps) : (Ascendancy, AscendancySteps);

    /// <summary>전직을 바꾸는 구간이면 바꾸는 설명, 아니면 null. 바로 앞 구간까지 다른 전직을 쓴 구간이다.</summary>
    public string? SwapIn(BuildStage stage) =>
        Leveling is { } leveling && stage.From > 1 && stage.From - 1 <= leveling.Until && stage.To > leveling.Until ? leveling.Swap : null;

    /// <summary>이 레벨에 해당하는 구간의 번호.</summary>
    public int StageIndexFor(int level)
    {
        for (var i = 0; i < Stages.Count; i++)
        {
            if (level <= Stages[i].To)
            {
                return i;
            }
        }

        return Stages.Count - 1;
    }

    /// <summary>체크한 할 일을 설정에 저장할 때 쓰는 이름. 문구로 만들어서, 할 일 순서가 바뀌어도 어긋나지 않는다.</summary>
    public string TodoKey(BuildStage stage, BuildTodo todo) => $"{Id}/{stage.From}/{todo.What}";

    /// <summary>스킬에 보조 젬을 끼웠다고 체크할 때 쓰는 이름. 끼운 젬은 다음 구간에도 그대로 있으므로 구간을 넣지 않는다.</summary>
    public string SupportKey(BuildSkill skill, string support) => $"{Id}/support/{skill.Ko}/{support}";

    public string QuestKey(CampaignQuest quest) => $"{Id}/quest/{quest.Id}";

    /// <summary>패시브를 되돌리고 새로 찍는 구간이 있어서, 같은 노드라도 구간마다 따로 체크한다.</summary>
    public string PassiveKey(BuildStage stage, BuildNotable notable) => $"{Id}/{stage.From}/passive/{notable.Node}";
}

/// <summary>
/// 빌드 목록(data/builds.json). 최신 패치가 나온 날보다 먼저 쓴 가이드는 보여 주지 않고,
/// 최신 가이드가 하나도 없는 빌드는 추천하지 않는다.
/// </summary>
public sealed record BuildCatalog(
    int Revision,
    GamePatch Patch,
    DateOnly CheckedOn,
    IReadOnlyList<BuildNote> Basics,
    IReadOnlyList<CampaignQuest> Quests,
    IReadOnlyList<BuildNote> Trials,
    IReadOnlyList<BuildNote> Endgame,
    IReadOnlyList<Build> Builds,
    IReadOnlyList<BuildNote>? GearBasics = null,
    BuildAtlas? Atlas = null,
    IReadOnlyDictionary<string, int>? SupportLevels = null)
{
    /// <summary>
    /// 보조 젬을 새기는 데 필요한 미가공 보조 젬의 레벨. 새길 수 없는 혈통 보조 젬이면 0,
    /// 메타 젬에 넣는 스킬 젬처럼 보조 젬이 아니거나 모르면 null이다.
    /// </summary>
    public int? SupportLevelOf(string support) => SupportLevels is not null && SupportLevels.TryGetValue(support, out var level) ? level : null;

    /// <summary>이만큼 지나도록 목록을 확인하지 않았으면 새 패치가 나왔을 수 있다고 알린다.</summary>
    public const int StaleAfterDays = 14;

    /// <summary>처음 내놓은 가이드의 판. 그 전에 시험 삼아 만든 가이드와는 비교하지 않는다.</summary>
    public const int FirstRevision = 10;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public IReadOnlyList<BuildGuide> CurrentGuides(Build build) =>
        build.Guides.Where(guide => guide.Updated >= Patch.Released).OrderByDescending(guide => guide.Updated).ToList();

    public IReadOnlyList<BuildGuide> CurrentAtlasGuides => Atlas?.Guides.OrderByDescending(guide => guide.Updated).ToList() ?? [];

    public bool IsCurrent(Build build) => build.Guides.Any(guide => guide.Updated >= Patch.Released);

    public IReadOnlyList<Build> CurrentBuilds => Builds.Where(IsCurrent).ToList();

    public bool IsStale(DateOnly today) => today.DayNumber - CheckedOn.DayNumber > StaleAfterDays;

    /// <summary>목록을 읽고 빠진 값이 없는지 확인한다. 문제가 있으면 InvalidDataException.</summary>
    public static BuildCatalog Parse(string json)
    {
        BuildCatalog? catalog;
        try
        {
            catalog = JsonSerializer.Deserialize<BuildCatalog>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"빌드 목록을 읽지 못했습니다: {ex.Message}", ex);
        }

        if (catalog?.Patch is null || string.IsNullOrWhiteSpace(catalog.Patch.Version) 
            || catalog is not { Builds: not null, Basics: not null, Quests: not null, Trials: not null, Endgame: not null })
        {
            throw new InvalidDataException("빌드 목록에 패치, 빌드, 퀘스트 가운데 빠진 것이 있습니다.");
        }

        foreach (var build in catalog.Builds)
        {
            Check(build);
        }

        if (catalog.Builds.Select(build => build.Id).Distinct(StringComparer.Ordinal).Count() != catalog.Builds.Count)
        {
            throw new InvalidDataException("빌드 목록에 id가 같은 빌드가 있습니다.");
        }

        if (catalog.Atlas is { } atlas)
        {
            Check(atlas);
        }

        return catalog;
    }

    private static void Check(BuildAtlas atlas)
    {
        var complete = atlas is { Points: not null, Trees.Count: > 0, Free: not null, Masters: not null, Guides: not null }
            && atlas.Trees.All(tree => tree is { Phases.Count: > 0, Cautions: not null } && !string.IsNullOrWhiteSpace(tree.Id) && !string.IsNullOrWhiteSpace(tree.Name)
                && tree.Phases.All(phase => phase.Steps is { Count: > 0 } && phase.Steps.All(step => step.Route is { Count: > 0 })));
        if (!complete)
        {
            throw new InvalidDataException("아틀라스 안내에 빠진 값이 있습니다.");
        }

        CheckLinks(atlas.Guides!, "아틀라스 안내");
    }

    /// <summary>원문은 브라우저로 열기 때문에 https 주소만 받는다.</summary>
    private static void CheckLinks(IEnumerable<BuildGuide> guides, string where)
    {
        if (guides.Any(guide => !Uri.TryCreate(guide.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidDataException($"{where}에 https가 아닌 가이드 주소가 있습니다.");
        }
    }

    private static bool Complete(IReadOnlyList<BuildPrice>? prices) =>
        prices is null || prices.All(price => !string.IsNullOrWhiteSpace(price.Label) && (price.Item is not null || !string.IsNullOrWhiteSpace(price.Category))
            && (price.Stats is null || price.Stats.All(stat => stat.Ids is { Count: > 0 })));

    private static void Check(Build build)
    {
        var complete = !string.IsNullOrWhiteSpace(build.Id) && !string.IsNullOrWhiteSpace(build.Name)
            && build is { Pros: not null, Cons: not null, Terms: not null, Guides: not null, Stages.Count: > 0 }
            && build is { AscendancySteps: not null, QuestPicks: not null, Start: { Steps: not null, Budget: not null } }
            && build.Stages.All(stage => stage is { Todos: not null, Fight: not null, Skills: not null, Passives: not null, Gear: not null }
                && stage.Skills.All(skill => skill.Supports is not null)
                && stage.Passives.All(group => group is { Notables: not null, Route: not null })
                && stage.Gear.All(gear => gear.Stats is not null && Complete(gear.Prices))
                && stage.Todos.All(todo => Complete(todo.Prices)))
            && (build.Start.Needs ?? []).All(need => Complete(need.Prices))
            && (build.Leveling is null || (build.Leveling is { Until: > 0, Steps.Count: > 0 }
                && !string.IsNullOrWhiteSpace(build.Leveling.Ascendancy) && !string.IsNullOrWhiteSpace(build.Leveling.Swap)
                && build.Leveling.Steps.All(step => step is not null)));
        if (!complete)
        {
            throw new InvalidDataException($"빌드 '{build.Id}'에 빠진 값이 있습니다.");
        }

        var next = 1;
        foreach (var stage in build.Stages)
        {
            if (stage.From != next || stage.To < stage.From)
            {
                throw new InvalidDataException($"빌드 '{build.Id}'의 레벨 구간이 이어지지 않습니다: {stage.From}~{stage.To}");
            }

            next = stage.To + 1;
        }

        if (build.Planner is { } planner && (planner.ValueKind != JsonValueKind.Object || !planner.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String))
        {
            throw new InvalidDataException($"빌드 '{build.Id}'의 플래너 파일 형식이 다릅니다.");
        }

        CheckLinks(build.Guides!, $"빌드 '{build.Id}'");
    }
}
