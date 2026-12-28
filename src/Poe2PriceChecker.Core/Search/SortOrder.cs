namespace Poe2PriceChecker.Core.Search;

/// <summary>
/// 화면에서 고른 수치 정렬의 순서. 옵션 조건과 장비 수치 필터가 함께 쓰며, 먼저 누른 것이 앞이다.
/// 지금 찾는 아이템에 쓸 수 없는 것은 세지 않고 기억만 해 두었다가, 다시 쓸 수 있을 때 되살린다.
/// </summary>
public sealed class SortOrder
{
    private readonly List<(object Key, StatSort Sort)> entries = [];
    private bool usesStats = true;
    private bool usesFilters = true;
    private string? category;

    /// <summary>순서나 방향이 바뀌어 버튼을 다시 그려야 한다.</summary>
    public event Action? Changed;

    /// <summary>지금 찾는 아이템에 쓰는 정렬.</summary>
    public IReadOnlyList<StatSort> Sorts => [.. Active.Select(entry => entry.Sort)];

    public bool IsFull => Active.Count() >= ItemSearchQuery.MaxStatSorts;

    private IEnumerable<(object Key, StatSort Sort)> Active => entries
        .Where(entry => entry.Sort.Filter is { } filter ? usesFilters && filter.Applies(category) : usesStats)
        .Take(ItemSearchQuery.MaxStatSorts);

    /// <summary>찾는 대상이 바뀌었다.</summary>
    /// <param name="wanted">아직 고르지 않았으면 null.</param>
    /// <param name="itemCategory">아이템 분류. 모르면 null.</param>
    public void Use(SearchTarget? wanted, string? itemCategory)
    {
        usesStats = wanted?.HasMods ?? true;
        usesFilters = wanted?.HasFilters ?? true;
        category = itemCategory;
        Changed?.Invoke();
    }

    /// <summary>이 줄이 몇 번째 정렬인지(0부터)와 정렬 방법. 정렬에 쓰지 않으면 null.</summary>
    public (int Place, StatSort Sort)? Find(object key)
    {
        var place = 0;
        foreach (var entry in Active)
        {
            if (entry.Key.Equals(key))
            {
                return (place, entry.Sort);
            }

            place++;
        }

        return null;
    }

    /// <summary>누를 때마다 좋은 쪽부터, 그 반대, 정렬 안 함으로 바뀐다.</summary>
    /// <param name="best">처음 눌렀을 때의 정렬.</param>
    public void Next(object key, StatSort best)
    {
        var at = entries.FindIndex(entry => entry.Key.Equals(key));
        if (at < 0)
        {
            entries.Add((key, best));
        }
        else if (entries[at].Sort.Descending == best.Descending)
        {
            entries[at] = (key, best with { Descending = !best.Descending });
        }
        else
        {
            entries.RemoveAt(at);
        }

        Changed?.Invoke();
    }

    /// <summary>옵션 정렬 가운데 이제 조건에 없는 것을 뺀다.</summary>
    public void KeepStats(Func<object, bool> isUsed)
    {
        if (entries.RemoveAll(entry => entry.Sort.Filter is null && !isUsed(entry.Key)) > 0)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>모두 지우고 이 순서로 채운다.</summary>
    public void Fill(IEnumerable<(object Key, StatSort Sort)> wanted)
    {
        entries.Clear();
        entries.AddRange(wanted.DistinctBy(entry => entry.Key));
        Changed?.Invoke();
    }
}
