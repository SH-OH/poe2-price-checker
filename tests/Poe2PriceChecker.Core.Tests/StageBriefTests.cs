using Poe2PriceChecker.Core.Builds;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>"부캐 키우기" 탭에 보여 줄 구간 요약.</summary>
public sealed class StageBriefTests
{
    private static readonly BuildCatalog Catalog = BuildCatalogClient.Bundled();

    private static Build Titan => Catalog.Builds.First(build => build.Id == "slam-titan");

    public static TheoryData<string> BuildIds => new(Catalog.Builds.Select(build => build.Id));

    [Fact]
    public void ShowsOnlyWhatChangedSinceTheStageBefore()
    {
        var brief = new StageBrief(Titan, Titan.StageIndexFor(45));

        var sunder = brief.ChangedSkills.Single(skill => skill.Skill.Ko == "산산조각");
        Assert.False(sunder.IsNew);
        Assert.Equal(["빠른 공격 II", "여진 II", "격노 II"], sunder.NewSupports);
        // 빠른 공격 I에서 II로 오른 것은 빼는 젬이 아니다.
        Assert.Empty(sunder.OldSupports);
        Assert.True(brief.ChangedSkills.Single(skill => skill.Skill.Ko == "신들의 망치").IsNew);
        Assert.Equal(["재의 전령", "압도적인 존재감"], brief.SameSkills.Select(skill => skill.Skill.Ko));
        Assert.Empty(brief.DroppedSkills);
        Assert.Equal("호신부", Assert.Single(brief.ChangedGear).Slot);
        Assert.Equal(["긴요한 시기"], brief.SkillsAhead.Select(skill => skill.Ko));
        Assert.Contains(brief.BuysAhead, buy => buy.Price.Item!.Ko == "가학자의 자비");
    }

    [Fact]
    public void TellsWhyASkillIsDroppedAndWhenItComesBack()
    {
        var dropped = new StageBrief(Titan, Titan.StageIndexFor(67)).DroppedSkills;

        // 산산조각은 주력에서 물러나지만 젬은 계속 끼워 둔다.
        Assert.DoesNotContain(dropped, drop => drop.Skill.Ko == "산산조각");
        var presence = dropped.Single(drop => drop.Skill.Ko == "압도적인 존재감");
        Assert.Equal("마그마 장벽", presence.Reason!.Instead);
        // 다시 쓰지 않는 스킬은 다시 쓴다고 하지 않는다.
        Assert.Null(presence.AgainFrom);

        var mage = Catalog.Builds.First(build => build.Id == "doedre-blood-mage");
        var again = new StageBrief(mage, mage.StageIndexFor(40)).DroppedSkills.Single(drop => drop.Skill.Ko == "고사시키는 존재");
        Assert.Equal(51, again.AgainFrom);
    }

    [Fact]
    public void AnOlderListWithoutReasonsStillNamesTheDroppedSkills()
    {
        var old = Titan with { Stages = Titan.Stages.Select(stage => stage with { Drops = null }).ToList() };

        Assert.All(new StageBrief(old, old.StageIndexFor(67)).DroppedSkills, drop => Assert.Null(drop.Reason));
    }

    [Theory]
    [MemberData(nameof(BuildIds))]
    public void EveryDroppedSkillHasAReason(string id)
    {
        var build = Catalog.Builds.First(item => item.Id == id);
        for (var index = 0; index < build.Stages.Count; index++)
        {
            var brief = new StageBrief(build, index);
            Assert.All(brief.DroppedSkills, drop => Assert.False(string.IsNullOrWhiteSpace(drop.Reason?.Why), $"{brief.Stage.From} {drop.Skill.Ko}: 까닭이 없음"));
            // 쓰는 스킬을 빼라고 하거나, 없는 스킬을 대신 쓰라고 하지 않는다.
            Assert.Equal(brief.DroppedSkills.Select(drop => drop.Skill.Ko).Order(), (brief.Stage.Drops ?? []).Select(drop => drop.Ko).Order());
            Assert.All(brief.Stage.Drops ?? [], drop => Assert.True(drop.Instead is null || brief.Stage.Skills.Any(skill => skill.Ko == drop.Instead), $"{brief.Stage.From} {drop.Instead}"));
        }
    }

    [Fact]
    public void FirstStageShowsEverythingButMarksNothingAsNew()
    {
        var brief = new StageBrief(Titan, 0);

        Assert.True(brief.IsFirst);
        Assert.Equal(brief.Stage.Skills.Count, brief.ChangedSkills.Count);
        Assert.All(brief.ChangedSkills, skill => Assert.False(skill.IsNew));
        Assert.All(brief.ChangedSkills, skill => Assert.Empty(skill.NewSupports));
        Assert.Equal(brief.Stage.Gear, brief.ChangedGear);
    }

    [Theory]
    [MemberData(nameof(BuildIds))]
    public void EveryStageKeepsEverySkillAndSlotOnce(string id)
    {
        var build = Catalog.Builds.First(item => item.Id == id);
        for (var index = 0; index < build.Stages.Count; index++)
        {
            var brief = new StageBrief(build, index);
            Assert.Equal(brief.Stage.Skills.Select(skill => skill.Ko).Order(), brief.ChangedSkills.Concat(brief.SameSkills).Select(skill => skill.Skill.Ko).Order());
            Assert.Equal(index == build.Stages.Count - 1, brief.Next is null);
        }

        // 미리 살 것은 처음 나올 때 한 번만 알린다.
        var buys = Enumerable.Range(0, build.Stages.Count).SelectMany(index => new StageBrief(build, index).BuysAhead).Select(buy => buy.Price.Item!.Ko).ToList();
        Assert.Equal(buys.Count, buys.Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(BuildIds))]
    public void EveryCampaignRewardBelongsToExactlyOneStage(string id)
    {
        var build = Catalog.Builds.First(item => item.Id == id);
        var shown = Enumerable.Range(0, build.Stages.Count).SelectMany(index => StageBrief.QuestsIn(build, index, Catalog.Quests)).ToList();

        Assert.Equal(Catalog.Quests.Select(quest => quest.Id).Order(), shown.Select(quest => quest.Id).Order());
    }

    [Theory]
    [InlineData("1막", new[] { 1 })]
    [InlineData("4~5막", new[] { 4, 5 })]
    [InlineData("5막, 6막", new[] { 5, 6 })]
    [InlineData("2막 끝~3막 초", new[] { 2, 3 })]
    [InlineData("지도 10단계", new int[0])]
    public void ReadsActsFromTheStageName(string name, int[] acts) => Assert.Equal(acts, StageBrief.ActsOf(name).Order());

    [Theory]
    [InlineData("사냥터에서 '까마귀종' 잡기", "a1-crow")]
    [InlineData("'이그나그두크' 잡고 압도적인 존재감 켜기", "a3-witch")]
    [InlineData("거대한 백색 괴수를 잡고 '카옴의 가르침' 고르기", "a4-beast")]
    [InlineData("'가루칸의 자매들' 석상 누르기", "a2-garukhan")]
    [InlineData("아자크 습지대에서 정신력 30 받고 늑대 무리 배우기", "a3-witch")]
    [InlineData("밀림 유적에서 '강력한 은빛주먹' 길들이기", null)]
    [InlineData("혼돈의 시련 깨고 두 번째 전직 찍기", null)]
    public void 할_일과_같은_퀘스트를_찾는다(string what, string? quest) =>
        Assert.Equal(quest, StageBrief.QuestOf(new BuildTodo(what, string.Empty), Catalog.Quests)?.Id);
}
