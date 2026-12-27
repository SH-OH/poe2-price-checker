using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.App.Views;

/// <summary>숫자가 아닌 것이 적힌 칸. 검색하지 않고 그 칸으로 돌아가 고치게 한다.</summary>
internal sealed class BadNumberException(TextBox box) : Exception
{
    public TextBox Box => box;
}

/// <summary>거래소 검색 창의 입력 칸을 만들고 읽는 도우미.</summary>
internal static class SearchFields
{
    /// <summary>비어 있으면 null. 숫자가 아니면 <see cref="BadNumberException"/>.</summary>
    public static double? Read(TextBox box)
    {
        var text = box.Text.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && Math.Abs(value) < 1_000_000_000
            ? value
            : throw new BadNumberException(box);
    }

    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    public static TextBox NumberBox(string name, string? help, Action edited, Action submit)
    {
        var box = new TextBox
        {
            Width = 54,
            Height = 26,
            VerticalContentAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            ToolTip = help,
        };
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        Watch(box, edited, submit);
        return box;
    }

    public static void Watch(TextBox box, Action edited, Action submit)
    {
        box.TextChanged += (_, _) => edited();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                submit();
            }
        };
    }

    /// <summary>"최소 ~ 최대" 두 칸.</summary>
    public static StackPanel RangeBoxes(string name, string? help, Action edited, Action submit, out TextBox min, out TextBox max)
    {
        min = NumberBox(name + " 최소", Join("최소: 이 값 이상만 찾습니다. 비우면 제한이 없습니다.", help), edited, submit);
        max = NumberBox(name + " 최대", Join("최대: 이 값 이하만 찾습니다. 비우면 제한이 없습니다.", help), edited, submit);
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(min);
        line.Children.Add(new TextBlock { Text = "~", Foreground = Brush("Faint"), Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(max);
        return line;

        static string Join(string text, string? more) => more is null ? text : $"{text}\n{more}";
    }

    /// <summary>칸에 수치를 적는다. null이면 비운다.</summary>
    public static void Write(TextBox? box, double? value)
    {
        if (box is not null)
        {
            box.Text = value is { } number ? ModCondition.Number(number) : string.Empty;
        }
    }

    /// <summary>Tag가 이 값인 항목을 고른다. 그런 항목이 없으면 첫 항목(조건 없음)이다.</summary>
    public static void Select(ComboBox combo, string? tag) =>
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == tag) ?? combo.Items[0];

    public static string? Tag(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string;
}
