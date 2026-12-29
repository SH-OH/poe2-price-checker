using Poe2PriceChecker.Core.Ninja;

namespace Poe2PriceChecker.Core.Rewards;

/// <summary>보상 한 줄의 값.</summary>
/// <param name="Exalted">개수를 곱한 값(엑잘티드). 모르면 null.</param>
/// <param name="Note">값을 어떻게 봐야 하는지. 덧붙일 말이 없으면 null.</param>
/// <param name="IsBest">추천하는 보상인지. 값을 아는 보상 가운데 가장 비싼 것 하나뿐이다.</param>
public sealed record RewardValue(RewardLine Line, double? Exalted, string? Note, bool IsBest);

/// <summary>
/// 읽은 보상마다 시세표(poe.ninja) 값을 붙이고 가장 비싼 것을 추천한다. 거래소에는 묻지 않는다.
/// </summary>
public static class RewardAdvisor
{
    public static IReadOnlyList<RewardValue> Evaluate(IReadOnlyList<RewardLine> lines, NinjaPriceClient prices, RewardCatalog catalog)
    {
        var values = lines.Select(line => Evaluate(line, prices, catalog)).ToList();
        var best = values.Where(value => value.Exalted > 0).MaxBy(value => value.Exalted);
        return values.Select(value => value with { IsBest = ReferenceEquals(value, best) }).ToList();
    }

    private static RewardValue Evaluate(RewardLine line, NinjaPriceClient prices, RewardCatalog catalog)
    {
        if (line.Match is not { } match)
        {
            return new RewardValue(line, null, "읽지 못했어요", false);
        }

        switch (match.Reward.Kind)
        {
            case RewardKind.Exchange:
                // 개수를 못 읽었으면 Count는 가장 적은 개수라서, 값을 부풀리지 않는다.
                return match.Reward.Id is { } id && Exalted(prices.FindExchange(id), prices) is { } each
                    ? new RewardValue(line, each * match.Count, match.CountRead ? null : $"개수를 못 읽어 {match.Count}개 값", false)
                    : new RewardValue(line, null, "시세 없음", false);

            case RewardKind.Unique when match.Reward.Slots is not { Count: > 0 }:
                return new RewardValue(line, null, "시세 없음, 비쌀 수 있어요", false);

            case RewardKind.Unique:
                return Typical(match.Reward, prices, catalog) is { } typical
                    ? new RewardValue(line, typical * match.Count, "무작위, 흔한 것 기준", false)
                    : new RewardValue(line, null, "무작위, 시세 없음", false);

            case RewardKind.Skill:
                return new RewardValue(line, null, "스킬 젬, 시세 없음", false);

            default:
                return new RewardValue(line, null, "시세 없음", false);
        }
    }

    /// <summary>
    /// 그 부위 고유 아이템 값의 아래쪽 4분의 1 지점. 비싼 고유 아이템일수록 드물게 나오므로, 평균이나 가운데 값을 쓰면
    /// 실제로 받을 값보다 훨씬 높아진다. 무엇이 얼마나 자주 나오는지는 공개되지 않았다.
    /// </summary>
    private static double? Typical(Reward reward, NinjaPriceClient prices, RewardCatalog catalog)
    {
        var values = (reward.Slots ?? [])
            .Select(slot => catalog.Uniques.GetValueOrDefault(slot))
            .OfType<UniquePool>()
            .SelectMany(pool => pool.Names.Select(name => Exalted(prices.FindUnique(name, pool.Group), prices)))
            .OfType<double>()
            .Order()
            .ToList();
        return values.Count == 0 ? null : values[values.Count / 4];
    }

    private static double? Exalted(NinjaReference? reference, NinjaPriceClient prices) =>
        reference is null ? null : reference.Value * prices.ExaltedPerUnit(reference.CurrencyId);
}
