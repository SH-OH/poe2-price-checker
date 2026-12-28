using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>거래소 검색의 최근 검색.</summary>
public sealed class SearchHistoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
    private static readonly SearchTarget Gloves = new(SearchTargetKind.ItemKind, "장갑", "종류 전체", "armour.gloves");
    private static readonly StatDefinition Life = new("explicit.stat_1", "explicit", "생명력 최대치 +#");
    private static readonly StatDefinition Spell = new("explicit.stat_2", "explicit", "주문 피해 #% 증폭") { SameIds = ["explicit.stat_3"] };
    private readonly string folder = Path.Combine(Path.GetTempPath(), "poe2pc-tests-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(folder, "recent-searches.json");

    private static ItemSearchQuery Full => new(Gloves)
    {
        Method = BuyMethod.Instant,
        Sort = SearchSort.Newest,
        StatSorts = [new StatSort(Spell, Descending: false), StatSort.By(TradeFilters.All.Single(filter => filter.Id == "es"))],
        SortsFrontOnly = true,
        Rarity = "rare",
        Corrupted = false,
        MinLevel = 80,
        StatGroups =
        [
            new StatGroup(StatGroupKind.And, [new StatCondition(Life, 100), new StatCondition(Spell, 10, 20.5)]),
            new StatGroup(StatGroupKind.Count, [new StatCondition(Life, null)], 1),
        ],
        Filters =
        [
            new TradeFilterValue(TradeFilters.Price) { Max = 5, Option = "divine" },
            new TradeFilterValue(TradeFilters.All.Single(filter => filter.Id == "account")) { Text = "이름#1234" },
        ],
    };

    private static ItemSearchQuery Term(string text) => new(SearchTarget.ForTerm(text));

    private static RecentSearch At(ItemSearchQuery query, int minute = 0, GameServer server = GameServer.Kakao) => new(server, Now.AddMinutes(minute), query);

    [Fact]
    public void EveryConditionSurvivesARestart()
    {
        new SearchHistory(FilePath).Add(At(Full));

        var saved = Assert.Single(new SearchHistory(FilePath).For(GameServer.Kakao));

        Assert.Equal(Now, saved.At);
        Assert.Equal(Gloves, saved.Query.Target);
        Assert.True(ItemSearchService.IsSame(Full, saved.Query));
        Assert.Equal(Full.BuildSearch().ToJsonString(), saved.Query.BuildSearch().ToJsonString());
        Assert.Equal(QueryText.Conditions(Full), QueryText.Conditions(saved.Query));
        Assert.Same(TradeFilters.Price, saved.Query.Filters[0].Filter);
        Assert.Equal("주문 피해 #% 증폭", saved.Query.StatGroups[0].Stats[1].Stat?.Text);
    }

    [Fact]
    public void KeepsTheTenNewestPerServer()
    {
        var history = new SearchHistory(FilePath);
        history.Add(At(Term("해외"), server: GameServer.International));
        for (var i = 1; i <= 12; i++)
        {
            history.Add(At(Term($"검색 {i}"), i));
        }

        Assert.Equal(Enumerable.Range(3, 10).Reverse().Select(i => $"검색 {i}"), history.For(GameServer.Kakao).Select(entry => entry.Query.Target.Text));
        Assert.Equal("해외", Assert.Single(history.For(GameServer.International)).Query.Target.Text);
    }

    [Fact]
    public void SameSearchMovesToTheTopInsteadOfRepeating()
    {
        var history = new SearchHistory(FilePath);
        history.Add(At(Full));
        history.Add(At(Term("분노"), 1));
        history.Add(At(Full with { Sort = SearchSort.PriceDescending, Method = BuyMethod.All, StatSorts = [] }, 2));

        var entries = history.For(GameServer.Kakao);
        Assert.Equal(["장갑", "분노"], entries.Select(entry => entry.Query.Target.Text));
        Assert.Equal(SearchSort.PriceDescending, entries[0].Query.Sort);

        history.Add(At(Full with { MinLevel = 81 }, 3));
        Assert.Equal(3, history.For(GameServer.Kakao).Count);
    }

    [Fact]
    public void UnreadableLinesAreDroppedAlone()
    {
        var history = new SearchHistory(FilePath);
        history.Add(At(Term("분노")));
        history.Add(At(Full, 1));
        var text = File.ReadAllText(FilePath);
        File.WriteAllText(FilePath, text.Replace("\"Instant\"", "\"SomethingNew\"").Replace("[\n", "[\n  null, {},\n", StringComparison.Ordinal));
        Assert.Equal("분노", Assert.Single(new SearchHistory(FilePath).For(GameServer.Kakao)).Query.Target.Text);

        File.WriteAllText(FilePath, text.Replace("\"account\"", "\"gone\""));
        var kept = new SearchHistory(FilePath).For(GameServer.Kakao)[0];
        Assert.Equal("price", Assert.Single(kept.Query.Filters).Filter.Id);

        File.WriteAllText(FilePath, "망가진 파일");
        Assert.Empty(new SearchHistory(FilePath).For(GameServer.Kakao));
    }

    [Fact]
    public void ConditionsReadAsOneLine()
    {
        Assert.Equal(
            "즉시 구입만 · 희귀 · 타락 안 됨 · 아이템 레벨 80 이상 · 생명력 최대치 100 이상, 주문 피해 증폭 10~20.5 · 이 중 1개: 생명력 최대치"
            + " · 가격 5 이하 (신성한 오브) · 판매자 계정 이름#1234 · 정렬: 주문 피해 증폭 낮은 순 → 에너지 보호막 높은 순",
            QueryText.Conditions(Full));
        Assert.Equal(string.Empty, QueryText.Conditions(Term("분노")));
        Assert.Equal("장갑", QueryText.Title(new ItemSearchQuery(SearchTarget.Anything) { Category = "armour.gloves" }));
        Assert.Equal("분노 (장갑)", QueryText.Title(Term("분노") with { Category = "armour.gloves" }));
        Assert.Equal("모든 아이템", QueryText.Title(new ItemSearchQuery(SearchTarget.Anything)));
    }

    [Fact]
    public void FilterIdsAreUnique() => Assert.Equal(TradeFilters.All.Count(), TradeFilters.All.Select(filter => filter.Id).Distinct().Count());

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
