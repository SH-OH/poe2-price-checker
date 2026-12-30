namespace Poe2PriceChecker.Core.Parsing;

public enum ItemRarity
{
    Unknown,
    Normal,
    Magic,
    Rare,
    Unique,
    Currency,
    Gem,
    DivinationCard,
}

/// <summary>옵션 줄의 종류. 거래소 옵션 분류(explicit, implicit 등)와 대응한다.</summary>
public enum ModKind
{
    Explicit,
    Implicit,
    Enchant,
    Rune,
    Crafted,
    Fractured,
    Desecrated,
}

/// <summary>아이템 텍스트의 옵션 한 줄.</summary>
/// <param name="Ranges">고급 복사(Ctrl+Alt+C)에 들어 있는 굴림 범위. 숫자마다 하나씩, 범위가 없는 숫자는 null. 보통 복사면 비어 있다.</param>
public sealed record ItemModLine(string Text, ModKind Kind, IReadOnlyList<RollRange?>? Ranges = null)
{
    /// <summary>범위를 하나라도 아는지.</summary>
    public bool HasRanges => Ranges is { } ranges && ranges.Any(range => range is not null);
}

/// <summary>옵션 숫자가 나올 수 있는 범위. 예: 생명력 +42(40-49)이면 40~49.</summary>
public sealed record RollRange(double Min, double Max);

/// <summary>클립보드에서 읽은 아이템 정보.</summary>
public sealed class ParsedItem
{
    public required GameLanguage Language { get; init; }
    public required string RawText { get; init; }

    /// <summary>아이템 종류 머리줄 값. 예: "Rings", "반지".</summary>
    public string? ItemClass { get; init; }

    public ItemRarity Rarity { get; init; }

    /// <summary>희귀/고유 아이템의 고유 이름. 일반, 마법 아이템은 없다.</summary>
    public string? Name { get; init; }

    /// <summary>이름 아래 줄. 희귀/고유는 베이스 유형, 마법 아이템은 접두·접미어가 붙은 전체 이름이다.</summary>
    public required string TypeLine { get; init; }

    public int? ItemLevel { get; init; }
    public int? Quality { get; init; }
    public int? GemLevel { get; init; }
    public int? StackSize { get; init; }

    /// <summary>장비의 룬을 박는 홈이나, 스킬 젬의 보조 젬을 끼우는 홈의 수. 홈 줄이 없으면 null.</summary>
    public int? Sockets { get; init; }

    /// <summary>"물리 피해: 41-76 (augmented)" 같은 속성 줄. 콜론 앞이 이름이고 뒤가 값이다.</summary>
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();
    public bool Corrupted { get; init; }
    public bool Unidentified { get; init; }

    public IReadOnlyList<ItemModLine> Mods { get; init; } = [];

    /// <summary>화면에 보여 줄 이름.</summary>
    public string DisplayName => string.IsNullOrEmpty(Name) ? TypeLine : $"{Name} {TypeLine}";
}

public sealed class ItemParseException(string message) : Exception(message);
