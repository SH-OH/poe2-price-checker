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
        foreach (var className in new[] { "레인저", "위치", "머서너리" })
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
    public void KeepsGuidesForAnUpdateWithoutThem()
    {
        var file = Path.Combine(cacheRoot, "builds.json");
        // 가이드가 없는 실행 파일은 남기지 않는다.
        BuildCatalogClient.Keep("""{"revision":999,"patch":{"version":"1","released":"2026-12-17"},"checkedOn":"2026-12-23","basics":[],"quests":[],"trials":[],"endgame":[],"builds":[]}""", cacheRoot, _ => { });
        Assert.False(File.Exists(file));

        BuildCatalogClient.Keep(Json(revision: 100), cacheRoot, _ => { });
        using (var client = new BuildCatalogClient("test", cacheRoot, new FakeHandler()))
        {
            Assert.Equal(100, client.Current.Revision);
        }

        // 더 새 목록은 덮어쓰지 않고, 같은 판이면 새로 받은 실행 파일의 것으로 바꾼다.
        BuildCatalogClient.Keep(Json(revision: 99), cacheRoot, _ => { });
        Assert.Contains("\"revision\":100", File.ReadAllText(file));
        BuildCatalogClient.Keep(Json(revision: 100, supports: "\"원소 병기 II\""), cacheRoot, _ => { });
        Assert.Contains("원소 병기 II", File.ReadAllText(file));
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
    public async Task PlansUniqueSearchByName()
    {
        var handler = new FakeHandler()
            .On(HttpMethod.Get, "data/stats", TestData.StatsJson(korean: true))
            .On(HttpMethod.Get, "data/items", TestData.ItemsJson(korean: true))
            .On(HttpMethod.Get, "data/static", TestData.StaticJson(korean: true));
        using var api = new TradeApiClient(ServerInfo.For(GameServer.Kakao), "test", handler);
        var store = new TradeDataStore(api, cacheRoot);
        var known = (await store.GetCatalogAsync()).UniqueNames.First();
        var service = new PriceCheckService(api, store);

        var plan = await service.PlanUniqueAsync(known, new PriceCheckOptions("Standard"));

        Assert.NotNull(plan);
        Assert.Equal(known, plan.Name);
        Assert.Equal("unique", plan.RarityOption);
        Assert.Equal(ItemRarity.Unique, plan.Item.Rarity);
        Assert.Null(await service.PlanUniqueAsync("없는 아이템", new PriceCheckOptions("Standard")));
    }
}
