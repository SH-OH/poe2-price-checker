using System.Text.Json;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>매물에 적힌 부여 스킬, 호신부 효과, 옵션 분류, 아이템 상태. 글과 모양은 2026-12-29 카카오 거래소에서 받은 것이다.</summary>
public sealed class GrantedSkillTests
{
    private const string Ligurium = """
        {"name":"리구리움 부적","typeLine":"청금석 목걸이","rarity":"Unique","mutated":true,"corrupted":true,"doubleCorrupted":true,
         "grantedSkills":[{"name":"스킬 부여","values":[["18레벨 자기 희생",25]],"icon":"talisman.png","domain":"skill","hash":"stat.skill.self_sacrifice"}],
         "explicitMods":[{"description":"[Spirit|정신력] +31","domain":"explicit","hash":"stat.explicit.stat_3981240776"},
                         {"description":"생명력 재생이 [EnergyShield|에너지 보호막]에 대신 적용","domain":"explicit","flags":{"mutated":true},"hash":"stat.explicit.stat_632761194"}],
         "socketedItems":[
           {"typeLine":"상위 철 룬","socket":0},
           {"typeLine":"자기 희생","gemSkill":"talisman.png","sockets":[{"group":0,"type":"gem"},{"group":1,"type":"gem"}],
            "properties":[{"name":"[Buff|버프]","values":[]},{"name":"레벨","values":[["18",0]],"type":5},{"name":"소모","values":[["마나 24",0]]}],
            "secDescrText":"생명력을 [EnergyShield|에너지 보호막]으로 회복합니다.",
            "gemTabs":[{"name":"자기 희생","pages":[{"stats":["최대 생명력의 20% 희생","희생한 생명력의 385% 회복"]}]}]}]}
        """;

    private static readonly ItemSearchIndex Index = new(TradeCatalog.Load(
        """{"result":[{"id":"skill","entries":[{"id":"skill.self_sacrifice","text":"스킬 부여: #레벨 자기 희생"},{"id":"skill.tasalios_charge","text":"스킬 부여: #레벨 타살리오의 돌진"}]}]}""",
        """{"result":[]}""", """{"result":[]}"""));

    private static T With<T>(string json, Func<JsonElement, T> read)
    {
        using var item = JsonDocument.Parse(json);
        return read(item.RootElement);
    }

    private static string[] Mods(string json) =>
        With(json, item => ItemSearchService.ReadMods(item).Select(mod => mod.Label is { } label ? $"[{label}] {mod.Text}" : mod.Text).ToArray());

    [Fact]
    public void ReadsNameDescriptionAndNumbersFromTheGem()
    {
        var skill = Assert.Single(With(Ligurium, GrantedSkill.Read));

        Assert.Equal(("18레벨 자기 희생", "talisman.png", 2), (skill.Name, skill.Icon, skill.SupportSockets));
        Assert.Equal("생명력을 에너지 보호막으로 회복합니다.", skill.Description);
        Assert.Equal(["소모 마나 24", "최대 생명력의 20% 희생", "희생한 생명력의 385% 회복"], skill.Details);
    }

    [Fact]
    public void SkillBecomesConditionWithItsLevel()
    {
        var condition = ModCondition.From(Assert.Single(With(Ligurium, GrantedSkill.Read)).Mod, Index)!;

        Assert.Equal(("skill.self_sacrifice", 18.0, null), (condition.Stat.Id, condition.Min, condition.Max));
        Assert.Equal("skill.self_sacrifice", Assert.Single(Index.FindStats("자기 희생")).Id);
    }

    /// <summary>거래소는 "역류"의 돌진 스킬 id를 창에 기본으로 있는 "창 투척"에 붙여 준다.</summary>
    [Fact]
    public void MisplacedIdGoesToTheSkillWithLevel()
    {
        var skills = With("""
            {"grantedSkills":[{"name":"스킬 부여","values":[["창 투척",25]],"hash":"stat.skill.tasalios_charge"},{"name":"스킬 부여","values":[["14레벨 타살리오의 돌진",25]]}]}
            """, GrantedSkill.Read);

        Assert.Equal([null, "skill.tasalios_charge"], skills.Select(skill => skill.Mod.SearchId));
        Assert.All(skills, skill => Assert.Null(skill.Description));
        Assert.Equal([false, true], skills.Select(skill => skill.HasOwnLevel));
        Assert.Null(ModCondition.From(skills[0].Mod, Index));
        Assert.Equal(14, ModCondition.From(skills[1].Mod, Index)!.Min);
    }

    [Fact]
    public void SeparateTabsKeepTheirNames()
    {
        var skill = Assert.Single(With("""
            {"grantedSkills":[{"name":"스킬 부여","values":[["16레벨 혈월",25]]}],
             "socketedItems":[{"gemTabs":[{"name":"충격","pages":[{"stats":["피해 10"]}]},{"name":"얼음 파편","pages":[{"description":"투사체입니다.","properties":[{"name":"시전 속도","values":[["1.00초",0]]}],"stats":["피해 5"]}]}]}]}
            """, GrantedSkill.Read));

        Assert.Equal(["[충격]", "피해 10", "[얼음 파편]", "투사체입니다.", "시전 속도 1.00초", "피해 5"], skill.Details);
        Assert.Equal(0, skill.SupportSockets);
    }

    [Fact]
    public void ItemWithoutSkillsHasNone() => Assert.Empty(With("""{"explicitMods":[]}""", GrantedSkill.Read));

    [Fact]
    public void ModsShowWhereTheyCameFrom() => Assert.Equal(
        ["[인챈트] 할당 연마한 칼날", "[할당한 패시브] 연마한 칼날: 정확도 15% 증가, 피해 50% 증가", "[효과] 카오스 저항 +18%", "[분열] 투사체 속도 23% 증가", "[훼손] 힘 +9", "[제작] 민첩 +9", "[함양] 지능 +9", "생명력 최대치 +9", "[드러나지 않음] 접두어 속성 부여 \"장막\""],
        Mods("""
            {"enchantMods":[{"description":"할당 [A|연마한 칼날]"}],"utilityMods":["[Resistances|카오스] 저항 +18%"],
             "notableProperties":[{"name":"연마한 칼날","values":[["[Accuracy|정확도] 15% 증가",0],["피해 50% 증가",0]],"type":28}],
             "explicitMods":[{"description":"투사체 속도 23% 증가","domain":"fractured","flags":{"fractured":true}},{"description":"힘 +9","domain":"desecrated"},{"description":"민첩 +9","domain":"crafted"},
                             {"description":"지능 +9","domain":"explicit","flags":{"mutated":true}},{"description":"생명력 최대치 +9","domain":"explicit"}],
             "veiledMods":[{"description":"접두어 속성 부여 \"장막\"","image":"Breach01"}]}
            """));

    /// <summary>유물의 옵션은 모두 같은 분류라 줄마다 적지 않는다.</summary>
    [Fact]
    public void RelicModsStayPlain() => Assert.Equal(["명예 저항 +5%"], Mods("""{"explicitMods":[{"description":"명예 저항 +5%","domain":"sanctum"}]}"""));

    [Fact]
    public void GemShowsWeapons() => Assert.Equal(
        "레벨 20 · 쓸 수 있는 무기: 석궁",
        With("""{"frameType":4,"properties":[{"name":"레벨","values":[["20",0]],"type":5}],"weaponRequirements":[{"name":"","values":[["[Crossbow|석궁]",0]]}]}""", ItemSearchService.ReadProperties));

    [Fact]
    public async Task ListingCarriesSkillsAndStates()
    {
        const string other = """{"typeLine":"벨벳 모자","rarity":"Rare","identified":false,"unidentifiedTier":2,"duplicated":true,"sanctified":true,"foreseeing":true,"corrupted":true}""";
        using var api = new TradeApiClient(ServerInfo.Kakao, "test", new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(true)).On(HttpMethod.Get, "data/items", TestData.ItemsJson(true)).On(HttpMethod.Get, "data/static", TestData.StaticJson(true))
            .On(HttpMethod.Post, "search/", """{"id":"Q","total":2,"result":["a","b"]}""")
            .On(HttpMethod.Get, "fetch/", $$"""{"result":[{"id":"a","listing":{"fee":1},"item":{{Ligurium}}},{"id":"b","listing":{"fee":1},"item":{{other}}}]}"""));
        var folder = Directory.CreateTempSubdirectory("poe2pc-skill").FullName;
        var query = new ItemSearchQuery(SearchTarget.ForTerm("부적"));
        var saved = new SavedResults(Path.Combine(folder, "saved"));
        var result = await new ItemSearchService(api, new TradeDataStore(api, folder), saved: saved).SearchAsync(query, "Standard");

        var first = result.Listings[0];
        Assert.Equal("18레벨 자기 희생", Assert.Single(first.Skills).Name);
        Assert.Equal("스킬 부여: 18레벨 자기 희생", first.Mods[0].Text);
        Assert.Equal(["두 번 타락", "함양된 바알 고유"], first.States);
        Assert.Equal(["미확인 (등급 2)", "타락", "복제됨", "축성됨", "예견"], result.Listings[1].States);
        Assert.True(result.Listings[1] is { Mirrored: true, Sanctified: true, Corrupted: true, Unidentified: true });

        // 파일에 남겼다가 다시 읽어도 빠지는 것이 없다.
        var again = await new ItemSearchService(api, new TradeDataStore(api, folder), saved: saved).SearchAsync(query, "Standard");
        Assert.NotSame(result, again);
        Assert.Equivalent(result.Listings, again.Listings, strict: true);
    }
}
