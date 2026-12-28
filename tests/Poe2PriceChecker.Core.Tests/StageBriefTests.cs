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
    public void FirstStageShowsEverythingButMarksNothingAsNew()
    {
        var brief = new StageBrief(Titan, 0);

        Assert.True(brief.IsFirst);
        Assert.Equal(brief.Stage.Skills.Count, brief.ChangedSkills.Count);
        Assert.All(brief.ChangedSkills, skill => Assert.False(skill.IsNew));
        Assert.All(brief.ChangedSkills, skill => Assert.Empty(skill.NewSupports));
        Assert.Equal(brief.Stage.Gear, brief.ChangedGear);
        Assert.Empty(brief.SameGear);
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
            Assert.Equal(brief.Stage.Gear.Select(gear => gear.Slot).Order(), brief.ChangedGear.Concat(brief.SameGear).Select(gear => gear.Slot).Order());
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
}
