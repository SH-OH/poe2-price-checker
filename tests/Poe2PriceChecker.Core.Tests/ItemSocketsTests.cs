using System.Text.Json;
using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>매물의 소켓과 박힌 룬, 그 효과. 글과 모양은 카카오 거래소에서 받은 것이다.</summary>
public sealed class ItemSocketsTests
{
    private const string Ice = """{"typeLine":"빙하 룬","socket":0,"explicitMods":[{"description":"[MartialWeapon|무도 무기]: [Cold|냉기] 피해 6~10 추가"},{"description":"방어구: [Resistances|냉기] 저항 +14%"}]}""";
    private const string GreatIce = """{"typeLine":"상위 빙하 룬","socket":1,"explicitMods":[{"description":"[MartialWeapon|무도 무기]: [Cold|냉기] 피해 9~15 추가"},{"description":"방어구: [Resistances|냉기] 저항 +18%"}]}""";
    private const string BondedLife = "[ShamanOnlyMods|결속됨]: 생명력 최대치 +40";

    private static string Iron(int socket) =>
        $$"""{"typeLine":"상위 철 룬","icon":"iron.png","socket":{{socket}},"explicitMods":[{"description":"[MartialWeapon|무도 무기]: [Physical|물리] 피해 18% 증가"},{"description":"방어구: [Armour|방어도], [Evasion|회피], [EnergyShield|에너지 보호막] 18% 증가"}]}""";

    private static ItemSockets? Read(int sockets, string[] mods, string[] socketed, int frame = 2)
    {
        var item = $$"""
            {"frameType":{{frame}},"sockets":[{{string.Join(',', Enumerable.Range(0, sockets).Select(index => $$"""{"group":{{index}},"type":"rune"}"""))}}],
             "runeMods":[{{string.Join(',', mods.Select(mod => $$"""{"description":"{{mod}}"}"""))}}],
             "explicitMods":[{"description":"생명력 최대치 +90"}],"socketedItems":[{{string.Join(',', socketed)}}]}
            """;
        using var json = JsonDocument.Parse(item);
        return ItemSockets.Read(json.RootElement, ItemSearchService.ReadMods(json.RootElement));
    }

    private static string[] Lines(ItemSockets sockets) =>
        [.. sockets.Groups.Select(group => $"{group.Label}: {string.Join(" / ", group.Mods.Select(mod => mod.Text))}")];

    [Fact]
    public void SameRunesAreCountedAndEmptySocketsRemain()
    {
        var sockets = Read(3, ["[Physical|물리] 피해 36% 증가", BondedLife], [Iron(0), Iron(1)])!;

        Assert.Equal((3, 2, 1), (sockets.Count, sockets.Filled, sockets.Empty));
        Assert.Equal(["상위 철 룬 ×2: 물리 피해 36% 증가"], Lines(sockets));
        Assert.Equal(["iron.png", "iron.png"], sockets.FilledIcons);
        Assert.Equal(["결속됨: 생명력 최대치 +40"], sockets.BondedMods.Select(mod => mod.Text));
        Assert.Empty(sockets.OtherMods);
        Assert.Equal("소켓(홈) 3개: 상위 철 룬 ×2, 1개 비어 있음", sockets.Summary);
    }

    /// <summary>거래소는 같은 효과를 더해서 주므로 둘로 나눌 수 없다.</summary>
    [Fact]
    public void RunesSharingOneEffectAreShownTogether() =>
        Assert.Equal(["빙하 룬 + 상위 빙하 룬: 냉기 저항 +32%"], Lines(Read(2, ["[Resistances|냉기] 저항 +32%"], [GreatIce, Ice])!));

    [Fact]
    public void DifferentRunesKeepTheirOwnEffects() =>
        Assert.Equal(
            ["빙하 룬: 냉기 저항 +14%", "상위 철 룬: 방어도, 회피, 에너지 보호막 18% 증가"],
            Lines(Read(2, ["[Armour|방어도], [Evasion|회피], [EnergyShield|에너지 보호막] 18% 증가", "[Resistances|냉기] 저항 +14%"], [Ice, Iron(1)])!));

    /// <summary>육신 룬의 방어구 효과가 다른 룬의 무기 효과와 글이 같아도, 무기에 끼웠으면 무기 설명만 본다.</summary>
    [Fact]
    public void EffectForAnotherKindOfGearIsNotUsed()
    {
        const string life = """{"typeLine":"육신 룬","socket":0,"explicitMods":[{"description":"무도 무기: 물리 공격 피해의 5%를 생명력으로 흡수"},{"description":"방어구: 생명력 최대치 +30"}]}""";
        const string other = """{"typeLine":"다른 룬","socket":1,"explicitMods":[{"description":"무도 무기: 생명력 최대치 +50"},{"description":"방어구: 힘 +10"}]}""";

        Assert.Equal(
            ["육신 룬: 물리 공격 피해의 5%를 생명력으로 흡수", "다른 룬: 생명력 최대치 +50"],
            Lines(Read(2, ["물리 공격 피해의 5%를 생명력으로 흡수", "생명력 최대치 +50"], [life, other])!));
    }

    /// <summary>실제 매물에서 나온 경우: 상위 육신 룬의 지팡이 설명이 갑옷에 끼운 기초의 룬의 효과와 같다.</summary>
    [Fact]
    public void StaffTextOfOneRuneDoesNotJoinAnotherRuneOnArmour()
    {
        const string basic = """{"typeLine":"기초의 룬","socket":0,"explicitMods":["갑옷:","방어도 +30","에너지 보호막 최대치 +10"]}""";
        const string life = """{"typeLine":"상위 육신 룬","socket":1,"explicitMods":["무도 무기: 물리 공격 피해의 7%를 생명력으로 흡수","마법봉 또는 지팡이: 에너지 보호막 최대치 +60","방어구: 생명력 최대치 +75"]}""";

        Assert.Equal(
            ["기초의 룬: 방어도 +30 / 에너지 보호막 최대치 +10", "상위 육신 룬: 생명력 최대치 +75"],
            Lines(Read(2, ["방어도 +30", "에너지 보호막 최대치 +10", "생명력 최대치 +75"], [basic, life])!));
    }

    /// <summary>끼울 곳만 적힌 줄 아래에 효과가 여러 줄 이어지는 영혼 핵.</summary>
    [Fact]
    public void ReadsSeveralEffectsUnderOnePlace()
    {
        const string core = """{"typeLine":"앗지리의 헌신 영혼 핵","socket":0,"explicitMods":[{"description":"투구:"},{"description":"[Equipped|장착]한 타락한 아이템 하나당 [Spirit|정신력] 1% 증가"},{"description":"[Corrupted|타락]시킬 시 항상 변화 발생"}]}""";

        Assert.Equal(
            ["앗지리의 헌신 영혼 핵: 장착한 타락한 아이템 하나당 정신력 1% 증가 / 타락시킬 시 항상 변화 발생"],
            Lines(Read(1, ["장착한 타락한 아이템 하나당 정신력 1% 증가", "타락시킬 시 항상 변화 발생"], [core])!));
    }

    [Fact]
    public void LeftoverEffectBelongsToTheRuneWithoutOneOrIsShownAlone()
    {
        const string unknown = """{"typeLine":"새 룬","socket":1}""";

        Assert.Equal(["빙하 룬: 냉기 저항 +14%", "새 룬: 힘 +5"], Lines(Read(2, ["냉기 저항 +14%", "힘 +5"], [Ice, unknown])!));
        Assert.Equal(["힘 +5"], Read(1, ["냉기 저항 +14%", "힘 +5"], [Ice])!.OtherMods.Select(mod => mod.Text));
    }

    /// <summary>아이템이 주는 스킬 젬도 socketedItems에 있지만 소켓에 박힌 것이 아니다.</summary>
    [Fact]
    public void GrantedSkillIsNotARune()
    {
        var sockets = Read(2, [], ["""{"typeLine":"생명 잔류물","frameType":4}"""])!;

        Assert.Equal((2, 0), (sockets.Count, sockets.Filled));
        Assert.Empty(sockets.Groups);
        Assert.Equal("소켓(홈) 2개: 모두 비어 있음", sockets.Summary);
    }

    [Fact]
    public void ItemsWithoutSocketsAndGemsHaveNone()
    {
        Assert.Null(Read(0, [], []));
        Assert.Null(Read(3, [], [], frame: 4));
    }

    [Fact]
    public void OnlyGemsKeepSocketsInProperties()
    {
        static string? Properties(int frame)
        {
            using var json = JsonDocument.Parse($$"""{"frameType":{{frame}},"sockets":[{"group":0},{"group":1}]}""");
            return ItemSearchService.ReadProperties(json.RootElement);
        }

        Assert.Equal("홈 2개", Properties(4));
        Assert.Null(Properties(2));
    }
}
