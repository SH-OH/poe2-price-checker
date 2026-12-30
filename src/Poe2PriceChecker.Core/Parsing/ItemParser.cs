using System.Globalization;
using System.Text.RegularExpressions;

namespace Poe2PriceChecker.Core.Parsing;

/// <summary>
/// 게임에서 Ctrl+C(또는 Ctrl+Alt+C)로 복사한 아이템 텍스트를 읽는다.
/// 한국어(카카오)와 영어(해외) 클라이언트를 모두 지원한다.
/// </summary>
public static partial class ItemParser
{
    public const string SectionSeparator = "--------";

    private static readonly (string Suffix, ModKind Kind)[] SimpleSuffixes =
    [
        (" (implicit)", ModKind.Implicit),
        (" (enchant)", ModKind.Enchant),
        (" (added rune)", ModKind.Rune),
        (" (rune)", ModKind.Rune),
        (" (crafted)", ModKind.Crafted),
        (" (fractured)", ModKind.Fractured),
        (" (desecrated)", ModKind.Desecrated),
    ];

    public static ParsedItem Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ItemParseException("클립보드에 아이템 정보가 없습니다.");
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim()
            .Split('\n')
            .Select(line => line.Trim())
            .ToList();

        var strings = ClientStrings.Detect(lines[0])
            ?? throw new ItemParseException("POE2 아이템 텍스트가 아닙니다. 게임 안에서 아이템에 마우스를 올리고 다시 시도하세요.");

        var sections = SplitSections(lines);
        var header = ParseHeader(sections[0], strings);

        int? itemLevel = null, quality = null, gemLevel = null, stackSize = null, sockets = null;
        var corrupted = false;
        var unidentified = false;
        var mods = new List<ItemModLine>();
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var section in sections.Skip(1))
        {
            ModKind? advancedKind = null;
            foreach (var line in section)
            {
                if (line.Length == 0)
                {
                    continue;
                }

                if (line == strings.Corrupted)
                {
                    corrupted = true;
                    continue;
                }

                if (line == strings.Unidentified)
                {
                    unidentified = true;
                    continue;
                }

                if (line.StartsWith('{') && line.EndsWith('}'))
                {
                    advancedKind = KindFromAdvancedHeader(line, strings);
                    continue;
                }

                // 고급 복사에 붙는 괄호 설명 줄(예: "(Bleeding deals ...)")은 옵션이 아니다.
                if (advancedKind is not null && line.StartsWith('(') && line.EndsWith(')'))
                {
                    continue;
                }

                if (IsPropertyLine(line))
                {
                    var colon = line.IndexOf(':');
                    properties.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
                    if (line.StartsWith(strings.ItemLevelPrefix, StringComparison.Ordinal))
                    {
                        itemLevel = FirstInt(line);
                    }
                    else if (line.StartsWith(strings.QualityPrefix, StringComparison.Ordinal))
                    {
                        quality = FirstInt(line);
                    }
                    else if (line.StartsWith(strings.LevelPrefix, StringComparison.Ordinal) && header.Rarity == ItemRarity.Gem)
                    {
                        gemLevel = FirstInt(line);
                    }
                    else if (StackSizeRegex().Match(line) is { Success: true } stack)
                    {
                        stackSize = ParseInt(stack.Groups[1].Value);
                    }
                    else if (header.Rarity == ItemRarity.Gem && GemSocketsRegex().Match(line) is { Success: true } gemHoles)
                    {
                        sockets = gemHoles.Groups[1].Value.Count(char.IsAsciiLetterUpper);
                    }
                    else if (SocketsRegex().Match(line) is { Success: true } holes)
                    {
                        sockets = holes.Groups[1].Value.Count(ch => ch == 'S');
                    }

                    continue;
                }

                mods.Add(ParseModLine(line, advancedKind, strings));
            }
        }

        return new ParsedItem
        {
            Language = strings.Language,
            RawText = text,
            ItemClass = header.ItemClass,
            Rarity = header.Rarity,
            Name = header.Name,
            TypeLine = header.TypeLine,
            ItemLevel = itemLevel,
            Quality = quality,
            GemLevel = gemLevel,
            StackSize = stackSize,
            Sockets = sockets,
            Properties = properties,
            Corrupted = corrupted,
            Unidentified = unidentified,
            Mods = mods,
        };
    }

    private static List<List<string>> SplitSections(List<string> lines)
    {
        var sections = new List<List<string>> { new() };
        foreach (var line in lines)
        {
            if (line == SectionSeparator)
            {
                sections.Add([]);
            }
            else
            {
                sections[^1].Add(line);
            }
        }

        return sections.Where(section => section.Count > 0).ToList();
    }

    private sealed record Header(string? ItemClass, ItemRarity Rarity, string? Name, string TypeLine);

    private static Header ParseHeader(List<string> section, ClientStrings strings)
    {
        string? itemClass = null;
        var rarity = ItemRarity.Unknown;
        var names = new List<string>();

        foreach (var line in section)
        {
            if (line.StartsWith(strings.ItemClassPrefix, StringComparison.Ordinal))
            {
                itemClass = line[strings.ItemClassPrefix.Length..].Trim();
            }
            else if (line.StartsWith(strings.RarityPrefix, StringComparison.Ordinal))
            {
                rarity = strings.ParseRarity(line[strings.RarityPrefix.Length..]);
            }
            else if (line.Length > 0)
            {
                names.Add(line);
            }
        }

        if (names.Count == 0)
        {
            throw new ItemParseException("아이템 이름을 찾지 못했습니다.");
        }

        string? name = names.Count >= 2 ? names[0] : null;
        var typeLine = names[^1];

        if (rarity == ItemRarity.Normal && typeLine.StartsWith(strings.SuperiorPrefix, StringComparison.Ordinal))
        {
            typeLine = typeLine[strings.SuperiorPrefix.Length..];
        }

        return new Header(itemClass, rarity, name, typeLine);
    }

    private static ItemModLine ParseModLine(string line, ModKind? advancedKind, ClientStrings strings)
    {
        var kind = advancedKind ?? ModKind.Explicit;
        var text = line;

        foreach (var (suffix, suffixKind) in SimpleSuffixes)
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal))
            {
                text = text[..^suffix.Length];
                kind = suffixKind;
                break;
            }
        }

        foreach (var suffix in strings.RemovableSuffixes)
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal))
            {
                text = text[..^suffix.Length];
            }
        }

        // 고급 복사의 굴림 범위 "136(101-151)"를 "136"으로 바꾸고, 범위는 따로 기억한다.
        var ranges = new List<RollRange?>();
        var anyRange = false;
        foreach (Match number in NumberWithRangeRegex().Matches(text))
        {
            if (number.Groups[2].Success && number.Groups[3].Success)
            {
                var low = double.Parse(number.Groups[2].Value, CultureInfo.InvariantCulture);
                var high = double.Parse(number.Groups[3].Value, CultureInfo.InvariantCulture);
                ranges.Add(new RollRange(Math.Min(low, high), Math.Max(low, high)));
                anyRange = true;
            }
            else
            {
                ranges.Add(null);
            }
        }

        text = RollRangeRegex().Replace(text, string.Empty).Trim();
        return new ItemModLine(text, kind, anyRange ? ranges : null);
    }

    private static ModKind KindFromAdvancedHeader(string line, ClientStrings strings)
    {
        foreach (var (marker, kind) in strings.AdvancedHeaderKinds)
        {
            if (line.Contains(marker, StringComparison.Ordinal))
            {
                return kind;
            }
        }

        return ModKind.Explicit;
    }

    /// <summary>"아이템 레벨: 75", "Requires: Level 40" 같은 속성 줄인지 본다. 옵션 줄에는 보통 콜론이 없다.</summary>
    private static bool IsPropertyLine(string line) => PropertyLineRegex().IsMatch(line);

    private static int? FirstInt(string line)
    {
        var match = IntegerRegex().Match(line);
        return match.Success ? ParseInt(match.Value) : null;
    }

    private static int? ParseInt(string value)
    {
        var digits = value.Replace(",", string.Empty).Replace(" ", string.Empty).Replace("\u00a0", string.Empty);
        return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : null;
    }

    [GeneratedRegex(@"^[^:]{1,40}:(\s|$)")]
    private static partial Regex PropertyLineRegex();

    [GeneratedRegex(@"\d[\d,]*")]
    private static partial Regex IntegerRegex();

    [GeneratedRegex(@"^[^:]+:\s*([\d,\s]+?)\s*/\s*[\d,\s]+$")]
    private static partial Regex StackSizeRegex();

    /// <summary>홈 줄. 언어마다 앞 글자는 다르지만 값은 "S S S"처럼 홈마다 S 하나다.</summary>
    [GeneratedRegex(@"^[^:]+:\s*(S(?:[\s-]+S)*)\s*$")]
    private static partial Regex SocketsRegex();

    /// <summary>스킬 젬의 홈 줄. 홈마다 글자 하나인데, 어떤 글자인지는 게임 판마다 다를 수 있어 가리지 않는다.</summary>
    [GeneratedRegex(@"^[^:]+:\s*([A-Z](?:[\s-]+[A-Z])*)\s*$")]
    private static partial Regex GemSocketsRegex();

    [GeneratedRegex(@"\(-?\d+(?:\.\d+)?--?\d+(?:\.\d+)?\)")]
    private static partial Regex RollRangeRegex();

    /// <summary>옵션 줄의 숫자 하나와, 바로 뒤에 붙은 범위 "(101-151)". 범위는 없을 수 있다.</summary>
    [GeneratedRegex(@"(\d+(?:,\d{3})*(?:\.\d+)?)(?:\((-?\d+(?:\.\d+)?)-(-?\d+(?:\.\d+)?)\))?")]
    private static partial Regex NumberWithRangeRegex();
}
