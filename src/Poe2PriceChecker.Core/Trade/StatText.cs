using System.Globalization;
using System.Text.RegularExpressions;

namespace Poe2PriceChecker.Core.Trade;

/// <summary>
/// 아이템 옵션 문장과 거래소 옵션 문장을 같은 꼴로 맞춘다.
/// 숫자(부호 포함)와 거래소의 "#" 자리를 모두 "#"로 바꿔 비교한다.
/// 예: "+29% to Fire Resistance" 와 "#% to Fire Resistance", "화염 저항 +29%" 와 "화염 저항 #%".
/// </summary>
internal static partial class StatText
{
    /// <summary>아이템 옵션 문장을 패턴과 숫자 값으로 나눈다.</summary>
    public static (string Pattern, IReadOnlyList<double> Values) FromItemLine(string line)
    {
        var values = new List<double>();
        var pattern = NumberRegex().Replace(line, match =>
        {
            var raw = match.Value.Replace(",", string.Empty);
            values.Add(double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture));
            return "#";
        });

        return (Collapse(pattern), values);
    }

    /// <summary>
    /// 거래소 옵션 문장을 패턴으로 바꾼다. 문장에 고정 숫자(예: "8 seconds")가 있으면
    /// 그 자리도 "#"가 되므로, 각 "#" 자리가 실제 입력값인지 함께 돌려준다.
    /// </summary>
    public static (string Pattern, bool[] IsValueSlot) FromTradeText(string text)
    {
        var slots = new List<bool>();
        var pattern = TradeTokenRegex().Replace(text, match =>
        {
            slots.Add(match.Value.EndsWith('#'));
            return "#";
        });

        return (Collapse(pattern), slots.ToArray());
    }

    private static string Collapse(string text) => WhitespaceRegex().Replace(text, " ").Trim();

    [GeneratedRegex(@"[+-]?\d+(?:,\d{3})*(?:\.\d+)?")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"[+-]?(?:#|\d+(?:,\d{3})*(?:\.\d+)?)")]
    private static partial Regex TradeTokenRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
