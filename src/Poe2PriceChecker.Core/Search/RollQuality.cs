using System.Globalization;
using System.Text.RegularExpressions;

namespace Poe2PriceChecker.Core.Search;

/// <summary>옵션의 수치가 나올 수 있는 범위에서 얼마나 좋은지 읽는다.</summary>
public static partial class RollQuality
{
    /// <summary>
    /// 타락과 장신구 퀄리티는 옵션 수치를 원래 범위 밖으로 키우거나 줄인다. 이만큼 벗어난 수치까지 그 옵션의 수치로 본다.
    /// </summary>
    private const double Shrunk = 0.7;

    private const double Grown = 1.5;

    /// <summary>범위가 아주 좁은 옵션 하나가 평균을 끌고 가지 않게, 범위 밖의 점수를 여기까지만 준다.</summary>
    private const double Lowest = -0.5;

    private const double Highest = 1.5;

    /// <summary>수치가 클수록 나쁜 옵션. 거래소가 옵션을 적는 방식("받는 피해 #% 증가", "이동 속도 #% 감폭")에서 #이 클수록 손해다.</summary>
    private static readonly HashSet<string> Harmful =
    [
        "stat_3691641145", // 받는 피해 증가
        "stat_3441651621", // 공격 명중 시 받는 물리 피해
        "stat_321765853", // 피격 시 받는 물리 피해
        "stat_3612407781", // 투사체 공격으로 받는 물리 피해
        "stat_4176970656", // 소환수 사망 시 받는 물리 피해
        "stat_2518598473", // 적 점화 시 화염 피해를 받음
        "stat_4270096386", // 플레이어에 대한 명중의 치명타 명중 확률 증가
        "stat_3923947492", // 냉각 상태일 때 플레이어에 대한 명중의 치명타 명중 확률 증가
        "stat_1661347488", // 1초마다 생명력 상실
        "stat_2350411833", // 1초마다 에너지 보호막 상실
        "stat_1921812304", // 영혼 포식자를 보유한 동안 생명력 상실
        "stat_1902409192", // 스킬 사용 시 생명력 상실
        "stat_482932755", // 타락한 피로 인한 추가 생명력 상실 증가
        "stat_3639275092", // 능력치 요구사항 증가
        "stat_752930724", // 장비 및 스킬 젬의 능력치 요구사항 증가
        "stat_295075366", // 힘 요구사항 증가
        "stat_2833226514", // 힘 요구사항
        "stat_1133453872", // 민첩 요구사항
        "stat_2153364323", // 지능 요구사항
        "stat_388617051", // 사용 1회당 충전 소모량 증가
        "stat_2157692677", // 공격이 최대 마나 추가 소모
        "stat_396200591", // 스킬의 재사용 대기시간
        "stat_113503923", // 근접 스킬의 기폭 시간 증가
        "stat_924253255", // 디버프의 감속 효력 증가
        "stat_2590797182", // 이동 중 스킬 사용 시 이동 속도 페널티 증가
        "stat_227374493", // 이동 중 준비 태세 사용 시 이동 속도 페널티 증가
        "stat_548070846", // 플레이어에게 적용되는 상태 이상 지속시간 증가
        "stat_2920970371", // 플레이어에게 적용되는 저주 지속시간 증가
        "stat_3301100256", // 플레이어에게 적용되는 중독 지속시간 증가
        "stat_1692879867", // 플레이어에게 적용되는 출혈 지속시간 증가
        "stat_1633735772", // 생명력 최대치 감폭
        "stat_3045154261", // 마나 최대치 감폭
        "stat_537850431", // 정신력 감폭
        "stat_1803659985", // 방어도, 회피, 에너지 보호막 감폭
        "stat_2146799605", // 이동 속도 감폭
        "stat_3156445245", // 회피 구르기 1회당 이동 및 스킬 속도 감폭
        "stat_4181072906", // 생명력 및 에너지 보호막 회복 속도 감폭
        "stat_2549889921", // 플라스크 충전량 감소
        "stat_1274947822", // 피해 감폭
        "stat_2423248184", // 최소 물리 공격 피해 감폭
        "stat_1613322341", // 이동 불가 상태로 만든 적이 받는 피해 감폭
    ];

    /// <summary>
    /// 글에 적힌 수치를 옵션의 범위와 맞춰, 가장 나쁜 수치면 0, 가장 좋은 수치면 1로 매긴 평균을 낸다.
    /// 범위를 벗어난 수치는 0보다 작거나 1보다 클 수 있다. 수치가 정해진 옵션이면 null.
    /// </summary>
    /// <param name="ranges">거래소가 알려 준 (min, max). "소모량 감소"처럼 뒤집어 적는 옵션은 min이 max보다 크게 온다.</param>
    public static double? Of(string text, string? statId, IReadOnlyList<(double Min, double Max)> ranges)
    {
        var numbers = Numbers().Matches(text).Select(match => (
            Size: double.Parse(match.Value, CultureInfo.InvariantCulture),
            Minus: match.Index > 0 && text[match.Index - 1] == '-' && (match.Index == 1 || !char.IsDigit(text[match.Index - 2])))).ToList();
        var inOrder = numbers.Count == ranges.Count && numbers.Zip(ranges).All(pair => Fits(pair.First.Size, pair.Second));
        var rolls = new List<double>();
        var next = 0;
        foreach (var range in ranges)
        {
            // 글에는 범위가 없는 숫자("4초 이내")도 있어서 범위에 드는 숫자를 먼저 찾고, 없으면 범위를 벗어난 숫자를 찾는다.
            var index = inOrder ? next : Enumerable.Range(next, numbers.Count - next).Cast<int?>()
                .OrderBy(at => Outside(numbers[at!.Value].Size, range)).ThenBy(at => at).FirstOrDefault(at => Fits(numbers[at!.Value].Size, range));
            if (index is not { } found)
            {
                continue;
            }

            next = found + 1;
            if (range.Min == range.Max)
            {
                continue;
            }

            var (low, high) = (Math.Min(range.Min, range.Max), Math.Max(range.Min, range.Max));
            var place = (Signed(numbers[found], range, text) - low) / (high - low);
            rolls.Add(Math.Clamp(statId is not null && Harmful.Contains(statId) ? 1 - place : place, Lowest, Highest));
        }

        return rolls.Count > 0 ? rolls.Average() : null;
    }

    /// <summary>글은 음수를 "감소"로 바꿔 적으므로 부호를 되살린다.</summary>
    private static double Signed((double Size, bool Minus) number, (double Min, double Max) range, string text)
    {
        if (range is { Min: >= 0, Max: >= 0 })
        {
            return number.Size;
        }

        if (range is { Min: <= 0, Max: <= 0 })
        {
            return -number.Size;
        }

        // 음수와 양수가 다 나오는 옵션. 뒤집어 적는 옵션은 "감소"가 양수다.
        var less = number.Minus || Less().IsMatch(text);
        return less != range.Min > range.Max ? -number.Size : number.Size;
    }

    private static (double Low, double High) Sizes((double Min, double Max) range)
    {
        var (one, other) = (Math.Abs(range.Min), Math.Abs(range.Max));
        return (range.Min * range.Max < 0 ? 0 : Math.Min(one, other), Math.Max(one, other));
    }

    private static double Outside(double size, (double Min, double Max) range)
    {
        var (low, high) = Sizes(range);
        return Math.Max(0, Math.Max(low - size, size - high));
    }

    private static bool Fits(double size, (double Min, double Max) range)
    {
        var (low, high) = Sizes(range);
        return size >= Math.Floor(low * Shrunk) && size <= Math.Ceiling(high * Grown);
    }

    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex Numbers();

    [GeneratedRegex("감소|감폭|감속|reduced|less|slower", RegexOptions.IgnoreCase)]
    private static partial Regex Less();
}
