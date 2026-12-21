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
public sealed record ItemModLine(string Text, ModKind Kind);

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
    public bool Corrupted { get; init; }
    public bool Unidentified { get; init; }

    public IReadOnlyList<ItemModLine> Mods { get; init; } = [];

    /// <summary>화면에 보여 줄 이름.</summary>
    public string DisplayName => string.IsNullOrEmpty(Name) ? TypeLine : $"{Name} {TypeLine}";
}

public sealed class ItemParseException(string message) : Exception(message);
