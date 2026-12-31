using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;
using Poe2PriceChecker.Core.Valuables;

namespace Poe2PriceChecker.Core.Pricing;

public enum PriceCheckMode
{
    /// <summary>일반 거래소 검색. 장비, 고유 아이템, 젬 등.</summary>
    Search,

    /// <summary>환전(일괄 거래) 검색. 화폐, 룬, 에센스처럼 쌓이는 아이템.</summary>
    Exchange,
}

/// <summary>검색에 넣을 옵션 하나. 화면에서 켜고 끄거나 최솟값을 바꿀 수 있다.</summary>
public sealed class StatFilter
{
    public required StatMatch Match { get; init; }

    /// <summary>비어 있지 않으면 Match의 옵션이나 이 옵션들 가운데 하나만 붙어 있어도 된다.</summary>
    public IReadOnlyList<StatDefinition> Others { get; init; } = [];

    public bool Enabled { get; set; }
    public double? Min { get; set; }

    /// <summary>프로그램이 처음에 정한 최솟값.</summary>
    internal double? StartMin { get; set; }

    /// <summary>사용자가 화면에서 직접 켰는지. 거래소가 조건을 다 받지 않을 때 먼저 남긴다.</summary>
    public bool Picked { get; set; }

    /// <summary>숫자가 작을수록 좋은 옵션에만 쓴다. 화면에서는 바꾸지 않는다.</summary>
    public double? Max { get; init; }

    public string Text => Match.Line.Text;
    public ModKind Kind => Match.Line.Kind;
}

/// <summary>옵션이 아니라 아이템의 수치(초당 물리 피해, 경로석 출현 확률, 젬 홈 등)로 찾는 조건 하나.</summary>
public sealed class ValueFilter
{
    public required TradeFilter Filter { get; init; }
    public bool Enabled { get; set; }
    public double? Min { get; set; }

    /// <summary>프로그램이 처음에 정한 최솟값.</summary>
    internal double? StartMin { get; set; }

    /// <summary>사용자가 화면에서 직접 켰는지.</summary>
    public bool Picked { get; set; }

    /// <summary>화면에서 이름 옆에 덧붙이는 설명. 없으면 null.</summary>
    public string? Note { get; init; }

    public string Text => new TradeFilterValue(Filter) { Min = Min }.Summary;
}

/// <summary>거래소에 보내지 않고 받은 매물에서 직접 가리는 조건. 거래소가 받는 조건 수를 아낄 때 쓴다.</summary>
[Flags]
public enum LocalChecks
{
    None = 0,
    OnePerSeller = 1,
    Corrupted = 2,
    Rarity = 4,
}

/// <summary>검색 상태값. 거래소 status 옵션과 같다.</summary>
public static class ListingStatus
{
    /// <summary>즉시 구매 가능한 매물.</summary>
    public const string Securable = "securable";

    /// <summary>판매자가 접속 중인 매물.</summary>
    public const string Online = "online";

    /// <summary>모든 매물.</summary>
    public const string Any = "any";
}

/// <summary>아이템 하나를 어떻게 검색할지 정한 계획. 화면에서 고친 뒤 다시 검색할 수 있다.</summary>
public sealed class PriceCheckPlan
{
    public required ParsedItem Item { get; init; }
    public required PriceCheckMode Mode { get; init; }
    public required string League { get; init; }

    public string? Name { get; init; }
    public string? BaseType { get; init; }
    public string? Category { get; init; }
    public string? RarityOption { get; init; }

    /// <summary>베이스 유형으로 좁혀 검색할지. 끄면 같은 종류(예: 반지) 전체에서 찾는다.</summary>
    public bool UseBaseType { get; set; } = true;

    /// <summary>검색할 아이템 레벨 최솟값. 모르면 null.</summary>
    public int? MinItemLevel { get; init; }

    /// <summary>아이템 레벨 최솟값으로 좁힐지.</summary>
    public bool UseItemLevel { get; set; }

    /// <summary>착용 레벨 범위. 둘 다 null이면 레벨로 좁힐 수 없는 검색이다.</summary>
    public int? MinWearLevel { get; init; }

    public int? MaxWearLevel { get; init; }

    /// <summary>"레벨 20~32"처럼 보여 줄 착용 레벨. 없으면 null.</summary>
    public string? WearLevelText => (MinWearLevel, MaxWearLevel) switch
    {
        (null, null) => null,
        ({ } from, { } to) => $"레벨 {from}~{to}",
        ({ } from, null) => $"레벨 {from} 이상",
        (null, { } to) => $"레벨 {to} 이하",
    };

    /// <summary>착용 레벨 범위로 좁힐지.</summary>
    public bool UseWearLevel { get; set; }

    /// <summary>룬 홈의 최솟값. 원래보다 홈이 많은(특출난) 장비일 때만 있다.</summary>
    public int? MinSockets { get; init; }

    /// <summary>홈이 이만큼 있는 매물만 찾을지.</summary>
    public bool UseSockets { get; set; }

    /// <summary>타락한 매물을 뺄지. 타락하면 더 고칠 수 없어 재료로 쓰는 장비는 값이 크게 다르다.</summary>
    public bool ExcludeCorrupted { get; set; }

    /// <summary>한 판매자의 매물을 하나로 칠지.</summary>
    public bool OnePerSeller { get; init; }

    /// <summary>거래소 대신 이 프로그램이 가리는 조건. PlanFitter가 정한다.</summary>
    public LocalChecks CheckedHere { get; internal set; }

    /// <summary>거래소가 조건을 다 받지 않아 프로그램이 끈 옵션.</summary>
    public List<StatFilter> LeftOut { get; } = [];

    /// <summary>같은 까닭으로 끈, 옵션이 아닌 조건. 예: "아이템 레벨 82 이상".</summary>
    public List<string> LeftOutConditions { get; } = [];

    /// <summary>"옵션 하나는 빠져도 찾기"를 켜면 거래소가 받지 않는지.</summary>
    public bool MissingBlocked { get; internal set; }

    /// <summary>놓치기 쉬운 비싼 아이템 목록에 있으면 그 조건.</summary>
    public ValuableMatch? Valuable { get; init; }

    /// <summary>
    /// 켠 옵션 가운데 하나는 없거나 최솟값보다 낮아도 되는지. 옵션이 많이 붙은 희귀 장비는 모두 맞추면 견줄 매물이 거의 없을 때 쓴다.
    /// 처음부터 켜지는 않는다. 가장 비싼 옵션이 빠진 싼 매물이 앞에 와서 값이 크게 낮아지기 때문이다
    /// (2026-12-27 카카오에서 재 보니 여섯 개 모두 낮아졌고, 많게는 수십 배였다).
    /// </summary>
    public bool AllowOneMissing { get; set; }

    /// <summary>AllowOneMissing을 쓸 수 있는 가장 적은 옵션 수. 이보다 적으면 하나만 빼도 다른 아이템이 된다.</summary>
    public const int MinStatsForMissing = 3;

    /// <summary>"옵션 하나는 빠져도 찾기"를 고를 수 있는 아이템인지.</summary>
    public bool OffersOneMissing => Item is { Rarity: ItemRarity.Rare, RawText.Length: > 0 } && Stats.Count(stat => stat.Others.Count == 0) >= MinStatsForMissing;

    /// <summary>모두 맞춘 매물이 이보다 적으면 하나를 빼고 다시 찾아 보라고 권한다.</summary>
    public const int FewListings = 5;

    /// <summary>모두 맞춰 찾은 매물이 너무 적어, 옵션 하나를 빼고 다시 찾아 볼 만한지.</summary>
    public bool CanLoosen(int total) =>
        total < FewListings && !AllowOneMissing && !MissingBlocked && Mode == PriceCheckMode.Search && Item is { Rarity: ItemRarity.Rare, RawText.Length: > 0 }
        && Stats.Count(stat => stat.Enabled && stat.Others.Count == 0) >= MinStatsForMissing;

    /// <summary>실제로 옵션 하나를 빼고 찾는지. 켠 옵션이 너무 적으면 모두 맞춘다.</summary>
    public bool SearchesWithOneMissing => AllowOneMissing && Stats.Count(stat => stat.Enabled && stat.Others.Count == 0) >= MinStatsForMissing;

    public string Status { get; set; } = ListingStatus.Securable;

    public List<StatFilter> Stats { get; init; } = [];

    /// <summary>아이템의 수치로 찾는 조건. 앞에 있을수록 값에 중요하다.</summary>
    public List<ValueFilter> Values { get; init; } = [];

    /// <summary>사용자가 검색 조건을 직접 고쳤는지. 그러면 프로그램이 조건을 바꿔 다시 찾지 않는다.</summary>
    public bool Edited { get; set; }

    /// <summary>고를 수 있는 체크와 그 처음 값. 게임에서 복사한 아이템에만 있다.</summary>
    public IReadOnlyDictionary<SearchCheck, bool> StartChecks { get; private set; } = new Dictionary<SearchCheck, bool>();

    /// <summary>막 세운 계획의 처음 값을 적어 둔다. 마지막 선택을 넣거나 조건을 줄이기 전에 부른다.</summary>
    internal void NoteStart()
    {
        Stats.ForEach(stat => stat.StartMin = stat.Min);
        Values.ForEach(value => value.StartMin = value.Min);
        if (Mode != PriceCheckMode.Search || Item.RawText.Length == 0)
        {
            return;
        }

        var start = new Dictionary<SearchCheck, bool>();
        if (OffersOneMissing)
        {
            start[SearchCheck.OneMissing] = AllowOneMissing;
        }

        // 종류를 모르는 아이템은 베이스까지 끄면 아무 아이템이나 나온다.
        if (BaseType is not null && Name is null && Category is not null)
        {
            start[SearchCheck.SameBase] = UseBaseType;
        }

        if (MinItemLevel is not null)
        {
            start[SearchCheck.ItemLevel] = UseItemLevel;
        }

        if (MinSockets is not null)
        {
            start[SearchCheck.Sockets] = UseSockets;
        }

        if (ExcludeCorrupted)
        {
            start[SearchCheck.NoCorrupted] = true;
        }

        StartChecks = start;
    }

    internal void Set(SearchCheck check, bool on)
    {
        switch (check)
        {
            case SearchCheck.OneMissing:
                AllowOneMissing = on;
                break;
            case SearchCheck.SameBase:
                UseBaseType = on;
                break;
            case SearchCheck.ItemLevel:
                UseItemLevel = on;
                break;
            case SearchCheck.Sockets:
                UseSockets = on;
                break;
            case SearchCheck.NoCorrupted:
                ExcludeCorrupted = on;
                break;
        }
    }

    /// <summary>
    /// 같은 아이템을 다시 볼 때, 아까 사용자가 고친 옵션 체크와 최솟값을 이어 쓴다. 고치지 않았으면 그대로 둔다.
    /// 프로그램이 거래소 조건 수에 맞추느라 끈 것은 사용자가 끈 것이 아니므로 켠 채로 두고 다시 맞춘다.
    /// </summary>
    internal void ReuseOptions(PriceCheckPlan earlier)
    {
        if (!earlier.Edited || !Stats.Select(stat => stat.Match.Stat.Id).SequenceEqual(earlier.Stats.Select(stat => stat.Match.Stat.Id))
            || !Values.Select(value => value.Filter.Id).SequenceEqual(earlier.Values.Select(value => value.Filter.Id)))
        {
            return;
        }

        Edited = true;
        foreach (var (mine, old) in Stats.Zip(earlier.Stats))
        {
            mine.Enabled = old.Enabled || earlier.LeftOut.Contains(old);
            mine.Picked = old.Picked;
            mine.Min = old.Min == old.StartMin ? mine.Min : old.Min;
        }

        foreach (var (mine, old) in Values.Zip(earlier.Values))
        {
            mine.Enabled = old.Enabled || earlier.LeftOutConditions.Contains(old.Text);
            mine.Picked = old.Picked;
            mine.Min = old.Min == old.StartMin ? mine.Min : old.Min;
        }
    }

    /// <summary>옵션으로 찾은 무기가 내 것보다 약해서, 초당 물리 피해로 바꿔 찾았는지.</summary>
    public bool SwitchedToDps { get; internal set; }

    /// <summary>켠 옵션을 검색 묶음으로 바꾼다. 거래소 검색 창으로 옮길 때도 같은 것을 써서 두 창이 같은 매물을 보여 준다.</summary>
    public IReadOnlyList<StatGroup> StatGroups()
    {
        var groups = new List<StatGroup>();
        var enabled = Stats.Where(stat => stat.Enabled).ToList();
        var single = Combine(enabled.Where(stat => stat.Others.Count == 0));
        if (single.Count > 0)
        {
            groups.Add(SearchesWithOneMissing
                ? new StatGroup(StatGroupKind.Count, single, single.Count - 1)
                : new StatGroup(StatGroupKind.And, single));
        }

        // 여러 옵션 가운데 하나만 있으면 되는 조건은 저마다 한 묶음이 된다.
        groups.AddRange(enabled.Where(stat => stat.Others.Count > 0)
            .Select(stat => new StatGroup(StatGroupKind.Count, [.. stat.Others.Prepend(stat.Match.Stat).Select(one => new StatCondition(one, stat.Min, stat.Max))], 1)));
        return groups;
    }

    /// <summary>
    /// 같은 옵션이 두 줄이면(예: 물리 피해 65%와 20%) 최솟값을 더해 조건 하나로 만든다. 거래소는 한 아이템의 같은 옵션을 더한 값(85%)으로
    /// 찾으므로 따로 넣으면 조건 수만 늘고, 큰 쪽의 최솟값만 뜻이 있다(2026-12-30 카카오 매물로 확인).
    /// </summary>
    private static List<StatCondition> Combine(IEnumerable<StatFilter> stats)
    {
        var result = new List<StatCondition>();
        foreach (var same in stats.GroupBy(stat => stat.Match.Stat.Id))
        {
            if (same.Count() == 1 || same.Any(stat => stat.Max is not null))
            {
                result.AddRange(same.Select(stat => new StatCondition(stat.Match.Stat, stat.Min, stat.Max)));
            }
            else
            {
                result.Add(new StatCondition(same.First().Match.Stat, same.All(stat => stat.Min is null) ? null : Math.Round(same.Sum(stat => stat.Min ?? 0), 2)));
            }
        }

        return result;
    }

    /// <summary>옵션 중 거래소 옵션과 맞추지 못한 줄. 화면에 참고로 보여 준다.</summary>
    public List<ItemModLine> UnmatchedMods { get; init; } = [];

    public ExchangeItem? ExchangeWant { get; init; }
    public List<string> ExchangeHave { get; init; } = [];
}
