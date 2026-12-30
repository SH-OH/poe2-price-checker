using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>
/// 거래소가 받는 조건 수에 맞게 검색 계획을 줄인다. 받은 매물에서 직접 가릴 수 있는 조건부터 거래소 조건에서 빼고,
/// 그래도 넘치면 값에 덜 중요한 옵션을 끈다. 무엇을 껐는지는 계획에 남겨 화면에 알린다.
/// </summary>
public static class PlanFitter
{
    /// <param name="limit">거래소가 받는 점수(QueryCost). 모르면 null이고, 줄이지 않는다.</param>
    public static void Fit(PriceCheckPlan plan, int? limit)
    {
        plan.CheckedHere = LocalChecks.None;
        plan.MissingBlocked = false;
        plan.LeftOut.RemoveAll(stat => stat.Enabled);
        plan.LeftOutConditions.Clear();
        if (limit is not { } max || plan.Mode != PriceCheckMode.Search)
        {
            return;
        }

        bool Fits() => QueryCost.Of(TradeQueryBuilder.BuildSearch(plan)) <= max;

        Reduce();
        if (!plan.AllowOneMissing)
        {
            plan.AllowOneMissing = true;
            plan.MissingBlocked = plan.SearchesWithOneMissing && !Fits();
            plan.AllowOneMissing = false;
        }

        void Reduce()
        {
            if (Fits())
            {
                return;
            }

            foreach (var check in Checks(plan))
            {
                plan.CheckedHere |= check;
                if (Fits())
                {
                    return;
                }
            }

            plan.AllowOneMissing = false;
            if (Fits())
            {
                return;
            }

            // 빌드 찾기의 옵션은 중요한 것부터 적혀 있다. 사용자가 직접 켠 옵션은 끝까지 남긴다.
            var copied = plan.Item.RawText.Length > 0;
            var wanted = plan.Stats.Where(stat => stat.Enabled)
                .OrderByDescending(stat => stat.Picked)
                .ThenByDescending(stat => copied ? StatWorth.Of(stat.Match.Stat) : 0)
                .ToList();
            wanted.ForEach(stat => stat.Enabled = false);
            if (!Fits() && plan.UseItemLevel)
            {
                plan.UseItemLevel = false;
                plan.LeftOutConditions.Add($"아이템 레벨 {plan.MinItemLevel} 이상");
            }

            if (!Fits() && plan.UseWearLevel)
            {
                LeaveOutWearLevel();
            }

            if (!Fits() && plan.UseSockets)
            {
                plan.UseSockets = false;
                plan.LeftOutConditions.Add($"홈 {plan.MinSockets}개 이상");
            }

            // 수치 조건은 옵션 여럿을 한 번에 견주므로 옵션보다 먼저 남긴다. 다만 사용자가 직접 켠 옵션이 들어갈 자리는 비운다.
            var picked = wanted.Where(stat => stat.Picked).ToList();
            picked.ForEach(stat => stat.Enabled = true);
            foreach (var value in plan.Values.Where(value => value.Enabled).Reverse().OrderBy(value => value.Picked).ToList())
            {
                if (Fits() || (value.Picked && picked.Count > 0))
                {
                    break;
                }

                value.Enabled = false;
                plan.LeftOutConditions.Add(value.Text);
            }

            picked.ForEach(stat => stat.Enabled = false);
            TurnOn();
            if (wanted.Count > 0 && !wanted.Exists(stat => stat.Enabled) && plan.UseWearLevel)
            {
                // 옵션이 하나도 없으면 전혀 다른 값이 나온다. 착용 레벨보다 옵션이 중요하다.
                LeaveOutWearLevel();
                TurnOn();
            }

            plan.LeftOut.AddRange(wanted.Where(stat => !stat.Enabled && !plan.LeftOut.Contains(stat)));

            void TurnOn()
            {
                foreach (var stat in wanted)
                {
                    stat.Enabled = true;
                    stat.Enabled = Fits();
                }
            }

            void LeaveOutWearLevel()
            {
                plan.UseWearLevel = false;
                plan.LeftOutConditions.Add($"착용 {plan.WearLevelText}");
            }
        }
    }

    /// <summary>받은 매물에서 이 프로그램이 직접 가릴 수 있는 조건. 결과에 영향이 적은 것부터 준다.</summary>
    private static IEnumerable<LocalChecks> Checks(PriceCheckPlan plan)
    {
        if (plan.OnePerSeller)
        {
            yield return LocalChecks.OnePerSeller;
        }

        if (plan.ExcludeCorrupted)
        {
            yield return LocalChecks.Corrupted;
        }

        // 흰 장비와 마법 장비는 희귀가 대부분이라 받은 매물에 거의 남지 않는다. 그래서 그 희귀도는 거래소가 가리게 둔다.
        if (plan.RarityOption is "nonunique" or "unique")
        {
            yield return LocalChecks.Rarity;
        }
    }
}
