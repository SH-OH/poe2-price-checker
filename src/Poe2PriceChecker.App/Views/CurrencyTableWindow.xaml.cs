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
        ["Forgemarks"] = "제련 재료",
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

    /// <summary>"카카오 서버" / "해외 서버"를 눌렀을 때. kakao가 true면 카카오.</summary>
    public event Action<bool>? SourceChanged;

    /// <summary>"카카오 시세 받기"를 눌렀을 때.</summary>
    public event Action? CollectRequested;

    /// <summary>표 내용을 바꾼다.</summary>
    public void SetContent(TableContent content)
    {
        rows.Clear();
        rows.AddRange(content.Rows);

        var selected = TypeCombo.SelectedItem as string ?? AllTypes;
        TypeCombo.Items.Clear();
        TypeCombo.Items.Add(AllTypes);
        foreach (var label in TypeLabels.Values.Where(label => rows.Any(row => row.TypeLabel == label)))
        {
            TypeCombo.Items.Add(label);
        }

        TypeCombo.SelectedItem = TypeCombo.Items.Contains(selected) ? selected : AllTypes;
        view.Refresh();

        SourcePanel.Visibility = content.ShowSourceToggle ? Visibility.Visible : Visibility.Collapsed;
        CollectButton.Visibility = content.KakaoMode ? Visibility.Visible : Visibility.Collapsed;
        KakaoInfo.Visibility = content.KakaoMode ? Visibility.Visible : Visibility.Collapsed;
        KakaoNotice.Visibility = content.InternationalNotice ? Visibility.Visible : Visibility.Collapsed;
        MarkSource(content.KakaoMode);
        LastColumn.Header = content.LastColumnHeader;
        TrendColumn.Header = content.KakaoMode ? "7일 흐름 (해외)" : "7일 흐름";
        SourceText.Text = content.SourceText;
        UpdateFooter();

        EmptyText.Text = content.EmptyText;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>"카카오 시세 받기" 진행 상황을 보여 준다. status가 null이면 숨긴다.</summary>
    public void SetCollectState(bool running, string? status)
    {
        CollectButton.IsEnabled = !running;
        CollectButton.Content = running ? "받는 중..." : "카카오 시세 받기";
        CollectStatus.Text = status ?? string.Empty;
        CollectStatus.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void MarkSource(bool kakao)
    {
        var accent = (Brush)FindResource("Accent");
        var plain = (Brush)FindResource("PanelRaised");
        KakaoSourceButton.Background = kakao ? accent : plain;
        InternationalSourceButton.Background = kakao ? plain : accent;
    }

    private void OnKakaoSourceClick(object sender, RoutedEventArgs e) => SourceChanged?.Invoke(true);

    private void OnInternationalSourceClick(object sender, RoutedEventArgs e) => SourceChanged?.Invoke(false);

    private void OnCollectClick(object sender, RoutedEventArgs e) => CollectRequested?.Invoke();

    /// <summary>poe.ninja 종류 이름(또는 거래소 분류 id)을 화면용 한글로.</summary>
    public static string TypeLabel(string type) => TypeLabels.TryGetValue(type, out var label) ? label : "화폐";

    public static string Age(TimeSpan age) => age.TotalMinutes switch
    {
        < 1 => "방금",
        < 60 => $"{(int)age.TotalMinutes}분 전",
        < 60 * 24 => $"{(int)age.TotalHours}시간 전",
        _ => $"{(int)age.TotalDays}일 전",
    };

    private void UpdateFooter()
    {
        FooterText.Text = $"{view.Count}개 표시 / 전체 {rows.Count}개 · 열 제목을 누르면 정렬 · 엑잘티드·디바인은 1개 가격 · Esc로 닫기";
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

    /// <summary>마지막 열 한 칸. Tone: 1 오름(초록), -1 내림(빨강), 0 보통.</summary>
    public sealed record LastCell(string Text, double Sort, int Tone, string? Tip);

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>표 한 줄. 정렬 키(Name, TypeLabel, Exalted, Divine, ChangeSort)는 SortKeys와 같아야 한다.</summary>
    /// <param name="Extra">마지막 열. 해외 서버는 7일 변동(%), 카카오 서버는 받은 때.</param>
    /// <param name="Trend">poe.ninja의 7일 흐름(%). 카카오 서버 시세에는 지난 가격이 없어서 두 서버 모두 이것을 그린다.</param>
    public sealed class Row(string name, string englishName, string typeLabel, string? iconPath, double exalted, double? divine, LastCell extra, IReadOnlyList<double>? trend = null)
    {
        private ImageSource? icon;
        private bool iconLoaded;

        public string Name { get; } = name;
        public string EnglishName { get; } = englishName;
        public string TypeLabel { get; } = typeLabel;
        public double Exalted { get; } = exalted;
        public double Divine { get; } = divine ?? 0;
        public double ChangeSort { get; } = extra.Sort;
        public string ExaltedText => Format(Exalted);
        public string DivineText => divine is { } value ? Format(value) : "-";
        public string ChangeText { get; } = extra.Text;
        public string? ChangeTip { get; } = extra.Tip;
        public IReadOnlyList<double>? Trend { get; } = trend;
        public Brush TrendBrush { get; } = ToneBrush(trend is null ? 0 : ToneOf(trend[^1]));
        public string TrendTip { get; } = trend is null
            ? "7일 흐름이 없습니다."
            : $"7일 전 가격(점선)과 견준 변화: {string.Join(" → ", trend.Select(ChangeLabel))} (지금)\npoe.ninja 해외 서버 평균입니다. 선의 높이는 화폐마다 따로 맞췄습니다.";

        public Brush ChangeBrush { get; } = ToneBrush(extra.Tone);

        private static Brush ToneBrush(int tone) => tone switch
        {
            > 0 => UpBrush,
            < 0 => DownBrush,
            _ => FlatBrush,
        };

        private static int ToneOf(double? change) => change switch { > 0.5 => 1, < -0.5 => -1, _ => 0 };

        private static string ChangeLabel(double change) =>
            (change > 0 ? "+" : string.Empty) + change.ToString("0.#", CultureInfo.InvariantCulture) + "%";

        /// <summary>해외 서버(poe.ninja) 한 줄.</summary>
        public static Row International(CurrencyRow source, string name)
        {
            var text = source.Change is { } change ? ChangeLabel(change) : "-";
            return new Row(name, source.EnglishName, CurrencyTableWindow.TypeLabel(source.Type), source.Icon,
                source.ExaltedValue, source.DivineValue, new LastCell(text, source.Change ?? 0, ToneOf(source.Change), "지난 7일 사이 가격 변화"), source.Trend);
        }

        /// <summary>아이콘은 처음 화면에 보일 때 받는다. 실패하면 비워 둔다.</summary>
        public ImageSource? Icon
        {
            get
            {
                if (!iconLoaded)
                {
                    iconLoaded = true;
                    icon = LoadIcon(iconPath);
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

/// <summary>시세표 창에 보여 줄 내용.</summary>
/// <param name="KakaoMode">카카오 서버 시세를 보고 있는지 ("카카오 시세 받기" 버튼과 안내가 보인다).</param>
/// <param name="ShowSourceToggle">카카오 서버/해외 서버 고르기를 보여 줄지 (카카오 서버 설정일 때만).</param>
/// <param name="InternationalNotice">"카카오 서버 시세가 아닙니다" 경고를 보여 줄지.</param>
public sealed record TableContent(
    IReadOnlyList<CurrencyTableWindow.Row> Rows,
    string SourceText,
    bool KakaoMode,
    bool ShowSourceToggle,
    bool InternationalNotice,
    string EmptyText,
    string LastColumnHeader);
