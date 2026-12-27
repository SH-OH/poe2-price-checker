namespace Poe2PriceChecker.Core.Parsing;

/// <summary>
/// 게임 클라이언트가 아이템을 복사할 때 쓰는 고정 문구. 언어마다 다르다.
/// 한국어 문구는 카카오 서버 클라이언트 기준이다.
/// </summary>
public sealed class ClientStrings
{
    public required GameLanguage Language { get; init; }
    public required string ItemClassPrefix { get; init; }
    public required string RarityPrefix { get; init; }
    public required string ItemLevelPrefix { get; init; }
    public required string QualityPrefix { get; init; }
    public required string LevelPrefix { get; init; }
    public required string Corrupted { get; init; }
    public required string Unidentified { get; init; }
    public required string SuperiorPrefix { get; init; }

    /// <summary>
    /// 베이스 이름 앞에 붙는 말. 퀄리티가 있거나(연마한), 홈이나 퀄리티가 원래 한도를 넘는(특출난) 장비다.
    /// "연마한 단검"처럼 이 말로 시작하는 베이스도 있으므로, 거래소에 없는 이름일 때만 뗀다.
    /// </summary>
    public required IReadOnlyList<string> BasePrefixes { get; init; }
    public required IReadOnlyDictionary<string, ItemRarity> Rarities { get; init; }

    /// <summary>"감소/reduced" 옵션을 "증가/increased" 옵션의 음수 값으로 바꿔 찾기 위한 쌍.</summary>
    public required IReadOnlyList<(string Negative, string Positive)> NegationPairs { get; init; }

    /// <summary>고급 복사(Ctrl+Alt+C)의 { ... } 머리줄에 나오는 옵션 종류 문구.</summary>
    public required IReadOnlyList<(string Marker, ModKind Kind)> AdvancedHeaderKinds { get; init; }

    /// <summary>고급 복사에서 옵션 줄 끝에 붙는 설명. 검색 전에 지운다.</summary>
    public required IReadOnlyList<string> RemovableSuffixes { get; init; }

    public static ClientStrings English { get; } = new()
    {
        Language = GameLanguage.English,
        ItemClassPrefix = "Item Class:",
        RarityPrefix = "Rarity:",
        ItemLevelPrefix = "Item Level:",
        QualityPrefix = "Quality:",
        LevelPrefix = "Level:",
        Corrupted = "Corrupted",
        Unidentified = "Unidentified",
        SuperiorPrefix = "Superior ",
        BasePrefixes = ["Superior ", "Exceptional "],
        Rarities = new Dictionary<string, ItemRarity>(StringComparer.OrdinalIgnoreCase)
        {
            ["Normal"] = ItemRarity.Normal,
            ["Magic"] = ItemRarity.Magic,
            ["Rare"] = ItemRarity.Rare,
            ["Unique"] = ItemRarity.Unique,
            ["Currency"] = ItemRarity.Currency,
            ["Gem"] = ItemRarity.Gem,
            ["Divination Card"] = ItemRarity.DivinationCard,
        },
        NegationPairs = [(" reduced ", " increased "), (" less ", " more ")],
        AdvancedHeaderKinds =
        [
            ("Implicit Modifier", ModKind.Implicit),
            ("Crafted", ModKind.Crafted),
            ("Fractured", ModKind.Fractured),
            ("Desecrated", ModKind.Desecrated),
            ("Enhancement", ModKind.Enchant),
        ],
        RemovableSuffixes = [" — Unscalable Value"],
    };

    public static ClientStrings Korean { get; } = new()
    {
        Language = GameLanguage.Korean,
        ItemClassPrefix = "아이템 종류:",
        RarityPrefix = "아이템 희귀도:",
        ItemLevelPrefix = "아이템 레벨:",
        QualityPrefix = "퀄리티:",
        LevelPrefix = "레벨:",
        Corrupted = "타락",
        Unidentified = "미확인",
        SuperiorPrefix = "상급 ",
        BasePrefixes = ["연마한 ", "특출난 "],
        Rarities = new Dictionary<string, ItemRarity>
        {
            ["일반"] = ItemRarity.Normal,
            ["마법"] = ItemRarity.Magic,
            ["희귀"] = ItemRarity.Rare,
            ["고유"] = ItemRarity.Unique,
            ["화폐"] = ItemRarity.Currency,
            ["젬"] = ItemRarity.Gem,
            ["점술 카드"] = ItemRarity.DivinationCard,
        },
        NegationPairs = [("감소", "증가")],
        AdvancedHeaderKinds =
        [
            ("고정 속성", ModKind.Implicit),
            ("제작된", ModKind.Crafted),
            ("분열된", ModKind.Fractured),
            ("훼손된", ModKind.Desecrated),
            ("향상", ModKind.Enchant),
        ],
        RemovableSuffixes = [" — 변경이 불가능한 값"],
    };

    public static IReadOnlyList<ClientStrings> All { get; } = [Korean, English];

    /// <summary>복사된 텍스트의 첫 줄로 언어를 알아낸다.</summary>
    public static ClientStrings? Detect(string firstLine)
    {
        foreach (var strings in All)
        {
            if (firstLine.StartsWith(strings.ItemClassPrefix, StringComparison.Ordinal)
                || firstLine.StartsWith(strings.RarityPrefix, StringComparison.Ordinal))
            {
                return strings;
            }
        }

        return null;
    }

    public ItemRarity ParseRarity(string value) =>
        Rarities.TryGetValue(value.Trim(), out var rarity) ? rarity : ItemRarity.Unknown;
}
