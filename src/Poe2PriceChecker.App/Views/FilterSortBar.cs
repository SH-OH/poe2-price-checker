using System.Windows;
using System.Windows.Controls;
using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 필터에 적은 장비 수치(방어도, 초당 피해 등)로 정렬하는 버튼들. 검색하면 필터가 접히므로 그 바깥에 둔다.
/// </summary>
public sealed class FilterSortBar : WrapPanel
{
    private readonly List<(TradeFilter Filter, Button Button)> buttons = [];
    private readonly TextBlock caption = new()
    {
        Text = "장비 수치로 정렬",
        FontSize = 11.5,
        Foreground = SearchFields.Brush("Muted"),
        Margin = new Thickness(3, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private SortOrder order = new();
    private IReadOnlyList<TradeFilter> filled = [];

    public FilterSortBar() => Visibility = Visibility.Collapsed;

    /// <summary>버튼을 눌러 정렬이 바뀌었다.</summary>
    public event Action? SortsChanged;

    /// <summary>옵션 조건과 함께 쓰는 정렬 순서.</summary>
    public void Use(SortOrder shared)
    {
        order = shared;
        order.Changed += Refresh;
        Refresh();
    }

    /// <summary>값이 적힌 장비 수치. 정렬에 쓰고 있는 것은 값을 지워도 남는다.</summary>
    public void Show(IReadOnlyList<TradeFilter> filters)
    {
        filled = filters;
        Refresh();
    }

    private void Refresh()
    {
        var sorted = order.Sorts.Select(sort => sort.Filter).OfType<TradeFilter>().ToHashSet();
        var wanted = TradeFilters.All.Where(filter => sorted.Contains(filter) || filled.Contains(filter)).ToList();
        if (!wanted.SequenceEqual(buttons.Select(entry => entry.Filter)))
        {
            buttons.Clear();
            Children.Clear();
            Children.Add(caption);
            foreach (var filter in wanted)
            {
                var button = SortButton.Create();
                button.Margin = new Thickness(0, 2, 6, 2);
                button.Padding = new Thickness(9, 2, 9, 2);
                button.Click += (_, _) =>
                {
                    order.Next(filter, StatSort.By(filter, !filter.LowerIsBetter));
                    SortsChanged?.Invoke();
                };
                buttons.Add((filter, button));
                Children.Add(button);
            }
        }

        foreach (var (filter, button) in buttons)
        {
            SortButton.Paint(button, order, filter, filter.Label, filter.Label + " ");
        }

        Visibility = wanted.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
