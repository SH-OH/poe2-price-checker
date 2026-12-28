using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Poe2PriceChecker.Core.Search;

/// <summary>
/// 거래소가 장비 수치 필터와 정렬에서 견주는 값을 매물에서 읽는다. 열쇠는 필터 id(ar, dps 등)다.
/// 2026-12-29에 카카오 거래소에서 수치마다 정렬해 확인했다.
/// </summary>
public static partial class FilterValues
{
    /// <summary>거래소가 최대 퀄리티일 때의 값으로 바꿔 따로 적어 주는 수치.</summary>
    private static readonly string[] AtMaxQuality = ["dps", "pdps", "edps", "ar", "ev", "es", "ward"];

    /// <summary>화면에 보이는 값 그대로 견주는 수치와 그 번호(properties의 type).</summary>
    private static readonly (string Id, int Type)[] AsShown =
        [("quality", 6), ("crit", 12), ("aps", 13), ("block", 15), ("spirit", 25), ("reload_time", 97)];

    public static IReadOnlyDictionary<string, double> Read(JsonElement item)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        if (item.TryGetProperty("extended", out var extended) && extended.ValueKind == JsonValueKind.Object)
        {
            foreach (var id in AtMaxQuality)
            {
                if (extended.TryGetProperty(id, out var value) && value.ValueKind == JsonValueKind.Number)
                {
                    values[id] = value.GetDouble();
                }
            }
        }

        if (item.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Array)
        {
            foreach (var property in properties.EnumerateArray())
            {
                if (property.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Number && type.TryGetInt32(out var number)
                    && AsShown.FirstOrDefault(entry => entry.Type == number).Id is { } id && FirstNumber(property) is { } value)
                {
                    values[id] = value;
                }
            }
        }

        // "피해"는 한 번 때릴 때의 평균이다. 매물에는 최대 퀄리티일 때의 값이 없어서 초당 피해에서 되돌린다. 최소와 최대의 평균이라 0.5 단위다.
        if (values.TryGetValue("dps", out var dps) && values.TryGetValue("aps", out var speed) && speed > 0)
        {
            values["damage"] = Math.Round(dps / speed * 2, MidpointRounding.AwayFromZero) / 2;
        }

        if (item.TryGetProperty("sockets", out var sockets) && sockets.ValueKind == JsonValueKind.Array)
        {
            values[ItemSearchService.IsGem(item) ? "gem_sockets" : "total_augment_sockets"] = sockets.GetArrayLength();
        }

        return values;
    }

    /// <summary>
    /// 방어도처럼 거래소가 최대 퀄리티일 때의 값으로 찾고 정렬하는 수치에 덧붙일 글. 예: " (최대 퀄리티면 3736)".
    /// 화면에 보이는 값과 같거나 그런 수치가 아니면 null.
    /// </summary>
    /// <param name="type">수치의 번호(properties의 type).</param>
    internal static string? AtMaxQualityText(JsonElement item, int type)
    {
        var id = type switch { 16 => "ar", 17 => "ev", 18 => "es", 54 => "ward", _ => null };
        return id is not null && item.TryGetProperty("extended", out var extended) && extended.ValueKind == JsonValueKind.Object
            && extended.TryGetProperty(id + "_aug", out var raised) && raised.ValueKind == JsonValueKind.True
            && extended.TryGetProperty(id, out var value) && value.ValueKind == JsonValueKind.Number
            ? $" (최대 퀄리티면 {value.GetDouble().ToString("0.##", CultureInfo.InvariantCulture)})"
            : null;
    }

    private static double? FirstNumber(JsonElement property) =>
        property.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array && values.GetArrayLength() > 0
            && values[0].ValueKind == JsonValueKind.Array && values[0].GetArrayLength() > 0 && values[0][0].ValueKind == JsonValueKind.String
            && Number().Match(values[0][0].GetString()!) is { Success: true } match
            ? double.Parse(match.Value, CultureInfo.InvariantCulture)
            : null;

    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex Number();
}
