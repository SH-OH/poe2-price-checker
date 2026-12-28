using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.App.Views;

/// <summary>누를 때마다 "높은 순", "낮은 순", 정렬 안 함으로 바뀌는 버튼. 옵션 조건과 장비 수치가 같은 모양을 쓴다.</summary>
internal static class SortButton
{
    public static Button Create()
    {
        var button = new Button { Style = (Style)Application.Current.FindResource("IconButton"), MinWidth = 84, Padding = new Thickness(4, 2, 4, 2), FontSize = 11.5 };
        ToolTipService.SetShowOnDisabled(button, true);
        return button;
    }

    /// <param name="key">정렬 순서에서 이 줄을 가리키는 것.</param>
    /// <param name="name">무엇의 수치인지.</param>
    /// <param name="prefix">버튼 글 앞에 붙일 이름. 이름이 옆에 따로 있으면 비운다.</param>
    /// <param name="isRepeated">같은 수치를 다른 줄에서 이미 정렬에 쓰고 있는지.</param>
    public static void Paint(Button button, SortOrder order, object key, string name, string prefix = "", bool isRepeated = false)
    {
        var found = order.Find(key);
        button.IsEnabled = found is not null || (!order.IsFull && !isRepeated);
        button.Content = found is { } shown ? $"{shown.Place + 1}. {prefix}{(shown.Sort.Descending ? "높은 순" : "낮은 순")}" : prefix + "정렬";
        button.Foreground = SearchFields.Brush(found is null ? "Muted" : "Text");
        button.Background = found is null ? Brushes.Transparent : SearchFields.Brush("Accent");
        button.BorderBrush = SearchFields.Brush(found is null ? "Line" : "AccentHover");
        button.ToolTip = found is not null ? "숫자는 정렬 순서입니다. 앞의 수치가 같은 매물끼리 다음 수치로 정렬합니다.\n누르면 반대로 정렬하고, 한 번 더 누르면 정렬에서 뺍니다."
            : isRepeated ? "이 옵션은 다른 묶음에서 이미 정렬에 쓰고 있습니다."
            : button.IsEnabled ? $"이 수치로 정렬합니다. 옵션과 장비 수치를 합쳐 {ItemSearchQuery.MaxStatSorts}개까지 겹쳐 쓸 수 있습니다."
            : $"수치 정렬은 옵션과 장비 수치를 합쳐 {ItemSearchQuery.MaxStatSorts}개까지입니다. 다른 정렬을 빼고 누르세요.";
        System.Windows.Automation.AutomationProperties.SetName(button, $"{name} 정렬");
    }
}
