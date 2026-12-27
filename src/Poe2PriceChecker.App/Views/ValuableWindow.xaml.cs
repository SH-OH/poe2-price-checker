using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Poe2PriceChecker.App.Views;

/// <summary>놓치기 쉬운 비싼 아이템 목록. 어떤 조건이면 비싼지, 게임에서 어떻게 알아보는지, 지금 얼마인지를 한 화면에 보여 준다.</summary>
public partial class ValuableWindow : Window
{
    private const string AllGroups = "전체";

    private IReadOnlyList<Row> rows = [];
    private string group = AllGroups;
    private bool collecting;

    public ValuableWindow()
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
        Loaded += (_, _) => SearchBox.Focus();
    }

    /// <summary>"시세 새로 받기"를 눌렀을 때.</summary>
    public event Action? CollectRequested;

    /// <summary>받는 중에 "그만 받기"를 눌렀을 때.</summary>
    public event Action? StopRequested;

    /// <summary>"매물 보기"를 눌렀을 때. 값은 목록의 번호다.</summary>
    public event Action<string>? ListingsRequested;

    /// <summary>목록 한 줄.</summary>
    /// <param name="Id">거래소에서 찾을 수 있는 것의 번호. 화폐 거래소 재료는 null.</param>
    /// <param name="Exalted">가격(엑잘티드). 모르면 null.</param>
    /// <param name="ExaltedPerDivine">디바인 1개가 엑잘티드 몇 개인지. 모르면 null.</param>
    /// <param name="Checked">언제 확인한 가격인지. 예: "3분 전 받음".</param>
    public sealed record Row(string? Id, string Group, string Label, string Condition, string How, double? Exalted, double? ExaltedPerDivine, string Checked);

    public void SetContent(IReadOnlyList<Row> content, string source)
    {
        rows = content;
        SourceText.Text = source;
        if (group != AllGroups && rows.All(row => row.Group != group))
        {
            group = AllGroups;
        }

        ShowGroups();
        ShowRows();
    }

    public void SetCollectState(bool running, string? status)
    {
        collecting = running;
        CollectButton.Content = running ? "그만 받기" : "시세 새로 받기";
        StatusText.Text = status ?? string.Empty;
        StatusPanel.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>1디바인이 넘으면 디바인으로, 아니면 엑잘티드로 쓴다.</summary>
    public static string PriceText(double exalted, double? exaltedPerDivine) =>
        exaltedPerDivine is > 0 && exalted >= exaltedPerDivine
            ? $"{Format(exalted / exaltedPerDivine.Value)} 디바인"
            : $"{Format(exalted)} 엑잘티드";

    private static string Format(double value) =>
        value.ToString(value >= 100 ? "#,0" : value >= 10 ? "0.#" : "0.##", CultureInfo.InvariantCulture);

    private void ShowGroups()
    {
        GroupPanel.Children.Clear();
        foreach (var name in rows.Select(row => row.Group).Distinct().Prepend(AllGroups))
        {
            var button = new Button
            {
                Content = name,
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(0, 0, 6, 0),
                Background = (Brush)FindResource(name == group ? "Accent" : "PanelRaised"),
            };
            button.Click += (_, _) =>
            {
                group = name;
                ShowGroups();
                ShowRows();
            };
            GroupPanel.Children.Add(button);
        }
    }

    private void ShowRows()
    {
        RowsPanel.Children.Clear();
        var words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = rows
            .Where(row => group == AllGroups || row.Group == group)
            .Where(row => words.All(word => $"{row.Group} {row.Label} {row.Condition} {row.How}".Contains(word, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(row => row.Group)
            .ToList();
        foreach (var part in shown)
        {
            RowsPanel.Children.Add(new TextBlock
            {
                Text = part.Key,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("Bronze"),
                Margin = new Thickness(0, 10, 0, 4),
            });
            foreach (var row in part.OrderByDescending(row => row.Exalted ?? 0))
            {
                RowsPanel.Children.Add(BuildRow(row));
            }
        }

        if (shown.Count == 0)
        {
            RowsPanel.Children.Add(new TextBlock
            {
                Text = "맞는 아이템이 없습니다.",
                Foreground = (Brush)FindResource("Muted"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 30, 0, 0),
            });
        }
    }

    private Border BuildRow(Row row)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });

        var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
        title.Inlines.Add(new System.Windows.Documents.Run(row.Label) { FontWeight = FontWeights.SemiBold });
        if (row.Condition.Length > 0)
        {
            title.Inlines.Add(new System.Windows.Documents.Run("  " + row.Condition) { Foreground = (Brush)FindResource("Gold") });
        }

        var what = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        what.Children.Add(title);
        what.Children.Add(new TextBlock
        {
            Text = row.How,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Muted"),
            Margin = new Thickness(0, 2, 0, 0),
        });
        grid.Children.Add(what);

        var price = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        price.Children.Add(new TextBlock
        {
            Text = row.Exalted is { } exalted ? PriceText(exalted, row.ExaltedPerDivine) : "시세 없음",
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource(row.Exalted is null ? "Faint" : "Text"),
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        price.Children.Add(new TextBlock
        {
            Text = row.Checked,
            FontSize = 11,
            Foreground = (Brush)FindResource("Faint"),
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        Grid.SetColumn(price, 1);
        grid.Children.Add(price);

        if (row.Id is { } id)
        {
            var button = new Button
            {
                Content = "매물 보기",
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "이 조건으로 거래소에 올라온 매물을 봅니다.",
            };
            button.Click += (_, _) => ListingsRequested?.Invoke(id);
            Grid.SetColumn(button, 2);
            grid.Children.Add(button);
        }

        return new Border
        {
            Background = (Brush)FindResource("Panel"),
            BorderBrush = (Brush)FindResource("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 4),
            Child = grid,
        };
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowRows();
    }

    private void OnCollectClick(object sender, RoutedEventArgs e)
    {
        if (collecting)
        {
            StopRequested?.Invoke();
        }
        else
        {
            CollectRequested?.Invoke();
        }
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
