using System.Text;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Search;

public enum SearchTargetKind
{
    /// <summary>고유 아이템. 이름으로 찾는다.</summary>
    Unique,

    /// <summary>베이스 유형. 예: 사파이어 반지, 스킬 젬 하나.</summary>
    BaseType,

    /// <summary>아이템 종류 전체. 예: 반지.</summary>
    ItemKind,

    /// <summary>화폐 거래소에서 개수로 사고파는 아이템. 예: 카오스 오브, 룬, 경로석.</summary>
    Exchange,

    /// <summary>목록에서 고르지 않고 적은 글 그대로 찾기.</summary>
    Term,

    /// <summary>이름 없이 필터만으로 찾기.</summary>
    Any,
}

/// <summary>검색할 대상 하나. 자동 완성 목록에서 고른다.</summary>
/// <param name="Text">화면에 보이는 이름.</param>
/// <param name="Detail">이름 옆에 작게 보이는 설명.</param>
/// <param name="Value">거래소에 보낼 값. 고유 이름, 베이스 유형, 분류 id, 화폐 id, 적은 글 중 하나.</param>
/// <param name="Group">베이스 유형의 큰 분류("gem", "weapon" 등). 고유 아이템도 갖는다. 다른 대상이면 null.</param>
/// <param name="AlsoInItemSearch">화폐류지만 상인 보관함(즉시 구입)에도 올라올 수 있어 아이템 검색도 함께 할지.</param>
public sealed record SearchTarget(SearchTargetKind Kind, string Text, string Detail, string Value, string? Group = null, bool AlsoInItemSearch = false)
{
    public bool IsGem => Group == "gem" || (Kind == SearchTargetKind.ItemKind && Value.StartsWith("gem", StringComparison.Ordinal));

    /// <summary>옵션(예: 생명력 최대치) 조건을 쓸 수 있는 대상인지.</summary>
    public bool HasMods => Kind switch
    {
        SearchTargetKind.Exchange => false,
        SearchTargetKind.BaseType => Group is not ("gem" or "currency"),
        SearchTargetKind.ItemKind => !Value.StartsWith("gem", StringComparison.Ordinal) && !Value.StartsWith("currency", StringComparison.Ordinal),
        _ => true,
    };

    public bool CanBeCorrupted => HasMods || IsGem;

    /// <summary>웹 거래소의 나머지 필터를 쓸 수 있는 대상인지. 화폐 거래소에는 그런 필터가 없다.</summary>
    public bool HasFilters => Kind != SearchTargetKind.Exchange;

    /// <summary>아이템 분류 id. 모르면 null.</summary>
    public string? Category => Kind == SearchTargetKind.ItemKind ? Value : Group;

    /// <summary>무엇인지 정해지지 않아서 아이템 종류를 따로 고를 수 있는 대상인지.</summary>
    public bool CanNarrowCategory => Kind is SearchTargetKind.Term or SearchTargetKind.Any;

    public static SearchTarget Anything { get; } = new(SearchTargetKind.Any, "모든 아이템", "이름 없이 필터로 찾기", string.Empty);

    /// <summary>희귀도를 고를 수 있는 대상인지. 고유 아이템은 이미 정해져 있다.</summary>
    public bool HasRarity => HasMods && Kind != SearchTargetKind.Unique;

    public static SearchTarget ForTerm(string text) =>
        new(SearchTargetKind.Term, text.Trim(), "이름에 이 글자가 들어간 아이템 모두", text.Trim());
}

/// <summary>
/// 적은 글로 검색 대상과 옵션을 찾는다. 띄어쓰기와 대소문자를 무시하고, 낱말을 나눠 적어도 찾는다.
/// 네트워크를 쓰지 않는다.
/// </summary>
public sealed class ItemSearchIndex
{
    /// <summary>
    /// 화폐 거래소에서 팔지만 상인 보관함(즉시 구입)에도 올라오는 종류. 겹쳐 쌓이는 화폐류는 상인 보관함에 매물이 없어서
    /// (2026-12-26 카카오 거래소에서 종류마다 한두 개씩 확인) 요청을 아끼려고 아이템 검색을 하지 않는다.
    /// </summary>
    private static readonly HashSet<string> ShopCategories = ["Waystones"];

    private readonly List<(SearchTarget Target, string[] Keys)> targets = [];
    private readonly List<(StatDefinition Stat, string Key)> stats = [];
    private readonly Dictionary<string, StatDefinition> statsById = new(StringComparer.Ordinal);

    /// <param name="englishNames">화폐 id별 영어 이름. 카카오 거래소 자료에는 영어 이름이 없어서 시세표에서 빌린다.</param>
    public ItemSearchIndex(TradeCatalog catalog, IReadOnlyDictionary<string, string>? englishNames = null)
    {
        foreach (var kind in ItemKinds.All)
        {
            Add(new SearchTarget(SearchTargetKind.ItemKind, kind.Korean, "종류 전체", kind.Id), kind.Korean, kind.English);
        }

        var exchangeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in catalog.ExchangeItems)
        {
            exchangeNames.Add(item.Text);
            var target = new SearchTarget(SearchTargetKind.Exchange, item.Text, "화폐 거래소", item.Id, AlsoInItemSearch: ShopCategories.Contains(item.Category) && catalog.BaseTypes.ContainsKey(item.Text));
            if (englishNames?.GetValueOrDefault(item.Id) is { } english)
            {
                Add(target, item.Text, english);
            }
            else
            {
                Add(target, item.Text);
            }
        }

        foreach (var unique in catalog.Uniques)
        {
            Add(new SearchTarget(SearchTargetKind.Unique, unique.Name, $"고유 · {unique.Type}", unique.Name, unique.Category), unique.Name, $"{unique.Name} {unique.Type}");
        }

        foreach (var (type, group) in catalog.BaseTypes)
        {
            if (!exchangeNames.Contains(type))
            {
                Add(new SearchTarget(SearchTargetKind.BaseType, type, ItemKinds.GroupLabel(group), type, group), type);
            }
        }

        foreach (var stat in catalog.SearchableStats)
        {
            if (StatCategoryLabel(stat.Category) is not null)
            {
                stats.Add((stat, Normalize(stat.Text)));
                statsById.TryAdd(stat.Id, stat);
                foreach (var id in stat.SameIds)
                {
                    statsById.TryAdd(id, stat);
                }
            }
        }
    }

    private void Add(SearchTarget target, params string[] names) =>
        targets.Add((target, names.Select(Normalize).ToArray()));

    /// <summary>적은 글에 맞는 대상을 잘 맞는 순서로 돌려준다.</summary>
    public IReadOnlyList<SearchTarget> Find(string text, int max = 12)
    {
        var whole = Normalize(text);
        if (whole.Length == 0)
        {
            return [];
        }

        var words = Words(text);
        return targets
            .Select((entry, order) => (entry.Target, order, Best: entry.Keys.Select(key => (Score: Score(key, whole, words), key.Length)).Min()))
            .Where(entry => entry.Best.Score < int.MaxValue)
            // 점수가 같으면 짧은 이름이 먼저다. 베이스 이름을 적으면 그 베이스가 고유 아이템보다 앞에 온다.
            .OrderBy(entry => entry.Best)
            .ThenBy(entry => entry.order)
            .Take(max)
            .Select(entry => entry.Target)
            .ToList();
    }

    /// <summary>
    /// 목록에서 고르지 않고 바로 검색했을 때 찾을 대상. 이름이 똑같은 것이 있으면 그것,
    /// 없으면 적은 글 그대로 찾는다.
    /// </summary>
    public SearchTarget Resolve(string text) =>
        Find(text, 1) is [var best] && targets.First(entry => ReferenceEquals(entry.Target, best)).Keys.Contains(Normalize(text))
            ? best
            : SearchTarget.ForTerm(text);

    /// <summary>적은 글에 맞는 옵션을 찾는다. 합계(유사) 옵션, 이름이 똑같은 옵션, 일반 옵션 순서로 앞에 온다.</summary>
    public IReadOnlyList<StatDefinition> FindStats(string text, int max = 30)
    {
        var whole = Normalize(text);
        if (whole.Length == 0)
        {
            return [];
        }

        var words = Words(text);
        return stats
            .Select((entry, order) => (entry.Stat, order, Score: Score(entry.Key, whole, words), entry.Key.Length))
            .Where(entry => entry.Score < int.MaxValue)
            // 이름이 똑같은 옵션은 "일반", "고정"처럼 분류가 달라도 붙여 둔다. 그래야 스크롤하지 않고 함께 고를 수 있다.
            .OrderBy(entry => entry.Stat.Category == "pseudo" ? 0 : entry.Score == 0 ? 1 : 2)
            .ThenBy(entry => CategoryRank(entry.Stat.Category))
            .ThenBy(entry => entry.Score)
            .ThenBy(entry => entry.Length)
            .ThenBy(entry => entry.order)
            .Take(max)
            .Select(entry => entry.Stat)
            .ToList();
    }

    /// <summary>거래소에 보내는 값으로 대상을 찾는다. 목록에 없으면 null.</summary>
    public SearchTarget? FindTarget(SearchTargetKind kind, string value) =>
        targets.Select(entry => entry.Target).FirstOrDefault(target => target.Kind == kind && target.Value == value);

    /// <summary>거래소 id로 옵션을 찾는다. 이름이 같은 옵션은 어느 id로 찾아도 같은 것이 나온다. 검색 조건으로 쓸 수 없는 옵션이면 null.</summary>
    public StatDefinition? FindStat(string id) => statsById.GetValueOrDefault(id);

    /// <summary>옵션 분류의 화면용 이름. 검색 조건으로 보여 주지 않는 분류면 null.</summary>
    public static string? StatCategoryLabel(string category) => category switch
    {
        "pseudo" => "합계",
        "explicit" => "일반",
        "implicit" => "고정",
        "enchant" => "인챈트",
        "rune" => "증강물",
        "desecrated" => "훼손",
        "fractured" => "분열",
        "crafted" => "제작",
        "sanctum" => "유물",
        "skill" => "스킬",
        _ => null,
    };

    private static int CategoryRank(string category) => category switch
    {
        "pseudo" => 0,
        "explicit" => 1,
        "implicit" => 2,
        _ => 3,
    };

    /// <summary>작을수록 잘 맞는다. 0 똑같음, 1 앞부분, 2 이어진 글자, 3 낱말이 모두 들어 있음.</summary>
    private static int Score(string key, string whole, string[] words)
    {
        if (key == whole)
        {
            return 0;
        }

        var at = key.IndexOf(whole, StringComparison.Ordinal);
        if (at >= 0)
        {
            return at == 0 ? 1 : 2;
        }

        return words.Length > 1 && words.All(word => key.Contains(word, StringComparison.Ordinal)) ? 3 : int.MaxValue;
    }

    private static string[] Words(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Normalize).Where(word => word.Length > 0).ToArray();

    private static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var letter in text)
        {
            // 옵션의 수치 자리와 기호는 사용자가 적지 않으므로 뺀다.
            if (!char.IsWhiteSpace(letter) && letter is not ('#' or '+' or '%' or '\'' or '’' or '-'))
            {
                builder.Append(char.ToLowerInvariant(letter));
            }
        }

        return builder.ToString();
    }
}
