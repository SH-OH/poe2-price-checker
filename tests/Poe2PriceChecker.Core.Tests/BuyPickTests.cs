using System.Text;
using System.Text.Json;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>구매 추천: 매물 자료에서 옵션 단계 읽기, 점수, 순위.</summary>
public sealed class BuyPickTests : IDisposable
{
    private const string Life = "stat_3299347043";
    private const string FireResistance = "stat_3372524247";
    private const string Accuracy = "stat_803737631";

    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private static readonly ItemSearchQuery Rings = new(new SearchTarget(SearchTargetKind.ItemKind, "반지", "", "accessory.ring"));

    private static ListedMod Mod(string id, int tier, string category = "explicit") => new(category, $"{id} T{tier}") { StatId = id, Tier = tier, Value = 10 };

    private static MarketListing Ring(double exalted, params ListedMod[] mods) =>
        new(MarketVenue.Instant, exalted, "exalted", "엑잘티드 오브") { Name = "반지", Rarity = "Rare", Slot = ItemSlots.Ring, ExaltedValue = exalted, Mods = mods };

    private static string Icon(string path) =>
        "https://web.poecdn.com/gen/image/" + Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""[25,14,{"f":"{{path}}","w":1,"h":1,"scale":1,"realm":"poe2"}]""")).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "/14608c24b1/Icon.png";

    [Fact]
    public void ReadsTierRollAndStatId()
    {
        // 2026-12-27 카카오 거래소 응답 모양
        using var item = JsonDocument.Parse("""
            {"implicitMods":[{"description":"[Resistances|냉기] 저항 +30%","hash":"stat.implicit.stat_4220027924","mods":[{"level":15,"magnitudes":[{"min":"20","max":"30"}]}]}],
             "explicitMods":[
              {"description":"생명력 최대치 +115","hash":"stat.explicit.stat_3299347043","mods":[{"tier":"P2","level":46,"magnitudes":[{"min":"100","max":"120"}]}]},
              {"description":"공격 시 화염 피해 5~20 추가","hash":"stat.explicit.stat_1573130764","mods":[{"tier":"P11","magnitudes":[{"min":"5","max":"10"},{"min":"15","max":"25"}]}]},
              {"description":"원소 피해의 100%를 카오스 피해로 전환","hash":"stat.explicit.stat_1","mods":[{"magnitudes":[{"min":"100","max":"100"}]}]},
              {"description":"받는 피해 15% 감소","hash":"stat.explicit.stat_2","mods":[{"tier":"S1","magnitudes":[{"min":"-20","max":"-10"}]}]},
              "[Strength|힘] +30"]}
            """);
        var mods = ItemSearchService.ReadMods(item.RootElement);

        Assert.Equal(("stat_4220027924", null, 1.0), (mods[0].StatId, mods[0].Tier, mods[0].Roll));
        Assert.Equal((Life, 2, 0.75, 115.0), (mods[1].StatId, mods[1].Tier, mods[1].Roll, mods[1].Value));
        Assert.Equal((11, 0.25), (mods[2].Tier, mods[2].Roll));
        Assert.Null(mods[3].Roll);
        Assert.Equal((1, 0.5), (mods[4].Tier, mods[4].Roll));
        Assert.Equal(new ListedMod("explicit", "힘 +30"), mods[5]);
    }

    [Theory]
    [InlineData("2DItems/Rings/Basetypes/SapphireRing", ItemSlots.Ring)]
    [InlineData("2DItems/Armours/BodyArmours/Basetypes/A", ItemSlots.BodyArmour)]
    [InlineData("2DItems/Offhand/Foci/Basetypes/A", ItemSlots.Focus)]
    [InlineData("2DItems/Weapons/OneHandWeapons/Scepters/A", ItemSlots.Sceptre)]
    [InlineData("2DItems/Weapons/TwoHandWeapons/Staves/A", ItemSlots.Staff)]
    [InlineData("2DItems/Weapons/TwoHandWeapons/Bows/A", ItemSlots.AttackWeapon)]
    [InlineData("2DItems/Jewels/A", null)]
    public void ReadsSlotFromIcon(string path, string? slot) => Assert.Equal(slot, ItemSlots.FromIcon(Icon(path)));

    [Theory]
    [InlineData(null)]
    [InlineData("https://example.com/a.png")]
    [InlineData("https://web.poecdn.com/gen/image/!!!/a/b.png")]
    [InlineData("https://web.poecdn.com/gen/image/bm90IGpzb24/a/b.png")]
    public void UnknownIconsHaveNoSlot(string? icon) => Assert.Null(ItemSlots.FromIcon(icon));

    [Fact]
    public void ScoresCoreSupportAndWantedMods()
    {
        var none = new HashSet<string>();
        Assert.Equal([3, 2, 1, 0], new[] { 1, 2, 3, 4 }.Select(tier => GearScore.Of(Mod(Life, tier), ItemSlots.Ring, none)));
        // 마나는 반지의 보조 옵션, 정확도는 찾는 사람이 적은 옵션이다.
        Assert.Equal([1, 1, 0], new[] { 1, 2, 3 }.Select(tier => GearScore.Of(Mod("stat_1050105434", tier), ItemSlots.Ring, none)));
        Assert.Equal(0, GearScore.Of(Mod(Accuracy, 1), ItemSlots.Ring, none));
        Assert.Equal(0, GearScore.Of(Mod(Life, 1, "implicit"), ItemSlots.Ring, none));

        // 검색 조건에 넣은 옵션은 핵심으로 보고 두 배를 준다. 합계 옵션은 거기 드는 옵션마다 준다. 뺄 옵션은 아니다.
        var wanted = GearScore.Wanted(Rings with
        {
            StatGroups =
            [
                new StatGroup(StatGroupKind.And, [new StatCondition("explicit." + Accuracy, 100), new StatCondition("pseudo.pseudo_total_elemental_resistance", 70)]),
                new StatGroup(StatGroupKind.Not, [new StatCondition("explicit." + Life, null)]),
            ],
        });
        Assert.Equal(6, GearScore.Of(Mod(Accuracy, 1), ItemSlots.Ring, wanted));
        Assert.Equal(4, GearScore.Of(Mod(FireResistance, 2), ItemSlots.Ring, wanted));
        Assert.Equal(3, GearScore.Of(Mod(Life, 1), ItemSlots.Ring, wanted));
    }

    [Fact]
    public void PrefersBetterModsForTheMoneyOverCheapestAndBest()
    {
        var picks = BuyPicker.Pick(
        [
            Ring(1),
            Ring(2, Mod(Life, 3)),
            Ring(5, Mod(Life, 2), Mod(FireResistance, 2)),
            Ring(6, Mod(Life, 3)),
            Ring(8, Mod(FireResistance, 3)),
            Ring(900, Mod(Life, 1), Mod(FireResistance, 1)),
        ], Rings);

        Assert.Equal((6, 6, 0, 0), (picks.Seen, picks.Compared, picks.NotInstant, picks.Unclear));
        Assert.Equal([2, 3, 1], picks.Picks.Select(pick => pick.Position));
        // 2엑: 같은 점수에 더 비싼 둘을 이긴다. 5엑: 더 비싸고 못한 둘을 이긴다. 1엑과 900엑은 이긴 것이 없다.
        Assert.Equal([(2, 0, 5), (2, 0, 5), (0, 0, 5)], picks.Picks.Select(pick => (pick.Wins, pick.Losses, pick.Compared)));
        Assert.Equal([Life, FireResistance], picks.Picks[1].GoodMods.Select(mod => mod.StatId));
    }

    [Fact]
    public void NearlyEqualPricesCountAsTheSame()
    {
        var picks = BuyPicker.Pick([Ring(100), Ring(104, Mod(Life, 1))], Rings).Picks;
        Assert.Equal((2, 1, 0), (picks[0].Position, picks[0].Wins, picks[0].Losses));
        Assert.Equal((0, 1), (picks[1].Wins, picks[1].Losses));
    }

    [Fact]
    public void LeavesOutWhatCannotBeBoughtRightAway()
    {
        var good = Ring(1, Mod(Life, 1));
        var picks = BuyPicker.Pick(
        [
            good with { Venue = MarketVenue.InPerson },
            good with { Venue = MarketVenue.InGameExchange },
            good with { IsPriceHint = true },
            good with { CurrencyId = "" },
            good with { Unidentified = true },
            Ring(3),
        ], Rings);

        Assert.Equal((5, 1, 1, 3), (picks.Seen, picks.Compared, picks.NotInstant, picks.Unclear));
        Assert.Equal((6, 0), (Assert.Single(picks.Picks).Position, picks.Picks[0].Compared));
        Assert.Empty(BuyPicker.Pick([good with { Venue = MarketVenue.InPerson }], Rings).Picks);
        Assert.Empty(BuyPicker.Pick([], Rings).Picks);
    }

    [Fact]
    public void WithoutRatesComparesTheMostCommonCurrency()
    {
        MarketListing In(string currency, double amount) => Ring(amount) with { CurrencyId = currency, ExaltedValue = null };
        var picks = BuyPicker.Pick([In("chaos", 3), In("divine", 1), In("chaos", 2)], Rings);
        Assert.Equal((2, 1), (picks.Compared, picks.Unclear));
        Assert.Equal([3, 1], picks.Picks.Select(pick => pick.Position));

        // 하나만 환율을 모르면 그것만 뺀다.
        picks = BuyPicker.Pick([Ring(3), In("mystery", 1), Ring(2)], Rings);
        Assert.Equal([3, 1], picks.Picks.Select(pick => pick.Position));
    }

    [Fact]
    public void WeaponsWeighDamageAsMuchAsMods()
    {
        MarketListing Bow(double damage, params ListedMod[] mods) => Ring(1, mods) with { Slot = ItemSlots.AttackWeapon, Stats = new() { DamagePerSecond = damage } };
        var picks = BuyPicker.Pick([Bow(300, Mod("stat_1509134228", 3)), Bow(100, Mod("stat_1509134228", 2)), Bow(290, Mod("stat_1509134228", 2))], Rings).Picks;
        Assert.Equal(PickBasis.ModsAndDamage, picks[0].Basis);
        Assert.Equal([3, 1, 2], picks.Select(pick => pick.Position));
    }

    [Fact]
    public void UniquesCompareRollsOfTheSameItem()
    {
        MarketListing Unique(string name, double exalted, double? roll) =>
            Ring(exalted, new ListedMod("explicit", "x") { Roll = roll }) with { Rarity = "Unique", Name = name };
        var picks = BuyPicker.Pick([Unique("가", 10, 0.1), Unique("가", 10, 0.9), Unique("가", 12, 0.5), Unique("나", 1, 1.0)], Rings).Picks;
        Assert.Equal((2, PickBasis.Rolls, 0.9, 2), (picks[0].Position, picks[0].Basis, picks[0].Roll, picks[0].Compared));
        Assert.Equal(0, picks.Single(pick => pick.Listing.Name == "나").Compared);

        Assert.Equal(PickBasis.PriceOnly, BuyPicker.Pick([Unique("가", 10, null)], Rings).Picks[0].Basis);
    }

    [Theory]
    // 2026-12-27 카카오 매물의 글과 범위. 타락하면 원래 범위를 벗어난다.
    [InlineData("물리 피해 160% 증가", "stat_1509134228", 150, 200, 0.2)]
    [InlineData("물리 피해 224% 증가", "stat_1509134228", 150, 200, 1.48)]
    [InlineData("물리 피해 130% 증가", "stat_1509134228", 150, 200, -0.4)]
    [InlineData("공격 속도 15% 감소", "stat_210067635", -15, -10, 0.0)]
    [InlineData("공격 속도 9% 감소", "stat_210067635", -15, -10, 1.2)]
    [InlineData("플라스크 충전 소모량 15% 감소", "stat_644456512", 15, 10, 1.0)]
    [InlineData("플라스크 충전 소모량 11% 감소", "stat_644456512", 15, 10, 0.2)]
    [InlineData("호신부 충전 소모량 5% 감소", "stat_1570770415", 10, -10, 0.75)]
    [InlineData("호신부 충전 소모량 6% 증가", "stat_1570770415", 10, -10, 0.2)]
    [InlineData("플레이어에게 적용되는 감전 지속시간 50% 감소", "stat_99927264", 30, 50, 1.0)]
    [InlineData("디버프의 감속 효력 20% 감소", "stat_924253255", -20, -10, 1.0)]
    [InlineData("피격 시 받는 물리 피해 -4", "stat_321765853", -5, -3, 0.5)]
    [InlineData("화염 저항 -10%", "stat_3372524247", -20, 20, 0.25)]
    [InlineData("최근 4초 이내 치명타 명중 시 시전 속도 18% 증가", "stat_1", 10, 20, 0.8)]
    [InlineData("투사체 공격 사용 불가", "stat_1961849903", 1, 1, null)]
    public void RollIsHowGoodTheNumberIs(string text, string stat, double min, double max, double? expected)
    {
        var roll = RollQuality.Of(text, stat, [(min, max)]);
        Assert.Equal(expected is null, roll is null);
        Assert.Equal(expected ?? 0, roll ?? 0, 6);
    }

    [Theory]
    [InlineData("공격 시 화염 피해 5~20 추가", 0.25)]
    [InlineData("공격 시 화염 피해 11~30 추가", 1.35)]
    public void RollOfTwoNumbersIsTheirAverage(string text, double expected) =>
        Assert.Equal(expected, RollQuality.Of(text, "stat_1573130764", [(5, 10), (15, 25)])!.Value, 6);

    [Fact]
    public void CorruptedUniqueWeaponsAreJudgedByEveryModAndDamage()
    {
        // 2026-12-27에 순위가 뒤집힌 폭정의 손아귀 매물. 물리 피해와 공격 속도가 빠지고 힘만 견줬다.
        static MarketListing Grip(double exalted, int physical, int slower, int strength, double damage)
        {
            ListedMod Line(string text, string stat, double min, double max) => new("explicit", text) { StatId = stat, Roll = RollQuality.Of(text, stat, [(min, max)]) };
            return Ring(exalted, Line($"물리 피해 {physical}% 증가", "stat_1509134228", 150, 200), Line($"공격 속도 {slower}% 감소", "stat_210067635", -15, -10), Line($"힘 +{strength}", "stat_4080418644", 15, 30))
                with { Rarity = "Unique", Name = "폭정의 손아귀", Slot = ItemSlots.AttackWeapon, Corrupted = true, Stats = new() { DamagePerSecond = damage } };
        }

        var picks = BuyPicker.Pick(
        [
            Grip(154, 224, 9, 27, 49.64), Grip(231, 223, 10, 22, 48.96), Grip(262, 220, 15, 29, 55.08), Grip(308, 221, 13, 31, 56.29),
            Grip(308, 223, 16, 13, 45.56), Grip(360, 227, 14, 27, 46.92), Grip(360, 220, 16, 16, 44.89), Grip(720, 225, 17, 24, 45.22),
        ], Rings).Picks;
        Assert.Equal((1, PickBasis.RollsAndDamage), (picks[0].Position, picks[0].Basis));
        Assert.True(picks[0].Roll > 1);
    }

    [Fact]
    public void GemsAndBasesCompareTheirOwnStats()
    {
        MarketListing Gem(double exalted, int level, int quality) => Ring(exalted) with { Rarity = null, Slot = null, Stats = new() { GemLevel = level, Quality = quality } };
        var gems = BuyPicker.Pick([Gem(1, 5, 0), Gem(5, 20, 20), Gem(5, 18, 0), Gem(9, 18, 0)], Rings).Picks;
        Assert.Equal((2, PickBasis.Gem), (gems[0].Position, gems[0].Basis));

        MarketListing Base(double exalted, int level, int sockets) =>
            Ring(exalted) with { Rarity = "Normal", ItemLevel = level, Stats = new() { Sockets = sockets } };
        var bases = BuyPicker.Pick([Base(5, 79, 0), Base(5, 82, 3), Base(5, 82, 0)], Rings).Picks;
        Assert.Equal((2, PickBasis.Base), (bases[0].Position, bases[0].Basis));
    }

    [Fact]
    public void OtherItemsCompareOnlyWantedStats()
    {
        MarketListing Jewel(double exalted, double value) =>
            Ring(exalted, new ListedMod("explicit", "x") { StatId = "stat_1", Value = value }) with { Slot = null };
        var jewels = new[] { Jewel(1, 5), Jewel(1, 15) };

        var wanted = BuyPicker.Pick(jewels, Rings with { StatGroups = [new StatGroup(StatGroupKind.And, [new StatCondition("explicit.stat_1", 5)])] }).Picks;
        Assert.Equal((2, PickBasis.WantedStats, 1), (wanted[0].Position, wanted[0].Basis, wanted[0].Wins));

        var plain = BuyPicker.Pick(jewels, Rings).Picks;
        Assert.All(plain, pick => Assert.Equal((PickBasis.PriceOnly, 0, 0), (pick.Basis, pick.Wins, pick.Losses)));
    }

    /// <summary>추천은 이미 찾은 매물의 내용만 더 받고, 검색 횟수는 쓰지 않는다.</summary>
    [Fact]
    public async Task LoadsUpToFiftyListingsWithoutSearchingAgain()
    {
        static string Row(int number) => $$$"""
            {"id":"r{{{number}}}","listing":{"price":{"type":"~b/o","amount":{{{number}}},"currency":"exalted"},"fee":10,"account":{"name":"s"}},
             "item":{"typeLine":"번개 화살","baseType":"번개 화살","frameType":4,"icon":"{{{Icon("2DItems/Gems/A")}}}","sockets":[{},{}],"gemSockets":["W","W"],
              "properties":[{"name":"레벨","values":[["20 (최대)",0]],"type":5},{"name":"퀄리티","values":[["+23%",1]],"type":6}]}}
            """;
        var ids = string.Join(",", Enumerable.Range(1, 60).Select(number => $"\"r{number}\""));
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean: true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean: true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean: true))
            .On(HttpMethod.Post, "search/", $$"""{"id":"Q1","result":[{{ids}}],"total":60}""")
            .On(HttpMethod.Get, "fetch/", $$"""{"result":[{{string.Join(",", Enumerable.Range(1, 10).Select(Row))}}]}""");
        var limits = new Dictionary<string, IReadOnlyList<RateLimitRule>> { ["data"] = [], ["search"] = [], ["fetch"] = [], ["exchange"] = [] };
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", handler, new RateLimiter(limits));
        var service = new ItemSearchService(api, new TradeDataStore(api, cacheRoot));
        var result = await service.SearchAsync(Rings, "Standard");
        Assert.Equal(new ListedStats { GemLevel = 20, Quality = 23, Sockets = 2 }, result.Listings[0].Stats);

        await service.LoadAsync(result, BuyPicker.MaxListings);
        Assert.Equal(50, result.Listings.Count);
        Assert.True(result.HasMore);
        Assert.Equal(1, handler.Requests.Count(request => request.Method == HttpMethod.Post));
        Assert.Equal(5, handler.Requests.Count(request => request.Url.Contains("fetch/")));

        // 이미 다 받았으면 더 묻지 않는다.
        await service.LoadAsync(result, BuyPicker.MaxListings);
        Assert.Equal(5, handler.Requests.Count(request => request.Url.Contains("fetch/")));
    }

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }
}
