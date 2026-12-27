using System.Text.Json;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>매물의 옵션에서 범위를 읽고 검색 조건으로 바꾸기. 문구와 수치는 2026-12-27 카카오 거래소 응답에서 가져왔다.</summary>
public sealed class ModConditionTests
{
    private static readonly ItemSearchIndex Index = new(TradeCatalog.Load(
        """
        {"result":[
          {"id":"explicit","entries":[
            {"id":"explicit.stat_1509134228","text":"물리 피해 #% 증가"},
            {"id":"explicit.stat_210067635","text":"공격 속도 #% 증가(특정)"},
            {"id":"explicit.stat_1692879867","text":"플레이어에게 적용되는 출혈 지속시간 #% 증가"},
            {"id":"explicit.stat_986397080","text":"플레이어에게 적용되는 점화 지속시간 #% 감소"},
            {"id":"explicit.stat_4220027924","text":"냉기 저항 #%"},
            {"id":"explicit.stat_4067062424","text":"공격 시 냉기 피해 #~# 추가"},
            {"id":"explicit.stat_1999113824","text":"회피 및 에너지 보호막 #% 증가"},
            {"id":"explicit.stat_3675300253","text":"타격이 방사 피해를 줌"},
            {"id":"explicit.stat_986616727","text":"플레이어가 유발한 저주가 저주에 걸린 적 사망 시 3미터 내의 모든 적에게 퍼짐"}]},
          {"id":"desecrated","entries":[
            {"id":"desecrated.stat_4220027924","text":"냉기 저항 #%"},
            {"id":"desecrated.stat_3932115504","text":"이동 중 투사체 공격 시 #% 확률로 투사체 2개 추가 발사"}]},
          {"id":"implicit","entries":[{"id":"implicit.stat_1570770415","text":"호신부 충전 소모량 #% 감소"}]},
          {"id":"rune","entries":[{"id":"rune.stat_1509134228","text":"물리 피해 #% 증가"}]}]}
        """, """{"result":[]}""", """{"result":[]}"""));

    private static ListedMod Read(string text, string hash, string mods, string list = "explicitMods")
    {
        using var item = JsonDocument.Parse($$"""{"{{list}}":[{"description":"{{text}}","hash":"stat.{{hash}}","mods":[{{mods}}]}]}""");
        return Assert.Single(ItemSearchService.ReadMods(item.RootElement));
    }

    private static string Part(string tier, params (string Min, string Max)[] ranges) =>
        $$"""{"tier":"{{tier}}","magnitudes":[{{string.Join(",", ranges.Select(range => $$"""{"min":"{{range.Min}}","max":"{{range.Max}}"}"""))}}]}""";

    [Theory]
    // 고유 아이템. 타락으로 범위를 넘긴 수치도 그대로 쓴다.
    [InlineData("[Physical|물리] 피해 207% 증가", "explicit.stat_1509134228", "", "150", "200", "150~200", 207.0, null, "150~200")]
    // 줄어드는 수치: 글 옆에는 글의 부호로, 조건에는 거래소가 쓰는 음수로. 단계가 없으면 어느 쪽이 좋은지 몰라 비운다.
    [InlineData("[Attack|공격] 속도 13% 감소", "explicit.stat_210067635", "", "-15", "-10", "10~15", null, null, "-15~-10")]
    [InlineData("플레이어에게 적용되는 [Bleeding|출혈] 지속시간 57% 감소", "explicit.stat_1692879867", "S1", "-60", "-56", "56~60", null, -57.0, "-60~-56")]
    // 거래소 문구 자체가 "감소"이면 양수로 찾는다.
    [InlineData("플레이어에게 적용되는 [Ignite|점화] 지속시간 54% 감소", "explicit.stat_986397080", "S2", "51", "55", "51~55", 54.0, null, "51~55")]
    // 음수로 적힌 수치는 클수록 좋다.
    [InlineData("[Resistances|냉기] 저항 -14%", "explicit.stat_4220027924", "", "-15", "-10", "-15~-10", -14.0, null, "-15~-10")]
    // 수치가 없거나 정해진 옵션
    [InlineData("[Strike|타격]이 방사 피해를 줌", "explicit.stat_3675300253", "", "1", "1", null, null, null, null)]
    [InlineData("플레이어가 유발한 저주가 저주에 걸린 적 사망 시 3미터 내의 모든 적에게 퍼짐", "explicit.stat_986616727", "", "1", "1", null, null, null, null)]
    // 수치가 아닌 숫자(2개)는 쓰지 않는다. 일반 옵션에 없는 훼손 옵션은 훼손으로 찾는다.
    [InlineData("이동 중 투사체 공격 시 13% 확률로 투사체 2개 추가 발사", "desecrated.stat_3932115504", "S1", "10", "18", "10~18", 13.0, null, "10~18")]
    // 거래소가 큰 쪽을 앞에 적은 범위
    [InlineData("호신부 충전 소모량 12% 감소", "implicit.stat_1570770415", "", "15", "10", "10~15", 12.0, null, "10~15")]
    public void TurnsListedModIntoCondition(string text, string hash, string tier, string min, string max, string? shown, double? low, double? high, string? range)
    {
        var mod = Read(text, hash, Part(tier, (min, max)));
        var condition = ModCondition.From(mod, Index);

        Assert.Equal(shown, mod.RangeText);
        Assert.NotNull(condition);
        Assert.Equal((hash, low, high, range), (condition.Stat.Id, condition.Min, condition.Max, condition.RangeText));
    }

    [Fact]
    public void AveragesTwoNumbersAndAddsMergedRanges()
    {
        var added = Read("[Attack|공격] 시 냉기 피해 12~24 추가", "explicit.stat_4067062424", Part("P3", ("8", "13"), ("19", "25")));
        Assert.Equal("8~13, 19~25", added.RangeText);
        Assert.Equal((18.0, "13.5~19"), (ModCondition.From(added, Index)!.Min, ModCondition.From(added, Index)!.RangeText));

        var merged = Read("회피 및 에너지 보호막 90% 증가", "explicit.stat_1999113824", $"{Part("P5", ("56", "67"))},{Part("P3", ("27", "32"))}");
        Assert.Equal(("83~99", 3), (merged.RangeText, merged.Tier));
    }

    [Fact]
    public void SearchesDesecratedModAsExplicitButKeepsRunes()
    {
        Assert.Equal("explicit.stat_4220027924", ModCondition.From(Read("냉기 저항 +28%", "desecrated.stat_4220027924", Part("S4", ("26", "30"))), Index)!.Stat.Id);

        var rune = Read("물리 피해 36% 증가", "rune.stat_1509134228", string.Empty, "runeMods");
        Assert.Null(rune.RangeText);
        Assert.Equal(("rune.stat_1509134228", 36.0), (ModCondition.From(rune, Index)!.Stat.Id, ModCondition.From(rune, Index)!.Min));
    }

    [Fact]
    public void UnknownModCannotBeSearched()
    {
        Assert.Null(ModCondition.From(new ListedMod("explicit", "힘 +30"), Index));
        Assert.Null(ModCondition.From(Read("모르는 옵션 3", "explicit.stat_9", Part("", ("1", "5"))), Index));
    }
}
