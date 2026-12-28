using System.Text.RegularExpressions;

namespace Poe2PriceChecker.Core.Builds;

/// <summary>앞 구간과 달라진 스킬. NewSupports는 새로 끼울 젬, OldSupports는 빼는 젬이다(같은 젬의 등급만 오른 것은 뺀다).</summary>
public sealed record SkillBrief(BuildSkill Skill, bool IsNew, IReadOnlyList<string> NewSupports, IReadOnlyList<string> OldSupports);

/// <summary>다음 구간 전에 미리 구해 둘 아이템.</summary>
public sealed record BuyAhead(string Slot, BuildPrice Price);

/// <summary>
/// "부캐 키우기" 탭에 쓰는 구간 요약. 앞 구간에서 달라진 스킬과 장비, 다음 구간에 미리 준비할 것을 고른다.
/// 첫 구간은 견줄 것이 없어서 모두 달라진 것으로 본다.
/// </summary>
public sealed partial class StageBrief
{
    public StageBrief(Build build, int index)
    {
        Stage = build.Stages[index];
        Next = index + 1 < build.Stages.Count ? build.Stages[index + 1] : null;
        IsFirst = index == 0;
        var before = IsFirst ? null : build.Stages[index - 1];

        var skills = Stage.Skills.Select(skill => Compare(skill, before)).ToList();
        ChangedSkills = skills.Where(brief => IsFirst || brief.IsNew || brief.NewSupports.Count > 0 || brief.OldSupports.Count > 0).ToList();
        SameSkills = skills.Except(ChangedSkills).ToList();
        DroppedSkills = before?.Skills.Where(old => Stage.Skills.All(skill => skill.Ko != old.Ko)).ToList() ?? [];

        ChangedGear = Stage.Gear.Where(gear => before?.Gear.FirstOrDefault(old => old.Slot == gear.Slot) is not { } old || !old.Stats.SequenceEqual(gear.Stats)).ToList();
        SameGear = Stage.Gear.Except(ChangedGear).ToList();

        SkillsAhead = Next?.Skills.Where(skill => Stage.Skills.All(now => now.Ko != skill.Ko)).ToList() ?? [];
        var known = build.Stages.Take(index + 1).SelectMany(stage => stage.Gear).SelectMany(ItemsOf).Select(price => price.Item!.Ko).ToHashSet(StringComparer.Ordinal);
        BuysAhead = Next?.Gear
            .SelectMany(gear => ItemsOf(gear).Select(price => new BuyAhead(gear.Slot, price)))
            .Where(buy => known.Add(buy.Price.Item!.Ko))
            .ToList() ?? [];
    }

    public BuildStage Stage { get; }

    /// <summary>다음 구간. 마지막 구간이면 null.</summary>
    public BuildStage? Next { get; }

    public bool IsFirst { get; }

    public IReadOnlyList<SkillBrief> ChangedSkills { get; }

    public IReadOnlyList<SkillBrief> SameSkills { get; }

    public IReadOnlyList<BuildSkill> DroppedSkills { get; }

    /// <summary>볼 옵션이 달라졌거나 새로 생긴 부위.</summary>
    public IReadOnlyList<BuildGear> ChangedGear { get; }

    public IReadOnlyList<BuildGear> SameGear { get; }

    /// <summary>다음 구간에 새로 쓰는 스킬.</summary>
    public IReadOnlyList<BuildSkill> SkillsAhead { get; }

    /// <summary>다음 구간에 처음 나오는 고유 아이템, 베이스 등 이름으로 사는 것.</summary>
    public IReadOnlyList<BuyAhead> BuysAhead { get; }

    /// <summary>
    /// 이 구간에서 받는 퀘스트 보상. 퀘스트에는 막만 적혀 있어서 구간 이름의 막("4~5막")으로 고른다.
    /// 한 막이 두 구간으로 나뉘어 있으면 지역 레벨이 구간을 넘지 않는 첫 구간에 넣는다. 지역 레벨이 내 레벨보다 조금 높은 채로 지나가므로 두 레벨은 봐준다.
    /// </summary>
    public static IReadOnlyList<CampaignQuest> QuestsIn(Build build, int index, IEnumerable<CampaignQuest> quests)
    {
        const int Ahead = 2;
        var acts = build.Stages.Select(stage => ActsOf(stage.Name)).ToList();
        return quests.Where(quest => StageOf(quest) == index).ToList();

        int StageOf(CampaignQuest quest)
        {
            var stages = Enumerable.Range(0, acts.Count).Where(at => acts[at].Contains(quest.Act)).ToList();
            return stages.Count == 0 ? -1 : stages.Where(at => build.Stages[at].To + Ahead >= quest.AreaLevel).DefaultIfEmpty(stages[^1]).First();
        }
    }

    /// <summary>"2막 끝~3막 초"는 2와 3, "4~5막"은 4와 5. 막이 적혀 있지 않으면 비어 있다.</summary>
    internal static IReadOnlySet<int> ActsOf(string stageName) => ActNumbers().Matches(stageName)
        .SelectMany(match =>
        {
            var from = int.Parse(match.Groups[1].Value);
            var to = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : from;
            return Enumerable.Range(from, Math.Max(0, to - from) + 1);
        })
        .ToHashSet();

    private static SkillBrief Compare(BuildSkill skill, BuildStage? before)
    {
        var old = before?.Skills.FirstOrDefault(item => item.Ko == skill.Ko);
        if (old is null)
        {
            return new SkillBrief(skill, before is not null, [], []);
        }

        var added = skill.Supports.Except(old.Supports).ToList();
        var kept = skill.Supports.Select(WithoutTier).ToHashSet(StringComparer.Ordinal);
        return new SkillBrief(skill, false, added, old.Supports.Where(support => !kept.Contains(WithoutTier(support))).ToList());
    }

    private static IEnumerable<BuildPrice> ItemsOf(BuildGear gear) =>
        gear.Prices?.Where(price => price.Item is not null) ?? (gear.Item is { } item ? [new BuildPrice(item.Ko, item)] : []);

    /// <summary>"빠른 공격 II"에서 등급을 뗀 "빠른 공격".</summary>
    private static string WithoutTier(string support) => Tier().Replace(support, string.Empty);

    [GeneratedRegex(@"(\d)(?:~(\d))?막")]
    private static partial Regex ActNumbers();

    [GeneratedRegex(@"\s+[IVX]+$")]
    private static partial Regex Tier();
}
