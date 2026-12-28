using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Poe2PriceChecker.Core.Search;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 옵션 조건과 그 묶음. 처음에는 "모두 있음" 묶음 하나만 있고, 묶음을 더하면 "이 중 몇 개만"이나 "없어야 함" 조건도 걸 수 있다.
/// 고른 옵션은 테두리가 밝은 묶음에 들어간다.
/// </summary>
public sealed class StatGroupPanel : StackPanel
{
    private static readonly (StatGroupKind Kind, string Label)[] Kinds =
    [
        (StatGroupKind.And, "모두 있어야 함"),
        (StatGroupKind.Count, "이 중 몇 개만 있으면 됨"),
        (StatGroupKind.Not, "하나라도 있으면 뺌"),
        (StatGroupKind.If, "있으면 수치가 맞아야 함"),
    ];

    private readonly List<Group> groups = [];

    private SortOrder order = new();
    private Group active;

    public StatGroupPanel()
    {
        active = Add(StatGroupKind.And);
        order.Changed += PaintSorts;
    }

    public event Action? Edited;
    public event Action? Submitted;

    /// <summary>"정렬"을 눌러 옵션 정렬이 바뀌었다.</summary>
    public event Action? SortsChanged;

    /// <summary>장비 수치와 함께 쓰는 정렬 순서.</summary>
    public SortOrder Order
    {
        get => order;
        set
        {
            order.Changed -= PaintSorts;
            order = value;
            order.Changed += PaintSorts;
            PaintSorts();
        }
    }

    /// <summary>이 옵션의 줄. 정렬 순서를 채울 때 쓴다. 조건에 없으면 null.</summary>
    public object? SortKey(string statId) =>
        groups.Where(group => group.Kind != StatGroupKind.Not).SelectMany(group => group.Rows).FirstOrDefault(row => row.Stat.Is(statId));

    /// <summary>체크된 옵션 조건 수.</summary>
    public int Count => groups.Sum(group => group.Rows.Count(row => row.Use.IsChecked == true));

    /// <summary>새 묶음을 더하고, 다음에 고르는 옵션이 그리로 들어가게 한다.</summary>
    public void AddGroup()
    {
        // 비어 있는 묶음이 이미 있으면 그것을 쓴다. 단, 처음 있는 묶음은 "모두 있음"으로 남겨 둔다.
        active = groups.Skip(1).FirstOrDefault(group => group.Rows.Count == 0) ?? Add(StatGroupKind.Count);
        Refresh();
    }

    /// <summary>이 옵션이 조건에 걸려 있는지. 체크를 푼 조건은 걸리지 않은 것으로 본다.</summary>
    public bool Has(string statId) => groups.Any(group => group.Rows.Any(row => row.Stat.Is(statId) && row.Use.IsChecked == true));

    /// <summary>다음에 고르는 옵션이 들어갈 묶음에 이 옵션이 이미 걸려 있는지.</summary>
    public bool IsInActive(string statId) => active.Rows.Any(row => row.Stat.Is(statId) && row.Use.IsChecked == true);

    /// <summary>모든 묶음에서 이 옵션을 뺀다.</summary>
    public void RemoveStat(string statId) => Remove(groups, statId);

    /// <summary>다음에 고르는 옵션이 들어갈 묶음에서만 이 옵션을 뺀다.</summary>
    public void RemoveFromActive(string statId) => Remove([active], statId);

    /// <summary>이 옵션의 수치 칸으로 간다.</summary>
    public void FocusStat(string statId)
    {
        if (active.Rows.FirstOrDefault(row => row.Stat.Is(statId)) is { } row)
        {
            FocusRange(row.Min, row.Max);
        }
    }

    private void Remove(IReadOnlyList<Group> from, string statId)
    {
        foreach (var group in from)
        {
            foreach (var row in group.Rows.Where(row => row.Stat.Is(statId)).ToList())
            {
                group.Rows.Remove(row);
                group.Lines.Children.Remove(row.Line);
            }
        }

        Refresh();
        OnEdited();
    }

    /// <param name="found">매물의 옵션을 눌러 더할 때, 그 옵션에서 읽은 수치와 범위.</param>
    /// <param name="focus">더한 옵션의 수치 칸으로 갈지. 목록에서 여러 개를 이어서 고를 때는 가지 않는다.</param>
    public void AddStat(StatDefinition stat, string label, string text, ModCondition? found = null, bool focus = true)
    {
        if (active.Rows.FirstOrDefault(row => row.Stat.Is(stat.Id)) is { } existing)
        {
            // 체크를 풀어 둔 조건을 다시 고르면 적어 둔 수치 그대로 되살린다.
            existing.Use.IsChecked = true;
            existing.Caption.Opacity = 1;
            RefreshSorts();
            if (found is not null)
            {
                Fill(existing.Min, existing.Max, found);
            }

            OnEdited();
            if (focus)
            {
                FocusRange(existing.Min, existing.Max);
            }

            return;
        }

        var added = AddRow(active, stat, label, text, found);
        Refresh();
        OnEdited();
        if (focus)
        {
            FocusRange(added.Min, added.Max);
        }
    }

    /// <summary>조건을 모두 지우고 이 묶음들로 채운다. 입력 칸으로 포커스를 옮기지 않는다.</summary>
    /// <param name="find">옵션 번호로 옵션을 찾는다.</param>
    public void Fill(IReadOnlyList<StatGroup> wanted, Func<StatCondition, StatDefinition> find)
    {
        groups.Clear();
        Children.Clear();
        // 더 고르는 옵션이 "이 중 몇 개만" 묶음에 섞이지 않게, "모두 있음" 묶음이 늘 맨 앞에 있게 한다.
        if (wanted is not [{ Kind: StatGroupKind.And }, ..])
        {
            Add(StatGroupKind.And);
        }

        foreach (var entry in wanted)
        {
            var group = Add(entry.Kind);
            SearchFields.Write(group.Need, entry.Min);
            foreach (var condition in entry.Stats)
            {
                var stat = find(condition);
                var row = AddRow(group, stat, ItemSearchIndex.StatCategoryLabel(stat.Category) ?? stat.Category, stat.Text.ReplaceLineEndings(" "), null);
                SearchFields.Write(row.Min, condition.Min);
                SearchFields.Write(row.Max, condition.Max);
            }
        }

        active = groups[0];
        Refresh();
        OnEdited();
    }

    private Row AddRow(Group group, StatDefinition stat, string label, string text, ModCondition? found)
    {
        var line = new DockPanel { Margin = new Thickness(2, 3, 0, 0) };
        var use = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0), ToolTip = "체크를 풀면 이 조건을 잠시 뺍니다." };
        var remove = new Button { Content = "✕", Style = (Style)Application.Current.FindResource("IconButton"), ToolTip = "이 조건 빼기" };
        var range = SearchFields.RangeBoxes(text, "둘 다 비우면 수치와 상관없이 이 옵션이 붙었는지만 봅니다.", OnEdited, () => Submitted?.Invoke(), out var min, out var max);
        range.Margin = new Thickness(8, 0, 2, 0);
        var sort = SortButton.Create();
        sort.Width = 84;
        sort.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(use, Dock.Left);
        DockPanel.SetDock(remove, Dock.Right);
        DockPanel.SetDock(range, Dock.Right);
        line.Children.Add(use);
        line.Children.Add(remove);
        line.Children.Add(range);
        DockPanel.SetDock(sort, Dock.Right);
        line.Children.Add(sort);
        var caption = new TextBlock { Text = $"[{label}] {text}", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (found?.RangeText is { } rolls)
        {
            caption.Inlines.Add(new Run($"  ({rolls})") { Foreground = SearchFields.Brush("Muted"), FontSize = 11.5 });
            caption.ToolTip = "괄호 안은 누른 매물에서 이 옵션이 나올 수 있는 최소치와 최대치입니다.";
        }

        line.Children.Add(caption);
        if (found is not null)
        {
            Fill(min, max, found);
        }

        var row = new Row(stat, use, min, max, line, caption, sort);
        sort.Click += (_, _) =>
        {
            // 최대만 적은 옵션은 낮을수록 좋은 옵션이다. 예: 거래소가 -38로 다루는 "38% 감소".
            order.Next(row, new StatSort(row.Stat, row.Min.Text.Trim().Length > 0 || row.Max.Text.Trim().Length == 0));
            SortsChanged?.Invoke();
        };
        use.Click += (_, _) =>
        {
            caption.Opacity = use.IsChecked == true ? 1 : 0.45;
            RefreshSorts();
            OnEdited();
        };
        remove.Click += (_, _) =>
        {
            group.Rows.Remove(row);
            group.Lines.Children.Remove(line);
            Refresh();
            OnEdited();
        };
        group.Rows.Add(row);
        group.Lines.Children.Add(line);
        return row;
    }

    /// <summary>찾는 데 쓰지 않는 조건의 정렬을 빼고, 줄마다 정렬 순서와 방향을 적는다.</summary>
    private void RefreshSorts()
    {
        order.KeepStats(UsedRows().Contains);
        PaintSorts();
    }

    private HashSet<object> UsedRows() =>
        [.. groups.Where(group => group.Kind != StatGroupKind.Not).SelectMany(group => group.Rows).Where(row => row.Use.IsChecked == true)];

    private void PaintSorts()
    {
        var used = UsedRows();
        foreach (var row in groups.SelectMany(group => group.Rows))
        {
            // 같은 옵션을 두 묶음에 넣었으면 한 번만 정렬한다.
            var repeated = order.Find(row) is null && order.Sorts.Any(sort => sort.Id == row.Stat.Id);
            row.Sort.Visibility = used.Contains(row) ? Visibility.Visible : Visibility.Hidden;
            SortButton.Paint(row.Sort, order, row, row.Stat.Text, isRepeated: repeated);
        }
    }

    private static void Fill(TextBox min, TextBox max, ModCondition found)
    {
        min.Text = found.Min is { } low ? ModCondition.Number(low) : string.Empty;
        max.Text = found.Max is { } high ? ModCondition.Number(high) : string.Empty;
    }

    /// <summary>채워 둔 수치를 바로 고쳐 적을 수 있게 그 칸을 고른다.</summary>
    private static void FocusRange(TextBox min, TextBox max)
    {
        var box = min.Text.Length == 0 && max.Text.Length > 0 ? max : min;
        box.Focus();
        box.SelectAll();
    }

    /// <summary>체크된 조건. 숫자가 아닌 것이 있으면 <see cref="BadNumberException"/>.</summary>
    public IReadOnlyList<StatGroup> Read()
    {
        var result = new List<StatGroup>();
        foreach (var group in groups)
        {
            var stats = group.Rows.Where(row => row.Use.IsChecked == true)
                .Select(row => new StatCondition(row.Stat, SearchFields.Read(row.Min), SearchFields.Read(row.Max))).ToList();
            if (stats.Count > 0)
            {
                var need = group.Kind == StatGroupKind.Count && SearchFields.Read(group.Need) is { } count ? Math.Clamp((int)Math.Ceiling(count), 1, stats.Count) : (int?)null;
                result.Add(new StatGroup(group.Kind, stats, need));
            }
        }

        return result;
    }

    public void Clear() => Fill([], _ => throw new InvalidOperationException());

    private Group Add(StatGroupKind kind)
    {
        var combo = new ComboBox { Width = 190, MinHeight = 26, Height = 26 };
        System.Windows.Automation.AutomationProperties.SetName(combo, "옵션 묶음 방법");
        foreach (var (value, label) in Kinds)
        {
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        }

        combo.SelectedIndex = Array.FindIndex(Kinds, entry => entry.Kind == kind);
        var need = SearchFields.NumberBox("몇 개 이상", "이 묶음에서 몇 개 이상 맞아야 하는지 적습니다. 비우면 1개입니다.", OnEdited, () => Submitted?.Invoke());
        need.Width = 40;
        var needPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        needPanel.Children.Add(need);
        needPanel.Children.Add(new TextBlock { Text = "개 이상", Foreground = SearchFields.Brush("Muted"), Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var remove = new Button { Content = "묶음 빼기", Style = (Style)Application.Current.FindResource("IconButton"), FontSize = 11.5 };
        var header = new DockPanel();
        DockPanel.SetDock(remove, Dock.Right);
        header.Children.Add(remove);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(combo);
        left.Children.Add(needPanel);
        header.Children.Add(left);

        var lines = new StackPanel();
        var hint = new TextBlock { Text = "위 칸에서 옵션을 고르면 이 묶음에 들어갑니다.", FontSize = 11.5, Foreground = SearchFields.Brush("Faint"), Margin = new Thickness(2, 5, 0, 0) };
        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(hint);
        body.Children.Add(lines);
        var root = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 6, 5, 6), Margin = new Thickness(0, 5, 0, 0), Child = body, Background = SearchFields.Brush("Panel") };

        var group = new Group(root, header, hint, lines, combo, need, needPanel, remove);
        root.PreviewMouseDown += (_, _) =>
        {
            active = group;
            Refresh();
        };
        combo.SelectionChanged += (_, _) =>
        {
            Refresh();
            OnEdited();
        };
        remove.Click += (_, _) =>
        {
            groups.Remove(group);
            Children.Remove(root);
            if (active == group)
            {
                active = groups[^1];
            }

            Refresh();
            OnEdited();
        };
        groups.Add(group);
        Children.Add(root);
        active ??= group;
        Refresh();
        return group;
    }

    /// <summary>묶음이 하나뿐이고 비어 있으면 아무것도 보이지 않는다.</summary>
    private void Refresh()
    {
        foreach (var group in groups)
        {
            var several = groups.Count > 1;
            group.Root.Visibility = Show(several || group.Rows.Count > 0);
            group.Hint.Visibility = Show(group.Rows.Count == 0);
            group.NeedPanel.Visibility = Show(group.Kind == StatGroupKind.Count);
            group.Remove.Visibility = Show(several);
            group.Root.BorderBrush = SearchFields.Brush(several && group == active ? "AccentHover" : "Line");
        }

        RefreshSorts();

        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnEdited() => Edited?.Invoke();

    private sealed record Row(StatDefinition Stat, CheckBox Use, TextBox Min, TextBox Max, UIElement Line, TextBlock Caption, Button Sort);

    private sealed record Group(Border Root, DockPanel Header, TextBlock Hint, StackPanel Lines, ComboBox Combo, TextBox Need, StackPanel NeedPanel, Button Remove)
    {
        public List<Row> Rows { get; } = [];

        public StatGroupKind Kind => (StatGroupKind)((ComboBoxItem)Combo.SelectedItem).Tag;
    }
}
