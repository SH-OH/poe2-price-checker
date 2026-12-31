using System.Text.Json;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>시세 창의 체크를 마지막에 고른 대로 다음 아이템에도 쓰는지.</summary>
public sealed class FilterMemoryTests : IDisposable
{
    private const string RareRing = "아이템 종류: 반지\n아이템 희귀도: 희귀\n폭풍 고리\n루비 반지\n--------\n아이템 레벨: 75\n--------\n카오스 저항 +12%\n생명력 최대치 +80\n화염 저항 +30%";
    private const string OtherRing = "아이템 종류: 반지\n아이템 희귀도: 희귀\n바람 고리\n루비 반지\n--------\n아이템 레벨: 81\n--------\n카오스 저항 +9%\n생명력 최대치 +60\n화염 저항 +20%";
    private const string TwoOptionRing = "아이템 종류: 반지\n아이템 희귀도: 희귀\n바람 고리\n루비 반지\n--------\n아이템 레벨: 81\n--------\n생명력 최대치 +60\n화염 저항 +20%";
    private const string WhiteRing = "아이템 종류: 반지\n아이템 희귀도: 일반\n루비 반지\n--------\n아이템 레벨: 82";
    private const string Waystone = "아이템 종류: 경로석\n아이템 희귀도: 희귀\n잊힌 길\n경로석 (15등급)\n--------\n아이템 희귀도: +16%\n경로석 출현 확률: +135%\n--------\n아이템 레벨: 79\n--------\n이동 속도 25% 증가";

    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));
    private readonly TradeApiClient api;
    private readonly PriceCheckService service;
    private FilterMemory memory = new();

    public FilterMemoryTests()
    {
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean: true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean: true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean: true));
        api = new TradeApiClient(ServerInfo.Kakao, "test", handler, new RateLimiter(new Dictionary<string, IReadOnlyList<RateLimitRule>> { ["data"] = [] }));
        service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));
    }

    private Task<PriceCheckPlan> Plan(string text, params PriceCheckPlan[] seen) => service.PlanAsync(text, new PriceCheckOptions("Standard"), default, memory, seen);

    [Fact]
    public async Task LastChoiceIsUsedForTheNextItem()
    {
        var first = await Plan(RareRing);
        Assert.Equal((false, false, false), (first.AllowOneMissing, first.UseBaseType, first.UseItemLevel));
        memory.Keep(first, SearchCheck.OneMissing, true);
        memory.Keep(first, SearchCheck.SameBase, true);
        memory.Keep(first, SearchCheck.ItemLevel, true);

        // 프로그램을 껐다 켜도 남는다.
        memory = JsonSerializer.Deserialize<FilterMemory>(JsonSerializer.Serialize(memory))!;
        var next = await Plan(OtherRing);
        Assert.Equal((true, true, true, true), (next.AllowOneMissing, next.SearchesWithOneMissing, next.UseBaseType, next.UseItemLevel));
        Assert.All(next.Stats, stat => Assert.True(stat.Enabled));
        // 이 체크가 화면에 없는 아이템에서는 몰래 켜지 않는다.
        Assert.False((await Plan(TwoOptionRing)).AllowOneMissing);

        memory.Keep(next, SearchCheck.OneMissing, false);
        memory.Keep(next, SearchCheck.SameBase, false);
        memory.Keep(next, SearchCheck.ItemLevel, false);
        Assert.Empty(memory.Changed);
        Assert.False((await Plan(RareRing)).AllowOneMissing);
    }

    /// <summary>희귀 장비에서 껐다고 흰 장비나 경로석까지 베이스 없이 찾으면 값이 엉뚱해진다.</summary>
    [Fact]
    public async Task ItemsThatStartCheckedAreRememberedApart()
    {
        var rare = await Plan(RareRing);
        memory.Keep(rare, SearchCheck.SameBase, true);
        memory.Keep(rare, SearchCheck.SameBase, false);
        var white = await Plan(WhiteRing);
        Assert.Equal((true, true, true), (white.UseBaseType, white.UseItemLevel, white.ExcludeCorrupted));

        memory.Keep(white, SearchCheck.SameBase, false);
        memory.Keep(white, SearchCheck.NoCorrupted, false);
        white = await Plan(WhiteRing);
        Assert.Equal((false, true, false), (white.UseBaseType, white.UseItemLevel, white.ExcludeCorrupted));
        // 꺼진 채로도 다시 켤 수 있게 체크는 남아 있다.
        Assert.True(white.StartChecks[SearchCheck.NoCorrupted]);
        Assert.True((await Plan(Waystone)).UseBaseType);
        Assert.False((await Plan(RareRing)).UseBaseType);
    }

    [Fact]
    public async Task UniqueItemsAreRememberedApart()
    {
        memory.Keep(await Plan(RareRing), SearchCheck.ItemLevel, true);
        var unique = await Plan(TestData.KoreanUniqueBelt);
        Assert.False(unique.UseItemLevel);
        Assert.DoesNotContain(SearchCheck.SameBase, unique.StartChecks.Keys);
    }

    [Fact]
    public async Task SameItemKeepsEditedOptions()
    {
        var first = await Plan(RareRing);
        // 고치지 않은 아이템은 처음 값으로 찾는다.
        Assert.False((await Plan(RareRing, first)).Edited);

        first.Edited = true;
        first.Stats[0].Enabled = false;
        first.Stats[1].Min = 50;
        // 거래소가 다 받지 않아 프로그램이 끈 것은 사용자가 끈 것이 아니다.
        first.Stats[2].Enabled = false;
        first.LeftOut.Add(first.Stats[2]);

        var again = await Plan(RareRing, await Plan(OtherRing), first);
        Assert.True(again.Edited);
        Assert.Equal([false, true, true], again.Stats.Select(stat => stat.Enabled));
        Assert.Equal([12d, 50d, 30d], again.Stats.Select(stat => stat.Min));

        // 그 사이에 "찾을 옵션 수치"를 바꿨으면, 직접 적지 않은 최솟값은 새 설정을 따른다.
        var half = await service.PlanAsync(RareRing, new PriceCheckOptions("Standard", StatMinPercent: 50), default, memory, [first]);
        Assert.Equal([6d, 50d, 15d], half.Stats.Select(stat => stat.Min));

        Assert.All((await Plan(OtherRing, first)).Stats, stat => Assert.True(stat.Enabled));
    }

    public void Dispose()
    {
        api.Dispose();
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }
}
