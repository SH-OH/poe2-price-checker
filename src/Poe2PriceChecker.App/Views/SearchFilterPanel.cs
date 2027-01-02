using System.Windows;
using System.Windows.Controls;
using Poe2PriceChecker.Core.Search;

namespace Poe2PriceChecker.App.Views;

/// <summary>웹 거래소의 나머지 필터(가격, 장비 수치, 요구치, 상태 등)를 적는 칸들.</summary>
public sealed class SearchFilterPanel : StackPanel
{
    private readonly List<(FrameworkElement Root, List<Field> Fields)> sections = [];
    private bool clearing;

    public SearchFilterPanel()
    {
        foreach (var section in TradeFilters.Sections)
        {
            var root = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            root.Children.Add(new TextBlock { Text = section.Label, FontWeight = FontWeights.SemiBold, Foreground = SearchFields.Brush("Gold"), Margin = new Thickness(1, 0, 0, 5) });
            var wrap = new WrapPanel();
            var fields = section.Filters.Select(filter => new Field(filter, OnEdited, () => Submitted?.Invoke())).ToList();
            foreach (var field in fields)
            {
                wrap.Children.Add(field.Root);
            }

            root.Children.Add(wrap);
            Children.Add(root);
            sections.Add((root, fields));
        }
    }

    /// <summary>값이 바뀌었을 때.</summary>
    public event Action? Edited;

    /// <summary>칸에서 Enter를 눌렀을 때.</summary>
    public event Action? Submitted;

    /// <summary>찾는 아이템에 뜻이 없는 칸은 숨긴다. 적어 둔 값은 남아서, 다른 아이템을 찾을 때 다시 쓸 수 있다.</summary>
    /// <param name="category">아이템 분류. 모르면 null이고 모두 보여 준다.</param>
    public void UseCategory(string? category)
    {
        foreach (var (root, fields) in sections)
        {
            foreach (var field in fields)
            {
                field.Root.Visibility = field.Filter.Applies(category) ? Visibility.Visible : Visibility.Collapsed;
            }

            root.Visibility = fields.Any(field => field.Root.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>보이는 칸에 적힌 값. 숫자가 아닌 것이 있으면 <see cref="BadNumberException"/>.</summary>
    public IReadOnlyList<TradeFilterValue> Read() =>
        VisibleFields.Select(field => field.Read()).Where(value => !value.IsEmpty).ToList();

    /// <summary>값이 적혀 있고 정렬에도 쓸 수 있는 장비 수치.</summary>
    public IReadOnlyList<TradeFilter> Sortable => [.. VisibleFields.Where(entry => entry.Filter.CanSort && entry.HasRange).Select(entry => entry.Filter)];

    /// <summary>적힌 필터를 한 줄로 이은 글. 적는 중이라 숫자가 아닌 칸은 건너뛴다.</summary>
    public IReadOnlyList<string> Summaries()
    {
        var lines = new List<string>();
        foreach (var field in VisibleFields)
        {
            try
            {
                if (field.Read() is { IsEmpty: false } value)
                {
                    lines.Add(value.Summary);
                }
            }
            catch (BadNumberException)
            {
                // 검색할 때 알린다.
            }
        }

        return lines;
    }

    /// <summary>고르는 필터의 지금 값. 숨긴 칸이어도 읽는다.</summary>
    public string? Option(TradeFilter filter) => Find(filter).Read().Option;

    /// <summary>고르는 필터 하나의 값을 바꾼다.</summary>
    public void SetOption(TradeFilter filter, string? option) => Find(filter).Fill(new TradeFilterValue(filter) { Option = option });

    private Field Find(TradeFilter filter) => sections.SelectMany(section => section.Fields).Single(field => field.Filter == filter);

    public void Clear() => Fill([]);

    /// <summary>적힌 것을 모두 지우고 이 값들로 채운다.</summary>
    public void Fill(IReadOnlyList<TradeFilterValue> values)
    {
        clearing = true;
        foreach (var field in sections.SelectMany(section => section.Fields))
        {
            field.Clear();
            if (values.FirstOrDefault(value => value.Filter == field.Filter) is { } value)
            {
                field.Fill(value);
            }
        }

        clearing = false;
        Edited?.Invoke();
    }

    private IEnumerable<Field> VisibleFields => sections.SelectMany(section => section.Fields).Where(entry => entry.Root.Visibility == Visibility.Visible);

    private void OnEdited()
    {
        if (!clearing)
        {
            Edited?.Invoke();
        }
    }

    /// <summary>필터 하나의 이름과 입력 칸.</summary>
    private sealed class Field
    {
        private readonly TextBox? min;
        private readonly TextBox? max;
        private readonly TextBox? text;
        private readonly ComboBox? option;

        public Field(TradeFilter filter, Action edited, Action submit)
        {
            Filter = filter;
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            if (filter.Kind == TradeFilterKind.Range)
            {
                line.Children.Add(SearchFields.RangeBoxes(filter.Label, filter.Help, edited, submit, out min, out max));
            }
            else if (filter.Kind == TradeFilterKind.Text)
            {
                text = new TextBox { Width = 160, Height = 26, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = filter.Help };
                System.Windows.Automation.AutomationProperties.SetName(text, filter.Label);
                SearchFields.Watch(text, edited, submit);
                line.Children.Add(text);
            }

            if (filter.Options.Count > 0)
            {
                option = new ComboBox { Width = min is null ? 124 : 184, MinHeight = 26, Height = 26, ToolTip = filter.Help, Margin = new Thickness(min is null ? 0 : 6, 0, 0, 0) };
                System.Windows.Automation.AutomationProperties.SetName(option, min is null ? filter.Label : filter.Label + " 화폐");
                foreach (var entry in filter.Options)
                {
                    option.Items.Add(new ComboBoxItem { Content = entry.Label, Tag = entry.Id });
                }

                option.SelectedIndex = 0;
                option.SelectionChanged += (_, _) => edited();
                line.Children.Add(option);
            }

            var root = new StackPanel { Margin = new Thickness(0, 0, 12, 7) };
            root.Children.Add(new TextBlock { Text = filter.Label, FontSize = 11, Foreground = SearchFields.Brush("Muted"), Margin = new Thickness(1, 0, 0, 3), ToolTip = filter.Help });
            root.Children.Add(line);
            Root = root;
        }

        public TradeFilter Filter { get; }

        public FrameworkElement Root { get; }

        /// <summary>최소나 최대가 적혀 있는지. 적는 중이라 숫자가 아니어도 된다.</summary>
        public bool HasRange => !string.IsNullOrWhiteSpace(min?.Text) || !string.IsNullOrWhiteSpace(max?.Text);

        public TradeFilterValue Read() => new(Filter)
        {
            Min = min is null ? null : SearchFields.Read(min),
            Max = max is null ? null : SearchFields.Read(max),
            Text = text?.Text,
            Option = option is null ? null : SearchFields.Tag(option),
        };

        public void Fill(TradeFilterValue value)
        {
            SearchFields.Write(min, value.Min);
            SearchFields.Write(max, value.Max);
            if (text is not null)
            {
                text.Text = value.Text ?? string.Empty;
            }

            if (option is not null)
            {
                SearchFields.Select(option, value.Option);
            }
        }

        public void Clear()
        {
            min?.Clear();
            max?.Clear();
            text?.Clear();
            if (option is not null)
            {
                option.SelectedIndex = 0;
            }
        }
    }
}
