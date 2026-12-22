using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Poe2PriceChecker.Core.Ninja;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// poe.ninja 화폐류 평균 시세표. 이름 검색, 종류 고르기, 열 눌러 정렬을 지원하고 마지막 정렬을 기억한다.
/// </summary>
public partial class CurrencyTableWindow : Window
{
    /// <summary>정렬할 수 있는 열 (설정 파일에 저장하는 이름).</summary>
    public static readonly string[] SortKeys = ["Exalted", "Divine", "Name", "TypeLabel", "ChangeSort"];

    private const string AllTypes = "전체";

    private static readonly Dictionary<string, string> TypeLabels = new(StringComparer.Ordinal)
    {
        ["Currency"] = "화폐",
        ["Fragments"] = "조각",
        ["Runes"] = "룬",
        ["Essences"] = "에센스",
        ["SoulCores"] = "영혼 핵",
        ["Idols"] = "우상",
        ["Ritual"] = "의식",
        ["Expedition"] = "탐험",
        ["Delirium"] = "환영",
        ["Breach"] = "균열",
        ["Abyss"] = "심연",
        ["UncutGems"] = "미가공 젬",
        ["LineageSupportGems"] = "혈통 젬",
        ["Verisium"] = "베리시움",
    };

    private static readonly Brush UpBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)));
    private static readonly Brush DownBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)));
    private static readonly Brush FlatBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xA8, 0xA2, 0x9E)));

    private readonly List<Row> rows = [];
    private readonly ListCollectionView view;
    private string sortKey;
    private bool descending;

    public CurrencyTableWindow(string sortKey, bool descending)
    {
        InitializeComponent();
        this.sortKey = SortKeys.Contains(sortKey) ? sortKey : "Exalted";
        this.descending = descending;
        view = new ListCollectionView(rows) { Filter = Matches };
        Table.ItemsSource = view;
        TypeCombo.Items.Add(AllTypes);
        TypeCombo.SelectedIndex = 0;
        ApplySort();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
        Loaded += (_, _) => SearchBox.Focus();
        EmptyText.Text = "시세표를 불러오는 중입니다...";
        EmptyText.Visibility = Visibility.Visible;
    }

    /// <summary>사용자가 정렬을 바꿨을 때. (열 이름, 내림차순 여부)</summary>
    public event Action<string, bool>? SortChanged;

    /// <summary>표 내용을 바꾼다. names는 거래소 화폐 id → 한글 이름(카카오) 또는 영어 이름이다.</summary>
    public void SetRows(IReadOnlyList<CurrencyRow> source, Func<string, string> names, DateTimeOffset? fetchedAt, string? league, bool kakao, bool loading)
    {
        rows.Clear();
        foreach (var row in source)
        {
            var name = names(row.Id);
            rows.Add(new Row(row, string.IsNullOrWhiteSpace(name) || name == row.Id ? row.EnglishName : name, TypeLabel(row.Type)));
        }

        var selected = TypeCombo.SelectedItem as string ?? AllTypes;
        TypeCombo.Items.Clear();
        TypeCombo.Items.Add(AllTypes);
        foreach (var label in TypeLabels.Values.Where(label => rows.Any(row => row.TypeLabel == label)))
        {
            TypeCombo.Items.Add(label);
        }

        TypeCombo.SelectedItem = TypeCombo.Items.Contains(selected) ? selected : AllTypes;
        view.Refresh();

        KakaoNotice.Visibility = kakao ? Visibility.Visible : Visibility.Collapsed;
        var age = fetchedAt is { } at ? Age(DateTimeOffset.Now - at) : null;
        SourceText.Text = (age is null ? "poe.ninja 해외 서버 평균" : $"poe.ninja 해외 서버 평균 · {age} 기준")
            + (league is null ? string.Empty : $" · {league}")
            + (loading ? " · 새 시세 받는 중..." : string.Empty);
        UpdateFooter();

        if (rows.Count == 0)
        {
            EmptyText.Text = loading
                ? "시세표를 받는 중입니다. 잠시만 기다려 주세요."
                : $"시세표를 받지 못했습니다. 인터넷 연결을 확인하거나, poe.ninja에 이 리그({league})의 시세가 있는지 확인해 주세요.";
            EmptyText.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyText.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateFooter()
    {
        FooterText.Text = $"{view.Count}개 표시 / 전체 {rows.Count}개 · 열 제목을 누르면 정렬 · 엑잘티드·디바인은 1개 가격 · 7일 변동은 지난 일주일 사이 가격 변화 · Esc로 닫기";
    }

    private bool Matches(object item)
    {
        if (item is not Row row)
        {
            return false;
        }

        if (TypeCombo.SelectedItem is string type && type != AllTypes && row.TypeLabel != type)
        {
            return false;
        }

        var query = SearchBox.Text.Trim();
        return query.Length == 0
            || row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.EnglishName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Name.Replace(" ", string.Empty).Contains(query.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        view.Refresh();
        UpdateFooter();
    }

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (view is null)
        {
            return;
        }

        view.Refresh();
        UpdateFooter();
    }

    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var key = e.Column.SortMemberPath;
        if (!SortKeys.Contains(key))
        {
            return;
        }

        // 같은 열을 다시 누르면 방향을 바꾸고, 새 열은 숫자면 큰 것부터, 글자면 가나다순으로 시작한다.
        descending = key == sortKey ? !descending : key is "Exalted" or "Divine" or "ChangeSort";
        sortKey = key;
        ApplySort();
        SortChanged?.Invoke(sortKey, descending);
    }

    private void ApplySort()
    {
        var direction = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(sortKey, direction));
            if (sortKey != "Exalted")
            {
                view.SortDescriptions.Add(new SortDescription("Exalted", ListSortDirection.Descending));
            }
        }

        foreach (var column in Table.Columns)
        {
            column.SortDirection = column.SortMemberPath == sortKey ? direction : null;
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

    private static string TypeLabel(string type) => TypeLabels.TryGetValue(type, out var label) ? label : type;

    private static string Age(TimeSpan age) => age.TotalMinutes switch
    {
        < 1 => "방금",
        < 60 => $"{(int)age.TotalMinutes}분 전",
        < 60 * 24 => $"{(int)age.TotalHours}시간 전",
        _ => $"{(int)age.TotalDays}일 전",
    };

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>표 한 줄. 정렬 키(Name, TypeLabel, Exalted, Divine, ChangeSort)는 SortKeys와 같아야 한다.</summary>
    public sealed class Row(CurrencyRow source, string name, string typeLabel)
    {
        private ImageSource? icon;
        private bool iconLoaded;

        public string Name { get; } = name;
        public string EnglishName { get; } = source.EnglishName;
        public string TypeLabel { get; } = typeLabel;
        public double Exalted { get; } = source.ExaltedValue;
        public double Divine { get; } = source.DivineValue;
        public double ChangeSort { get; } = source.Change ?? 0;
        public string ExaltedText => Format(Exalted);
        public string DivineText => Format(Divine);

        public string ChangeText => source.Change is { } change
            ? (change > 0 ? "+" : string.Empty) + change.ToString("0.#", CultureInfo.InvariantCulture) + "%"
            : "-";

        public Brush ChangeBrush => source.Change switch
        {
            > 0.5 => UpBrush,
            < -0.5 => DownBrush,
            _ => FlatBrush,
        };

        /// <summary>아이콘은 처음 화면에 보일 때 받는다. 실패하면 비워 둔다.</summary>
        public ImageSource? Icon
        {
            get
            {
                if (!iconLoaded)
                {
                    iconLoaded = true;
                    icon = LoadIcon(source.Icon);
                }

                return icon;
            }
        }

        private static ImageSource? LoadIcon(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            var url = path.StartsWith('/') ? "https://poe.ninja" + path : path;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                return null;
            }

            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = uri;
                image.DecodePixelWidth = 48;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                return image;
            }
            catch (Exception ex) when (ex is UriFormatException or NotSupportedException or System.IO.IOException)
            {
                return null;
            }
        }

        /// <summary>작은 값은 소수점을 더 보여 준다. 예: 1,056 / 12.5 / 0.35 / 0.0006</summary>
        private static string Format(double value) => value switch
        {
            >= 1000 => value.ToString("#,0", CultureInfo.InvariantCulture),
            >= 100 => value.ToString("0", CultureInfo.InvariantCulture),
            >= 10 => value.ToString("0.#", CultureInfo.InvariantCulture),
            >= 1 => value.ToString("0.##", CultureInfo.InvariantCulture),
            >= 0.01 => value.ToString("0.###", CultureInfo.InvariantCulture),
            _ => value.ToString("0.#####", CultureInfo.InvariantCulture),
        };
    }
}
