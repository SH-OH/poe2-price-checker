using System.Net;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

public sealed class BuildCatalogTests : IDisposable
{
    private readonly string cacheRoot = Path.Combine(Path.GetTempPath(), "poe2pc-builds-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(cacheRoot))
        {
            Directory.Delete(cacheRoot, recursive: true);
        }
    }

    private static string Json(int revision = 100, string released = "2026-12-17", string updated = "2026-12-20", string url = "https://example.com/a", int secondFrom = 11,
        string supports = "\"원소 병기 I\"", string route = "56651,28992") => $$"""
        {"revision":{{revision}},"patch":{"version":"9.9.9","released":"{{released}}"},"checkedOn":"2026-12-23",
         "basics":[],"quests":[{"id":"q1","act":1,"area":"클리어펠","areaLevel":2,"todo":"베이라 잡기","reward":"냉기 저항 +10%"}],"trials":[],
         "endgame":[{"name":"저항","how":"75%","when":"바로"}],"builds":[
          {"id":"a","name":"가","nickname":"가","className":"레인저","ascendancy":"데드아이","summary":"요약","pros":["p"],"cons":["c"],
           "start":{"requirement":"없음","detail":"바로 시작","steps":[],"budget":[],"budgetNote":""},"ascendancySteps":[],"questPicks":{},
           "stages":[{"from":1,"to":10,"name":"처음","todos":[{"what":"할 일","why":"이유"}],"fight":[{"name":"n","how":"h"}],
                      "skills":[{"ko":"얼음 화살","en":"Ice Shot","supports":[{{supports}}],"use":"쏘기"}],
                      "passives":[{"name":"처음 길","notables":[{"node":28992,"ko":"연마한 본능","en":"Honed Instincts","why":"빨라져요"}],"route":[{{route}}]}],
                      "gear":[{"slot":"활","stats":["물리 피해"]}]},
                     {"from":{{secondFrom}},"to":100,"name":"다음","todos":[],"fight":[],
                      "skills":[{"ko":"얼음 화살","en":"Ice Shot","supports":[{{supports}}],"use":"쏘기"}],"passives":[],"gear":[]}],
           "terms":[],"guides":[{"title":"t","site":"s","language":"한국어","updated":"{{updated}}","url":"{{url}}","levels":"l"},
                                {"title":"old","site":"s","language":"영어","updated":"2026-12-10","url":"https://example.com/b","levels":"l"}]}]}
        """;

    [Fact]
    public void EveryPassiveNodeHasKoreanNameAndDescription()
    {
        var tree = PassiveTree.Bundled;
        foreach (var className in new[] { "레인저", "위치", "머서너리", "헌트리스" })
        {
            Assert.All(tree.Nodes.Where(node => node.Kind != PassiveKind.ClassStart), node =>
            {
                var text = tree.TextOf(node.Id, className);
                Assert.NotNull(text);
                Assert.Matches("[가-힣]", text.Ko);
                Assert.NotEmpty(text.En);
                Assert.All(text.Stats, stat => Assert.Matches("[가-힣]", stat));
                Assert.Equal(node.Kind == PassiveKind.JewelSocket, text.Stats.Count == 0);
            });
        }
    }

    [Fact]
    public void RefundedPassivesCanMoveToAWeaponSet()
    {
        var taken = new TakenPassives();
        taken.Apply(new BuildPassives("처음", [], [1, 2, 3]));
        taken.Apply(new BuildPassives("되돌리기", [], [], Refund: [2, 3]));
        taken.Apply(new BuildPassives("세트 1", [], [2], WeaponSet: 1));

        Assert.Equal([1], taken.Shared);
        Assert.Equal([1, 2], taken.ActiveIn(1).Order());
        Assert.Equal([1], taken.ActiveIn(2));
        Assert.Equal([1, 2], taken.All.Order());

        taken.Apply(new BuildPassives("다시 되돌리기", [], [4], Refund: [2]));
        Assert.Equal([1, 4], taken.ActiveIn(1).Order());

        taken.Apply(new BuildPassives("전부 새로", [], [5], Reset: true));
        Assert.Equal([5], taken.All);
    }

    [Fact]
    public void KnowsWhenAnAscendancyStepIsTakenAndRefunded()
    {
        var stages = new[] { (1, 15), (16, 32), (33, 44), (45, 53), (54, 64), (65, 79), (80, 100) }
            .Select(levels => new BuildStage(levels.Item1, levels.Item2, "구간", [], [], [], [], []));
        var step = new BuildAscendancyStep("가", "a", 1, "이유", From: 16, Until: 54, Nodes: [1]);

        Assert.Equal(
            [AscendancyState.Later, AscendancyState.Now, AscendancyState.Done, AscendancyState.Done, AscendancyState.Refund, AscendancyState.Gone, AscendancyState.Gone],
            stages.Select(step.StateIn));
    }

    /// <summary>10레벨까지 다른 전직을 쓰는 목록.</summary>
    private static string LevelingJson(string leveling = """
        {"ascendancy":"패스파인더","until":10,"swap":"전직을 바꿔요.","steps":[{"ko":"가","en":"a","trial":1,"why":"편해요","from":5,"nodes":[1]}]}
        """) =>
        Json().Replace("\"ascendancySteps\":[]",
            $$"""
            "ascendancySteps":[{"ko":"가","en":"a","trial":1,"why":"강해요","from":11,"nodes":[2]}],"leveling":{{leveling}}
            """);

    [Fact]
    public void UsesTheSameAscendancyEverywhereWithoutLeveling()
    {
        var build = BuildCatalog.Parse(Json()).Builds[0];

        Assert.Null(build.Leveling);
        Assert.All(build.Stages, stage =>
        {
            Assert.Equal(("데드아이", build.AscendancySteps), build.AscendancyIn(stage));
            Assert.Null(build.SwapIn(stage));
        });
    }

    [Fact]
    public void UsesTheLevelingAscendancyUntilItsLastLevel()
    {
        var build = BuildCatalog.Parse(LevelingJson()).Builds[0];
        var leveling = build.Leveling!;

        Assert.Equal(("데드아이", "패스파인더", 10), (build.Ascendancy, leveling.Ascendancy, leveling.Until));
        Assert.Equal(("패스파인더", leveling.Steps), build.AscendancyIn(build.Stages[0]));
        Assert.Equal(("데드아이", build.AscendancySteps), build.AscendancyIn(build.Stages[1]));

        // 바꾸라는 설명은 바꾸는 구간에만 나온다.
        var stages = new[] { (1, 5), (6, 10), (11, 50), (51, 100) }
            .Select(levels => new BuildStage(levels.Item1, levels.Item2, "구간", [], [], [], [], []));
        Assert.Equal([null, null, "전직을 바꿔요.", null], stages.Select(build.SwapIn));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"until":10,"swap":"s","steps":[{"ko":"가","en":"a","trial":1,"why":"w"}]}""")]
    [InlineData("""{"ascendancy":"패스파인더","swap":"s","steps":[{"ko":"가","en":"a","trial":1,"why":"w"}]}""")]
    [InlineData("""{"ascendancy":"패스파인더","until":10,"steps":[{"ko":"가","en":"a","trial":1,"why":"w"}]}""")]
    [InlineData("""{"ascendancy":"패스파인더","until":10,"swap":"s"}""")]
    [InlineData("""{"ascendancy":"패스파인더","until":10,"swap":"s","steps":[]}""")]
    [InlineData("""{"ascendancy":"패스파인더","until":10,"swap":"s","steps":[null]}""")]
    public void RejectsIncompleteLeveling(string leveling) =>
        Assert.Throws<InvalidDataException>(() => BuildCatalog.Parse(LevelingJson(leveling)));

    [Fact]
    public void ReportsLevelingChangesSeparatelyFromTheFinalAscendancy()
    {
        var plain = Entries(LevelingJson("null"));
        var first = Entries(LevelingJson());
        Assert.Equal(first.Count, first.Select(entry => entry.Key).Distinct().Count());

        // 레벨을 올릴 때 쓰는 전직이 새로 생기면 그 줄만 추가된다.
        var added = BuildChanges.Compare(plain, first);
        Assert.All(added, change => Assert.Equal((BuildChangeKind.Added, BuildSection.Start), (change.Kind, change.Section)));
        Assert.Equal(["레벨 올릴 때 전직: 가", "전직 바꾸기"], added.Select(change => change.Name));

        // 이름이 같은 패시브라도 바뀐 쪽만 알린다.
        var step = Assert.Single(BuildChanges.Compare(first, Entries(LevelingJson().Replace("편해요", "빨라요"))));
        Assert.Equal((BuildChangeKind.Changed, "레벨 올릴 때 전직: 가"), (step.Kind, step.Name));
        Assert.Equal("패스파인더 첫 번째 전직, 레벨 5부터. 빨라요", step.After);
        Assert.Equal("전직: 가", Assert.Single(BuildChanges.Compare(first, Entries(LevelingJson().Replace("강해요", "세요")))).Name);
        Assert.Equal("전직 바꾸기", Assert.Single(BuildChanges.Compare(first, Entries(LevelingJson().Replace("전직을 바꿔요.", "꼭 바꿔요.")))).Name);

        static IReadOnlyList<BuildEntry> Entries(string json)
        {
            var catalog = BuildCatalog.Parse(json);
            return BuildChanges.EntriesOf(catalog, catalog.Builds[0]);
        }
    }

    [Fact]
    public void ForgetsGuidesSeenBeforeTheFirstRealOne()
    {
        var file = Path.Combine(cacheRoot, "seen.json");
        var trial = BuildCatalog.Parse(Json(revision: BuildCatalog.FirstRevision - 1));
        new BuildSeenStore(file).MarkSeen(trial, trial.Builds[0]);

        var first = BuildCatalog.Parse(Json(revision: BuildCatalog.FirstRevision, supports: "\"원소 병기 II\""));
        Assert.NotEmpty(new BuildSeenStore(file).ChangesFor(first, first.Builds[0]));
        Assert.Empty(new BuildSeenStore(file, firstRevision: BuildCatalog.FirstRevision).ChangesFor(first, first.Builds[0]));

        // 그 뒤에 바뀐 것은 알려 준다.
        var next = BuildCatalog.Parse(Json(revision: BuildCatalog.FirstRevision + 1));
        Assert.NotEmpty(new BuildSeenStore(file, firstRevision: BuildCatalog.FirstRevision).ChangesFor(next, next.Builds[0]));
    }

    [Fact]
    public void FindsWhatChangedSinceTheGuideWasLastSeen()
    {
        var file = Path.Combine(cacheRoot, "seen.json");
        var first = BuildCatalog.Parse(Json());
        var store = new BuildSeenStore(file);
        Assert.Empty(store.ChangesFor(first, first.Builds[0]));

        // 프로그램을 다시 켜고 새 목록을 받은 경우
        var second = BuildCatalog.Parse(Json(revision: 101, supports: "\"원소 병기 II\"", route: "56651,35234,28992")
            .Replace("\"slot\":\"활\"", "\"slot\":\"석궁\"").Replace("냉기 저항 +10%", "냉기 저항 +15%"));
        store = new BuildSeenStore(file);
        var changes = store.ChangesFor(second, second.Builds[0]);

        var skill = Assert.Single(changes, change => change.Section == BuildSection.Skill);
        Assert.Equal(BuildChangeKind.Changed, skill.Kind);
        Assert.Equal([1, 11], skill.Stages);
        Assert.Contains("원소 병기 I", skill.Before);
        Assert.Contains("원소 병기 II", skill.After);
        Assert.Single(changes, change => change is { Section: BuildSection.Passive, Kind: BuildChangeKind.Changed });
        Assert.Single(changes, change => change is { Section: BuildSection.Gear, Kind: BuildChangeKind.Added, Name: "석궁" });
        Assert.Single(changes, change => change is { Section: BuildSection.Gear, Kind: BuildChangeKind.Removed, Name: "활" });
        Assert.Single(changes, change => change.Section == BuildSection.Quest);
        Assert.Equal(5, changes.Count);

        // 확인했다고 누르기 전에는 계속 보이고, 누르면 사라진다.
        Assert.Equal(5, new BuildSeenStore(file).ChangesFor(second, second.Builds[0]).Count);
        store.MarkSeen(second, second.Builds[0]);
        Assert.Empty(new BuildSeenStore(file).ChangesFor(second, second.Builds[0]));
    }

    [Fact]
    public void NoticesARouteChangeEvenWhenTheTextIsTheSame()
    {
        var before = BuildCatalog.Parse(Json(route: "56651,28992"));
        var after = BuildCatalog.Parse(Json(route: "35234,28992"));

        var change = Assert.Single(BuildChanges.Compare(
            BuildChanges.EntriesOf(before, before.Builds[0]), BuildChanges.EntriesOf(after, after.Builds[0])));

        Assert.Equal(BuildSection.Passive, change.Section);
        Assert.Equal(change.Before, change.After);
    }

    [Fact]
    public void IgnoresABrokenSeenFile()
    {
        Directory.CreateDirectory(cacheRoot);
        var file = Path.Combine(cacheRoot, "seen.json");
        File.WriteAllText(file, "{\"a\":{\"Revision\":1}, ");
        var catalog = BuildCatalog.Parse(Json());

        Assert.Empty(new BuildSeenStore(file).ChangesFor(catalog, catalog.Builds[0]));
        Assert.NotNull(new BuildSeenStore(file).LastSeen(catalog.Builds[0]));
    }

    [Fact]
    public void HidesGuidesWrittenBeforeThePatch()
    {
        var catalog = BuildCatalog.Parse(Json());

        Assert.Equal(["t"], catalog.CurrentGuides(catalog.Builds[0]).Select(guide => guide.Title));
    }

    [Fact]
    public void StopsRecommendingWhenNoGuideIsNewerThanThePatch()
    {
        var catalog = BuildCatalog.Parse(Json(released: "2026-12-21"));

        Assert.Empty(catalog.CurrentBuilds);
        Assert.Single(catalog.Builds);
    }

    [Fact]
    public void WarnsWhenTheListWasNotCheckedForTwoWeeks()
    {
        var catalog = BuildCatalog.Parse(Json());

        Assert.False(catalog.IsStale(new DateOnly(2027, 1, 6)));
        Assert.True(catalog.IsStale(new DateOnly(2027, 1, 7)));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(10, 0)]
    [InlineData(11, 1)]
    [InlineData(100, 1)]
    public void PicksTheStageForTheLevel(int level, int expected) =>
        Assert.Equal(expected, BuildCatalog.Parse(Json()).Builds[0].StageIndexFor(level));

    [Fact]
    public void RejectsBrokenLists()
    {
        Assert.Throws<InvalidDataException>(() => BuildCatalog.Parse("{"));
        Assert.Throws<InvalidDataException>(() => BuildCatalog.Parse("{}"));
        Assert.Throws<InvalidDataException>(() => BuildCatalog.Parse(Json(url: "file:///c:/windows/notepad.exe")));
        Assert.Throws<InvalidDataException>(() => BuildCatalog.Parse(Json(secondFrom: 13)));
        Assert.Throws<InvalidDataException>(() => BuildCatalog.Parse(Json().Replace("\"gear\":[]", "\"other\":[]")));
    }

    [Fact]
    public async Task DownloadsNewerListAndKeepsItForNextStart()
    {
        var handler = new FakeHandler().On(HttpMethod.Get, "data/builds.json", Json());
        using (var client = new BuildCatalogClient("test", cacheRoot, handler))
        {
            Assert.True(await client.RefreshAsync());
            Assert.Equal(100, client.Current.Revision);
            Assert.True(await client.RefreshAsync());
            Assert.Single(handler.Requests);
        }

        using var next = new BuildCatalogClient("test", cacheRoot, new FakeHandler());
        Assert.Equal(100, next.Current.Revision);
    }

    [Fact]
    public async Task KeepsCurrentListWhenDownloadFailsOrIsOlder()
    {
        var bundled = BuildCatalogClient.Bundled().Revision;
        using var failing = new BuildCatalogClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "builds.json", "no", HttpStatusCode.InternalServerError));
        Assert.False(await failing.RefreshAsync());
        Assert.Equal(bundled, failing.Current.Revision);

        using var absent = new BuildCatalogClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "builds.json", "no", HttpStatusCode.NotFound));
        Assert.True(await absent.RefreshAsync());
        Assert.Equal(bundled, absent.Current.Revision);

        using var broken = new BuildCatalogClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "builds.json", "{\"revision\":999}"));
        Assert.False(await broken.RefreshAsync());
        Assert.Equal(bundled, broken.Current.Revision);

        using var older = new BuildCatalogClient("test", cacheRoot, new FakeHandler().On(HttpMethod.Get, "builds.json", Json(revision: 0)));
        Assert.True(await older.RefreshAsync());
        Assert.Equal(bundled, older.Current.Revision);
    }

    [Fact]
    public async Task PlansPriceSearchForGuideItems()
    {
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean: true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean: true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean: true));
        using var api = new TradeApiClient(ServerInfo.For(GameServer.Kakao), "test", handler);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));
        Task<PriceCheckPlan?> Plan(BuildPrice price, int? level = null) => service.PlanForAsync(price, level, new PriceCheckOptions("Standard"));

        var unique = await Plan(new BuildPrice("헤드헌터", new BuildItem("헤드헌터", "Headhunter")));
        Assert.Equal(("헤드헌터", "unique", ItemRarity.Unique), (unique!.Name, unique.RarityOption, unique.Item.Rarity));
        Assert.False(unique.UseWearLevel);
        Assert.Empty(unique.Stats);

        // 정해 둔 옵션이 붙은 고유 아이템만 찾는다.
        var special = await Plan(new BuildPrice("헤드헌터", new BuildItem("헤드헌터", "Headhunter"), Stats: [new BuildPriceStat("생명력", ["explicit.stat_3299347043"], 40)]));
        Assert.Equal(("헤드헌터", "unique"), (special!.Name, special.RarityOption));
        Assert.Equal(("explicit.stat_3299347043", 40d, true), (special.Stats.Single().Match.Stat.Id, special.Stats.Single().Min!.Value, special.Stats.Single().Enabled));
        var query = TradeQueryBuilder.BuildSearch(special)["query"]!;
        Assert.Contains("explicit.stat_3299347043", query["stats"]!.ToJsonString());

        // 숫자가 작을수록 좋은 옵션은 위쪽 한계로 찾는다.
        var fewer = await Plan(new BuildPrice("헤드헌터", new BuildItem("헤드헌터", "Headhunter"), Stats: [new BuildPriceStat("필요한 적의 수 4마리 감소", ["explicit.stat_2267564181"], Max: -4)]));
        var limit = TradeQueryBuilder.BuildSearch(fewer!)["query"]!["stats"]![0]!["filters"]![0]!["value"]!;
        Assert.Equal((null, -4d), (limit["min"], limit["max"]!.GetValue<double>()));

        var currency = await Plan(new BuildPrice("신성한 오브", new BuildItem("신성한 오브", "Divine Orb")));
        Assert.Equal(PriceCheckMode.Exchange, currency!.Mode);

        // 베이스 이름만 아는 것은 고유 아이템을 빼고 찾는다.
        var plain = await Plan(new BuildPrice("루비 반지", new BuildItem("루비 반지", "Ruby Ring")));
        Assert.Equal(("루비 반지", true, "nonunique"), (plain!.BaseType, plain.UseBaseType, plain.RarityOption));
        Assert.Null(plain.WearLevelText);

        Assert.Null(await Plan(new BuildPrice("없는 아이템", new BuildItem("없는 아이템", "Nothing"))));
    }

    [Fact]
    public async Task PlansPriceSearchBySlotStatsAndWearLevel()
    {
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean: true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean: true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean: true));
        using var api = new TradeApiClient(ServerInfo.For(GameServer.Kakao), "test", handler);
        var service = new PriceCheckService(api, new TradeDataStore(api, cacheRoot));
        var price = new BuildPrice("장화 (위 옵션)", null, "armour.boots",
        [
            new BuildPriceStat("이동 속도", ["explicit.stat_2250533757"], 20),
            new BuildPriceStat("저항", ["explicit.stat_3372524247", "explicit.stat_4220027924"], 15),
            new BuildPriceStat("생명력", ["explicit.stat_3299347043"], 40, Off: true),
        ], MinLevel: 20);

        var plan = await service.PlanForAsync(price, 32, new PriceCheckOptions("Standard"));
        Assert.Equal("레벨 20~32", plan!.WearLevelText);
        Assert.Equal("장화", plan.Item.TypeLine);

        using var query = System.Text.Json.JsonDocument.Parse(TradeQueryBuilder.BuildSearch(plan).ToJsonString());
        var root = query.RootElement.GetProperty("query");
        var filters = root.GetProperty("filters");
        Assert.Equal("armour.boots", filters.GetProperty("type_filters").GetProperty("filters").GetProperty("category").GetProperty("option").GetString());
        var level = filters.GetProperty("req_filters").GetProperty("filters").GetProperty("lvl");
        Assert.Equal((20, 32), (level.GetProperty("min").GetInt32(), level.GetProperty("max").GetInt32()));

        // 여러 옵션 가운데 하나만 있으면 되는 조건은 따로 묶고, 꺼 둔 옵션은 보내지 않는다.
        var stats = root.GetProperty("stats").EnumerateArray().ToList();
        Assert.Equal(["and", "count"], stats.Select(group => group.GetProperty("type").GetString()));
        Assert.Equal("explicit.stat_2250533757", Assert.Single(stats[0].GetProperty("filters").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(2, stats[1].GetProperty("filters").GetArrayLength());
        Assert.Equal(1, stats[1].GetProperty("value").GetProperty("min").GetInt32());

        plan.UseWearLevel = false;
        Assert.DoesNotContain("req_filters", TradeQueryBuilder.BuildSearch(plan).ToJsonString());
    }

    [Theory]
    [InlineData(20, 20)]
    [InlineData(5, 19)]
    [InlineData(90, 30)]
    public void WearLevelStaysInsideTheStage(int level, int expected)
    {
        var stage = BuildCatalog.Parse(Json(revision: 1)).Builds[0].Stages[0] with { From = 16, To = 30 };
        var stat = new BuildPriceStat("이동 속도", ["explicit.stat_2250533757"]);

        Assert.Equal(expected, new BuildPrice("장화", null, "armour.boots", [stat], MinLevel: 19).MaxLevelFor(level, stage));
        Assert.Null(new BuildPrice("루비 호신부", new BuildItem("루비 호신부", "Ruby Charm")).MaxLevelFor(level, stage));
    }
}
