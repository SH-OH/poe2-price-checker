using Poe2PriceChecker.Core.Parsing;

namespace Poe2PriceChecker.Core.Pricing;

/// <summary>시세 창의 "검색 조건" 맨 위에 있는 체크. 옵션과 달리 어느 아이템에나 같은 뜻이라 다음 아이템에도 이어 쓴다.</summary>
public enum SearchCheck
{
    /// <summary>옵션 하나는 빠져도 찾기.</summary>
    OneMissing,

    /// <summary>같은 베이스만.</summary>
    SameBase,

    /// <summary>아이템 레벨 이상.</summary>
    ItemLevel,

    /// <summary>홈 n개 이상.</summary>
    Sockets,

    /// <summary>타락한 것 빼기.</summary>
    NoCorrupted,
}

/// <summary>
/// 시세 확인의 체크를 마지막에 고른 대로 기억한다. 설정 파일에 저장된다.
/// 처음 값과 다르게 고른 것만 적는다. 처음 값은 아이템마다 다르므로(흰 장비는 "같은 베이스만"이 켜져 있고 희귀 장비는 꺼져 있다)
/// 처음에 켜져 있는 아이템에서 끈 것과 꺼져 있는 아이템에서 켠 것은 따로 기억한다. 하나로 합치면 희귀 장비에서 다시 끈 것이 흰 장비까지 꺼서 엉뚱한 값이 나온다.
/// </summary>
public sealed class FilterMemory
{
    /// <summary>처음 값과 다르게 고른 체크. 예: "gear.OneMissing.on".</summary>
    public List<string> Changed { get; set; } = [];

    /// <summary>새로 세운 계획에 마지막 선택을 넣는다. 거래소가 받는 조건 수에 맞춰 줄이기 전에 불러야 한다.</summary>
    public void Apply(PriceCheckPlan plan)
    {
        foreach (var (check, start) in plan.StartChecks)
        {
            if (Changed.Contains(Key(plan, check, !start)))
            {
                plan.Set(check, !start);
            }
        }
    }

    /// <summary>사용자가 체크를 직접 눌렀을 때.</summary>
    public void Keep(PriceCheckPlan plan, SearchCheck check, bool on)
    {
        if (!plan.StartChecks.TryGetValue(check, out var start))
        {
            return;
        }

        Changed.Remove(Key(plan, check, !start));
        if (on != start)
        {
            Changed.Add(Key(plan, check, on));
        }
    }

    /// <summary>고유 아이템은 이름으로, 경로석은 등급으로 찾아서 같은 체크라도 값에 주는 영향이 다르다.</summary>
    private static string Key(PriceCheckPlan plan, SearchCheck check, bool on)
    {
        var group = plan.Item.Rarity == ItemRarity.Unique ? "unique" : plan.Category == PriceCheckPlanner.Waystone ? "waystone" : "gear";
        return $"{group}.{check}.{(on ? "on" : "off")}";
    }
}
