namespace Poe2PriceChecker.Core.Builds;

/// <summary>
/// 시세를 찾을 때 볼 옵션. Ids는 거래소 옵션 번호이고, 여럿이면 그중 하나만 붙어 있어도 된다.
/// Max는 숫자가 작을수록 좋은 옵션(필요한 적의 수 감소 등)에 쓰고, 무엇을 찾는지는 Text에 적는다.
/// Off면 검색 조건에 보여 주기만 하고 처음에는 꺼 둔다.
/// </summary>
public sealed record BuildPriceStat(string Text, IReadOnlyList<string> Ids, double? Min = null, bool Off = false, double? Max = null);

/// <summary>
/// "시세 보기"에서 찾을 것 하나. Item이 있으면 그 이름(고유 아이템, 룬, 베이스 유형)으로,
/// 없으면 Category(거래소 아이템 종류) 전체에서 찾는다. MinLevel은 너무 낮은 등급을 거르는 착용 레벨이다.
/// </summary>
public sealed record BuildPrice(
    string Label, BuildItem? Item = null, string? Category = null, IReadOnlyList<BuildPriceStat>? Stats = null, int? MinLevel = null)
{
    /// <summary>
    /// 착용 레벨의 위쪽 한계. 지금 레벨이 이 구간 안이면 지금 레벨, 아니면 구간에서 가장 가까운 레벨이다.
    /// 옵션 없이 이름만으로 찾는 것(고유 아이템, 호신부 등)에는 두지 않는다.
    /// </summary>
    public int? MaxLevelFor(int level, BuildStage stage) =>
        Stats is not { Count: > 0 } ? null : Math.Max(MinLevel ?? 1, Math.Clamp(level, stage.From, stage.To));
}
