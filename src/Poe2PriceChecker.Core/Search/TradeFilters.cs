using System.Globalization;
using System.Text.Json.Nodes;

namespace Poe2PriceChecker.Core.Search;

public enum TradeFilterKind
{
    /// <summary>최소와 최대를 적는 수치.</summary>
    Range,

    /// <summary>정해진 값 중에서 고르기.</summary>
    Option,

    /// <summary>글자를 적는 칸.</summary>
    Text,
}

/// <summary>고를 수 있는 값 하나. Id가 null이면 조건을 걸지 않는 기본값이다.</summary>
public sealed record TradeFilterOption(string? Id, string Label);

/// <summary>거래소 검색 필터 하나.</summary>
/// <param name="Group">거래소 요청에서 이 필터가 들어가는 묶음. 예: equipment_filters.</param>
/// <param name="AppliesTo">뜻이 있는 아이템 분류의 앞부분. 예: weapon은 weapon.bow도 포함한다. 비어 있으면 모든 아이템.</param>
public sealed record TradeFilter(string Group, string Id, string Label, TradeFilterKind Kind, params string[] AppliesTo)
{
    /// <summary>고를 값. Range에 있으면 수치와 함께 고르는 단위(가격의 화폐)다.</summary>
    public IReadOnlyList<TradeFilterOption> Options { get; init; } = [];

    public string? Help { get; init; }

    /// <summary>거래소가 이 수치로도 정렬해 주고, 매물에서 그 값을 읽을 수 있는지.</summary>
    public bool CanSort { get; init; }

    /// <summary>낮을수록 좋은 수치인지. 정렬을 처음 눌렀을 때의 방향을 정한다.</summary>
    public bool LowerIsBetter { get; init; }

    /// <param name="category">아이템 분류. 모르면 null이고, 그때는 모든 필터를 쓸 수 있다.</param>
    public bool Applies(string? category) =>
        category is null || AppliesTo.Length == 0 || AppliesTo.Any(area => Within(category, area) || Within(area, category));

    private static bool Within(string category, string area) =>
        category.StartsWith(area, StringComparison.Ordinal) && (category.Length == area.Length || category[area.Length] == '.');
}

/// <summary>화면에 한 묶음으로 보여 주는 필터들.</summary>
public sealed record TradeFilterSection(string Label, IReadOnlyList<TradeFilter> Filters);

/// <summary>필터에 적은 값.</summary>
public sealed record TradeFilterValue(TradeFilter Filter)
{
    public double? Min { get; init; }
    public double? Max { get; init; }
    public string? Option { get; init; }
    public string? Text { get; init; }

    public bool IsEmpty => Min is null && Max is null && Option is null && string.IsNullOrWhiteSpace(Text);

    /// <summary>접어 둔 필터를 한 줄로 알려 주는 글. 예: "초당 물리 피해 300 이상".</summary>
    public string Summary
    {
        get
        {
            var option = Option is null ? null : Filter.Options.FirstOrDefault(entry => entry.Id == Option)?.Label ?? Option;
            if (option is not null && option.StartsWith(Filter.Label, StringComparison.Ordinal))
            {
                // "타락 타락만"처럼 이름이 겹치지 않게 한다.
                return option;
            }

            var range = RangeText(Min, Max);
            return string.Join(" ", new[] { Filter.Label, Text?.Trim(), range, option is null || range is null ? option : $"({option})" }.Where(part => !string.IsNullOrEmpty(part)));
        }
    }

    /// <summary>예: "80~100", "80 이상". 둘 다 없으면 null.</summary>
    internal static string? RangeText(double? min, double? max) => (min, max) switch
    {
        ({ } low, { } high) => $"{Number(low)}~{Number(high)}",
        ({ } low, null) => $"{Number(low)} 이상",
        (null, { } high) => $"{Number(high)} 이하",
        _ => null,
    };

    internal JsonObject ToJson()
    {
        var value = new JsonObject();
        if (Min is { } min)
        {
            value["min"] = min;
        }

        if (Max is { } max)
        {
            value["max"] = max;
        }

        if (Option is not null)
        {
            value["option"] = Option;
        }

        if (!string.IsNullOrWhiteSpace(Text))
        {
            value["input"] = Text.Trim();
        }

        return value;
    }

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>
/// 웹 거래소의 검색 필터(data/filters, 2026-12-26 확인). 희귀도, 아이템 레벨, 젬 레벨은 창 위쪽에 따로 있어서 여기에는 없다.
/// </summary>
public static class TradeFilters
{
    private const string Type = "type_filters";
    private const string Equipment = "equipment_filters";
    private const string Requirement = "req_filters";
    private const string Map = "map_filters";
    private const string Misc = "misc_filters";
    private const string Trade = "trade_filters";

    private static readonly string[] Gear = ["accessory", "armour", "weapon", "jewel", "flask", "sanctum", "map"];
    private static readonly string[] Wearable = ["accessory", "armour", "weapon", "flask", "gem"];
    private static readonly string[] Keys = ["map.logbook", "map.barya", "map.ultimatum", "map.breachstone", "map.bosskey", "map.fragment"];

    private static readonly TradeFilterOption[] YesNo = [new(null, "모두"), new("true", "예"), new("false", "아니요")];

    private const string DefenceHelp = "최대 퀄리티일 때의 값으로 찾습니다.";

    // 2027-01-02 카카오 거래소에서 2 이상으로 찾으면 룬 두 개가 박힌 갑옷도 나왔다.
    private const string SocketHelp = "웹 거래소의 '증강 가능한 홈'입니다. 빈 소켓과, 룬이 박혀 있어도 바꿔 끼울 수 있는 소켓을 함께 셉니다.\n거래소에는 빈 소켓만 세는 필터가 없습니다.";

    public static TradeFilter Price { get; } = new(Trade, "price", "가격", TradeFilterKind.Range)
    {
        Options =
        [
            new(null, "엑잘티드로 환산"),
            new("exalted_divine", "엑잘티드 또는 신성한 오브"),
            new("exalted", "엑잘티드 오브"),
            new("divine", "신성한 오브"),
            new("chaos", "카오스 오브"),
            new("annul", "소멸의 오브"),
            new("vaal", "바알 오브"),
            new("regal", "제왕의 오브"),
            new("alch", "연금술의 오브"),
            new("aug", "확장의 오브"),
            new("transmute", "진화의 오브"),
            new("mirror", "칼란드라의 거울"),
        ],
        Help = "'엑잘티드로 환산'은 어떤 화폐로 올린 매물이든 엑잘티드 값으로 바꿔 비교합니다. 화폐를 고르면 그 화폐로 올린 매물만 찾습니다.",
    };

    /// <summary>
    /// 창 위쪽의 "타락"과 같은 조건. 필터를 펴고 찾는 사람도 볼 수 있게 두 곳에 두고, 창이 둘을 늘 같은 값으로 맞춘다.
    /// 검색에는 <see cref="ItemSearchQuery.Corrupted"/>로 넣고 <see cref="ItemSearchQuery.Filters"/>에는 넣지 않는다.
    /// </summary>
    public static TradeFilter Corrupted { get; } = new(Misc, "corrupted", "타락", TradeFilterKind.Option, [.. Gear, "gem"])
    {
        Options = [new(null, "모두"), new("false", "타락 안 됨"), new("true", "타락만")],
        Help = "위쪽의 '타락'과 같은 조건입니다. 어느 쪽에서 골라도 됩니다.",
    };

    public static IReadOnlyList<TradeFilterSection> Sections { get; } =
    [
        new("가격과 판매자",
        [
            Price,
            Range(Trade, "fee", "골드 수수료", "즉시 구입할 때 드는 골드입니다."),
            new(Trade, "indexed", "올린 때", TradeFilterKind.Option)
            {
                Options =
                [
                    new(null, "언제든"), new("1hour", "1시간 안"), new("3hours", "3시간 안"), new("12hours", "12시간 안"), new("1day", "1일 안"),
                    new("3days", "3일 안"), new("1week", "1주일 안"), new("2weeks", "2주일 안"), new("1month", "1달 안"), new("2months", "2달 안"),
                ],
            },
            new(Trade, "sale_type", "판매 형식", TradeFilterKind.Option)
            {
                Options = [new(null, "가격이 정해진 것"), new("priced_with_info", "참고 가격"), new("unpriced", "가격 없음"), new("any", "모두")],
                Help = "'참고 가격'과 '가격 없음'은 판매자에게 값을 물어봐야 합니다.",
            },
            new(Trade, "collapse", "판매자마다 하나만", TradeFilterKind.Option)
            {
                Options = [new(null, "아니요"), new("true", "예")],
                Help = "한 판매자가 여러 개를 올렸으면 하나만 보여 줍니다.",
            },
            new(Trade, "account", "판매자 계정", TradeFilterKind.Text) { Help = "계정 이름을 #번호까지 적습니다. 예: 이름#1234" },
        ]),
        new("장비 수치",
        [
            Number(Equipment, "dps", "초당 피해", null, "weapon"),
            Number(Equipment, "pdps", "초당 물리 피해", null, "weapon"),
            Number(Equipment, "edps", "초당 원소 피해", null, "weapon"),
            Number(Equipment, "damage", "피해", null, "weapon"),
            Number(Equipment, "aps", "초당 공격 횟수", null, "weapon"),
            Number(Equipment, "crit", "치명타 확률", null, "weapon"),
            Number(Equipment, "reload_time", "재장전 시간", null, "weapon.crossbow") with { LowerIsBetter = true },
            Number(Equipment, "ar", "방어도", DefenceHelp, "armour"),
            Number(Equipment, "ev", "회피", DefenceHelp, "armour"),
            Number(Equipment, "es", "에너지 보호막", DefenceHelp, "armour"),
            Number(Equipment, "ward", "룬 수호", DefenceHelp, "armour"),
            Number(Equipment, "block", "막기 확률", null, "armour.shield", "armour.towershield", "armour.crestshield", "armour.targe", "armour.buckler"),
            Number(Equipment, "spirit", "정신력", DefenceHelp, "armour", "weapon"),
            // 바꿔 끼울 수 없는 증강물이 어느 것인지 매물에 적혀 있지 않아서 이 수치로는 정렬하지 못한다.
            Range(Equipment, "rune_sockets", "빈 소켓(교체 가능 포함)", SocketHelp, "armour", "weapon"),
            Number(Equipment, "total_augment_sockets", "소켓(홈) 총 개수", "바꿔 끼울 수 없는 증강물이 든 소켓까지 셉니다.", "armour", "weapon"),
            Number(Misc, "gem_sockets", "젬 홈", null, "gem"),
            Number(Type, "quality", "퀄리티", null, "armour", "weapon", "flask", "gem", "accessory", "jewel", "map"),
        ]),
        new("착용 요구치",
        [
            Range(Requirement, "lvl", "레벨", "내 레벨을 최대 칸에 적으면 지금 찰 수 있는 것만 나옵니다.", Wearable),
            Range(Requirement, "str", "힘", null, Wearable),
            Range(Requirement, "dex", "민첩", null, Wearable),
            Range(Requirement, "int", "지능", null, Wearable),
        ]),
        new("엔드게임",
        [
            Range(Map, "map_tier", "경로석 등급", null, "map.waystone"),
            Range(Map, "map_revives", "부활 횟수", null, "map.waystone"),
            Range(Map, "map_iir", "아이템 희귀도 증가", null, "map.waystone"),
            Range(Map, "map_packsize", "무리 규모", null, "map.waystone"),
            Range(Map, "map_rare_monsters", "몬스터 희귀도", null, "map.waystone"),
            Range(Map, "map_magic_monsters", "몬스터 효율", null, "map.waystone"),
            Range(Map, "map_bonus", "경로석 출현 확률", null, "map.waystone"),
            Range(Misc, "area_level", "지역 레벨", null, Keys),
            Range(Misc, "sanctum_gold", "바리야 신성한 물", null, "map.barya"),
            new(Map, "ultimatum_hint", "결전 시련 힌트", TradeFilterKind.Option, "map.ultimatum")
            {
                Options = [new(null, "모두"), new("Victorious", "승리"), new("Cowardly", "겁쟁이"), new("Deadly", "치명적")],
            },
        ]),
        new("아이템 상태",
        [
            Corrupted,
            Toggle("twice_corrupted", "두 번 타락"),
            Toggle("identified", "식별됨"),
            Range(Misc, "unidentified_tier", "미확인 등급", null, "accessory", "armour", "weapon"),
            Toggle("fractured_item", "분열됨"),
            Toggle("desecrated", "훼손됨"),
            Toggle("veiled", "드러나지 않은 옵션"),
            Toggle("crafted", "제작됨"),
            Toggle("sanctified", "축성됨"),
            Toggle("mutated", "함양된 바알 고유"),
            Toggle("foreseeing", "예견"),
            Toggle("mirrored", "복제됨"),
            Range(Misc, "stack_size", "묶음 개수", null, "currency", "map.fragment"),
        ]),
    ];

    public static IEnumerable<TradeFilter> All => Sections.SelectMany(section => section.Filters);

    public static TradeFilter Get(string id) => All.Single(filter => filter.Id == id);

    private static TradeFilter Range(string group, string id, string label, string? help, params string[] appliesTo) =>
        new(group, id, label, TradeFilterKind.Range, appliesTo) { Help = help };

    private static TradeFilter Number(string group, string id, string label, string? help, params string[] appliesTo) =>
        Range(group, id, label, help, appliesTo) with { CanSort = true };

    private static TradeFilter Toggle(string id, string label) => new(Misc, id, label, TradeFilterKind.Option, Gear) { Options = YesNo };
}
