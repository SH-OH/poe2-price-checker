using System.Text.Json;

namespace Poe2PriceChecker.Core.Builds;

/// <summary>가이드에서 바뀐 곳을 알릴 때 쓰는 구역. 창의 탭과 이어진다.</summary>
public enum BuildSection
{
    Start,
    Todo,
    Skill,
    Passive,
    Gear,
    Quest,
    Endgame,
}

public enum BuildChangeKind
{
    Added,
    Changed,
    Removed,
}

/// <summary>
/// 가이드의 한 줄. Stage는 레벨 구간의 시작 레벨이고, 레벨과 상관없으면 null이다.
/// Token은 화면에 보이지 않지만 바뀌면 알려야 하는 값(패시브 길 등)이다.
/// </summary>
public sealed record BuildEntry(BuildSection Section, int? Stage, string Name, string Content, string Token = "")
{
    public string Key => $"{Section}/{Stage}/{Name}";
}

/// <summary>바뀐 한 줄. Stages에는 똑같이 바뀐 레벨 구간이 모두 들어간다(레벨과 상관없으면 비어 있다).</summary>
public sealed record BuildChange(BuildChangeKind Kind, BuildSection Section, IReadOnlyList<int> Stages, string Name, string? Before, string? After);

/// <summary>가이드를 한 줄씩 나누고, 사용자가 마지막으로 확인한 내용과 비교한다.</summary>
public static class BuildChanges
{
    public static IReadOnlyList<BuildEntry> EntriesOf(BuildCatalog catalog, Build build)
    {
        var entries = new List<BuildEntry>
        {
            new(BuildSection.Start, null, "시작 조건", $"{build.Start.Requirement}. {build.Start.Detail}"),
        };
        entries.AddRange((build.Start.Needs ?? []).Select(need => new BuildEntry(BuildSection.Start, null, need.Name, need.Detail)));
        entries.AddRange(build.Start.Steps.Select(step => new BuildEntry(BuildSection.Start, null, step.Name, step.How)));
        entries.AddRange(build.Start.Budget.Select(budget => new BuildEntry(BuildSection.Start, null, BudgetName(budget), budget.How)));
        if (build.Leveling is { } leveling)
        {
            entries.AddRange(leveling.Steps.Select(step => new BuildEntry(
                BuildSection.Start, null, LevelingName(step), $"{leveling.Ascendancy} {step.TrialName}, 레벨 {step.From}부터. {step.Why}")));
            entries.Add(new BuildEntry(BuildSection.Start, null, SwapName, $"레벨 {leveling.Until + 1}. {leveling.Swap}"));
        }

        entries.AddRange(build.AscendancySteps.Select(step => new BuildEntry(BuildSection.Start, null, AscendancyName(step), $"{step.TrialName}, 레벨 {step.From}부터. {step.Why}")));
        entries.AddRange(catalog.Trials.Select(trial => new BuildEntry(BuildSection.Start, null, trial.Name, $"{trial.When}. {trial.How}")));

        foreach (var stage in build.Stages)
        {
            entries.AddRange(stage.Todos.Select(todo => new BuildEntry(BuildSection.Todo, stage.From, todo.What, todo.Why)));
            entries.AddRange(stage.Fight.Select(step => new BuildEntry(BuildSection.Todo, stage.From, FightName(step), step.How)));
            entries.AddRange(stage.Skills.Select(skill => new BuildEntry(BuildSection.Skill, stage.From, skill.Ko, SkillText(skill))));
            entries.AddRange(stage.Passives.Select(group => new BuildEntry(
                BuildSection.Passive, stage.From, group.Name, PassiveText(group), $"{string.Join(',', group.Route)}{(group.Refund is { Count: > 0 } refund ? $"|-{string.Join(',', refund)}" : string.Empty)}")));
            entries.AddRange(stage.Gear.Select(gear => new BuildEntry(BuildSection.Gear, stage.From, gear.Slot, GearText(gear))));
        }

        entries.AddRange(catalog.Quests.Select(quest => new BuildEntry(BuildSection.Quest, null, QuestName(quest), QuestText(quest, build))));
        entries.AddRange(catalog.Endgame.Select(step => new BuildEntry(BuildSection.Endgame, null, step.Name, $"{step.When}. {step.How}")));
        return entries;
    }

    public static string BudgetName(BuildNote budget) => $"예산: {budget.Name}";

    public static string AscendancyName(BuildAscendancyStep step) => $"전직: {step.Ko}";

    /// <summary>레벨을 올리는 동안만 쓰는 전직의 줄. 원래 전직에 같은 이름이 있어도 섞이지 않는다.</summary>
    public static string LevelingName(BuildAscendancyStep step) => $"레벨 올릴 때 전직: {step.Ko}";

    public const string SwapName = "전직 바꾸기";

    public static string FightName(BuildNote step) => $"싸우는 순서: {step.Name}";

    public static string QuestName(CampaignQuest quest) => $"{quest.Act}막 {quest.Area}: {quest.Todo}";

    private static string SkillText(BuildSkill skill)
    {
        var parts = new List<string> { skill.Use };
        if (skill.Supports.Count > 0)
        {
            parts.Add($"보조 젬: {string.Join(", ", skill.Supports)}");
        }

        if (skill.WeaponSet is { } set)
        {
            parts.Add($"무기 세트 {set}");
        }

        return string.Join(" / ", parts);
    }

    private static string PassiveText(BuildPassives group) =>
        group.Refund is { Count: > 0 } refund && group.Route.Count == 0
            ? $"{refund.Count}칸 되돌리기"
            : $"{string.Join(" → ", group.Notables.Select(notable => notable.Ko))} ({group.Route.Count}포인트)";

    private static string GearText(BuildGear gear) =>
        string.Join(" / ", new[] { string.Join(" > ", gear.Stats), gear.Note }.Concat(gear.Tips ?? []).Where(part => !string.IsNullOrEmpty(part)));

    private static string QuestText(CampaignQuest quest, Build build)
    {
        var parts = new List<string> { quest.Reward };
        parts.AddRange(quest.Choices ?? []);
        if (build.QuestPicks.TryGetValue(quest.Id, out var pick))
        {
            parts.Add($"추천: {pick}");
        }

        return string.Join(" / ", parts);
    }

    /// <summary>예전 내용과 지금 내용을 비교한다. 여러 레벨 구간에서 똑같이 바뀐 것은 하나로 묶는다.</summary>
    public static IReadOnlyList<BuildChange> Compare(IEnumerable<BuildEntry> before, IEnumerable<BuildEntry> after)
    {
        var old = Index(before);
        var now = Index(after);
        var changes = new List<(BuildChangeKind Kind, BuildEntry Entry, string? Before, string? After)>();
        foreach (var entry in now.Values)
        {
            if (!old.TryGetValue(entry.Key, out var previous))
            {
                changes.Add((BuildChangeKind.Added, entry, null, entry.Content));
            }
            else if (previous.Content != entry.Content || previous.Token != entry.Token)
            {
                changes.Add((BuildChangeKind.Changed, entry, previous.Content, entry.Content));
            }
        }

        changes.AddRange(old.Values.Where(entry => !now.ContainsKey(entry.Key))
            .Select(entry => (BuildChangeKind.Removed, entry, (string?)entry.Content, (string?)null)));

        return changes
            .GroupBy(change => (change.Kind, change.Entry.Section, change.Entry.Name, change.Before, change.After))
            .Select(group => new BuildChange(
                group.Key.Kind,
                group.Key.Section,
                group.Select(change => change.Entry.Stage).OfType<int>().Order().ToList(),
                group.Key.Name,
                group.Key.Before,
                group.Key.After))
            .OrderBy(change => change.Section)
            .ToList();
    }

    private static Dictionary<string, BuildEntry> Index(IEnumerable<BuildEntry> entries)
    {
        var index = new Dictionary<string, BuildEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            index[entry.Key] = entry;
        }

        return index;
    }
}

/// <summary>사용자가 마지막으로 확인한 가이드 내용. Patch와 CheckedOn은 "언제 본 뒤로 바뀌었는지" 알릴 때 쓴다.</summary>
public sealed record BuildSeen(int Revision, string Patch, DateOnly CheckedOn, IReadOnlyList<BuildEntry> Entries);

/// <summary>빌드마다 마지막으로 확인한 가이드를 이 컴퓨터에 저장해 두고, 새 가이드에서 바뀐 곳을 찾는다.</summary>
public sealed class BuildSeenStore
{
    private readonly string file;
    private readonly int firstRevision;
    private readonly Action<string> log;
    private readonly Dictionary<string, BuildSeen> seen;

    /// <param name="firstRevision">이보다 오래된 판을 본 기록은 없는 것으로 친다.</param>
    public BuildSeenStore(string file, Action<string>? log = null, int firstRevision = 0)
    {
        this.file = file;
        this.firstRevision = firstRevision;
        this.log = log ?? (_ => { });
        seen = Load();
    }

    public BuildSeen? LastSeen(Build build) => seen.GetValueOrDefault(build.Id);

    /// <summary>마지막으로 확인한 뒤 바뀐 곳. 처음 보는 빌드면 지금 내용을 저장하고 빈 목록을 돌려준다.</summary>
    public IReadOnlyList<BuildChange> ChangesFor(BuildCatalog catalog, Build build)
    {
        if (LastSeen(build) is not { } last)
        {
            MarkSeen(catalog, build);
            return [];
        }

        return last.Revision == catalog.Revision ? [] : BuildChanges.Compare(last.Entries, BuildChanges.EntriesOf(catalog, build));
    }

    /// <summary>지금 가이드를 확인한 것으로 저장한다.</summary>
    public void MarkSeen(BuildCatalog catalog, Build build)
    {
        seen[build.Id] = new BuildSeen(catalog.Revision, catalog.Patch.Version, catalog.CheckedOn, BuildChanges.EntriesOf(catalog, build));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(seen));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[빌드] 확인한 가이드를 저장하지 못함: {ex.Message}");
        }
    }

    private Dictionary<string, BuildSeen> Load()
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, BuildSeen>>(File.ReadAllText(file)) is { } saved)
            {
                return saved.Where(pair => pair.Value is { Entries: not null, Patch: not null } && pair.Value.Revision >= firstRevision).ToDictionary(StringComparer.Ordinal);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"[빌드] 확인한 가이드 기록을 읽지 못함: {ex.Message}");
        }

        return new Dictionary<string, BuildSeen>(StringComparer.Ordinal);
    }
}
