using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Poe2PriceChecker.App.Native;
using Poe2PriceChecker.Core;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.App.Views;

/// <summary>서버, 리그, 단축키 등을 고르는 창.</summary>
public partial class SettingsWindow : Window
{
    private readonly AppSettings settings;

    private readonly GameLauncher launcher;
    private readonly TradeLogin tradeLogin;

    internal SettingsWindow(AppSettings current, GameLauncher launcher, TradeLogin tradeLogin)
    {
        this.launcher = launcher;
        this.tradeLogin = tradeLogin;
        InitializeComponent();
        SourceInitialized += (_, _) => Native.NativeMethods.UseDarkTitleBar(this);
        MaxHeight = SystemParameters.WorkArea.Height;
        settings = current.Clone();

        Select(ServerCombo, settings.Server.ToString());
        LeagueCombo.Text = settings.League ?? string.Empty;
        hotkeyRows =
        [
            new HotkeyRow("시세 확인", PriceHotkeyBox, Hotkey.Default, settings.Hotkey),
            new HotkeyRow("화폐 시세표", TableHotkeyBox, Hotkey.CurrencyTable, settings.TableHotkey),
            new HotkeyRow("빌드 찾기", BuildHotkeyBox, Hotkey.Builds, settings.BuildHotkey),
            new HotkeyRow("거래소 검색", SearchHotkeyBox, Hotkey.Search, settings.SearchHotkey),
            new HotkeyRow("비싼 아이템", ValuableHotkeyBox, Hotkey.Valuables, settings.ValuableHotkey),
            new HotkeyRow("보상 고르기", RewardHotkeyBox, Hotkey.Rewards, settings.RewardHotkey),
        ];
        Select(StatusCombo, settings.ListingStatus);
        StatPercentBox.Text = settings.StatMinPercent.ToString(CultureInfo.InvariantCulture);
        ContactBox.Text = settings.Contact ?? string.Empty;
        OnlyGameCheck.IsChecked = settings.OnlyWhenGameFocused;
        AdvancedCopyCheck.IsChecked = settings.AdvancedCopy;
        CheckUpdatesCheck.IsChecked = settings.CheckForUpdates;
        TradeLoginCheck.IsChecked = settings.UseTradeLogin;
        ShowTradeLogin();
        Select(PositionCombo, settings.PopupPosition.ToString());

        Loaded += async (_, _) =>
        {
            if (string.IsNullOrEmpty(settings.League))
            {
                await LoadLeaguesAsync();
            }
        };
    }

    /// <summary>단축키 칸 하나와, 그 칸에서 고른 키.</summary>
    private sealed class HotkeyRow
    {
        public HotkeyRow(string name, TextBox box, Hotkey standard, string? saved)
        {
            Name = name;
            Box = box;
            Default = standard;
            Choose(Hotkey.TryParse(saved, out var parsed) ? parsed : standard);
        }

        public string Name { get; }
        public TextBox Box { get; }
        public Hotkey Default { get; }
        public Hotkey Chosen { get; private set; }

        public void Choose(Hotkey hotkey)
        {
            Chosen = hotkey;
            Box.Text = hotkey.ToString();
        }
    }

    private readonly HotkeyRow[] hotkeyRows;

    private HotkeyRow RowOf(object sender) =>
        hotkeyRows.First(row => (row.Box.Tag as string) == ((FrameworkElement)sender).Tag as string);

    /// <summary>쓸 수 없는 키이거나 다른 기능이 이미 쓰는 키면 이유를 돌려준다.</summary>
    private string? ProblemFor(HotkeyRow row, Hotkey candidate) =>
        candidate.Problem()
        ?? (hotkeyRows.FirstOrDefault(other => other != row && other.Chosen == candidate) is { } taken
            ? $"'{taken.Name}'에서 쓰고 있습니다. 다른 키를 고르거나 '{taken.Name}' 키를 먼저 바꿔 주세요."
            : null);

    private void OnHotkeyBoxFocus(object sender, RoutedEventArgs e)
    {
        RowOf(sender).Box.Text = "원하는 키를 누르세요...";
        MessageText.Text = string.Empty;
    }

    private void OnHotkeyBoxBlur(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        row.Choose(row.Chosen);
    }

    /// <summary>단축키 칸에서 누른 키를 단축키로 고른다. Ctrl, Alt, Shift만 누른 동안은 기다린다.</summary>
    private void OnHotkeyBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        var row = RowOf(sender);
        var key = e.Key switch
        {
            System.Windows.Input.Key.System => e.SystemKey,
            System.Windows.Input.Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };

        var modifiers = System.Windows.Input.Keyboard.Modifiers;
        if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl or System.Windows.Input.Key.LeftAlt
            or System.Windows.Input.Key.RightAlt or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
            or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin)
        {
            row.Box.Text = new Hotkey(modifiers, System.Windows.Input.Key.None).ToString().Replace("+None", "+...").Replace("None", "...");
            return;
        }

        if (key == System.Windows.Input.Key.Tab && modifiers == System.Windows.Input.ModifierKeys.None)
        {
            // Tab은 다음 칸으로 넘어가는 데 쓴다.
            e.Handled = false;
            return;
        }

        var candidate = new Hotkey(modifiers, key);
        if (ProblemFor(row, candidate) is { } problem)
        {
            MessageText.Text = $"{candidate}: {problem}";
            row.Box.Text = "원하는 키를 누르세요...";
            return;
        }

        row.Choose(candidate);
        MessageText.Text = string.Empty;
    }

    private void OnDefaultHotkeyClick(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (ProblemFor(row, row.Default) is { } problem)
        {
            MessageText.Text = $"{row.Default}: {problem}";
            return;
        }

        row.Choose(row.Default);
        MessageText.Text = string.Empty;
    }

    /// <summary>저장을 누르면 채워진다.</summary>
    public AppSettings? Result { get; private set; }

    private GameServer SelectedServer =>
        Enum.TryParse<GameServer>((ServerCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var server) ? server : GameServer.Kakao;

    private async void OnLoadLeaguesClick(object sender, RoutedEventArgs e) => await LoadLeaguesAsync();

    private void OnServerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            ShowTradeLogin();

            // 서버마다 리그 이름이 다를 수 있어 목록을 새로 받는다.
            LeagueCombo.Items.Clear();
            _ = LoadLeaguesAsync();
        }
    }

    private async Task LoadLeaguesAsync()
    {
        MessageText.Text = "리그 목록을 불러오는 중...";
        try
        {
            using var api = new TradeApiClient(ServerInfo.For(SelectedServer), App.UserAgent(ContactBox.Text), log: Log.Write);
            var leagues = await api.GetLeaguesAsync();
            var previous = LeagueCombo.Text;
            LeagueCombo.Items.Clear();
            foreach (var league in leagues)
            {
                LeagueCombo.Items.Add(league.Id);
            }

            LeagueCombo.Text = leagues.Any(league => league.Id == previous) ? previous : leagues.FirstOrDefault()?.Id ?? previous;
            MessageText.Text = string.Empty;
        }
        catch (TradeApiException ex)
        {
            MessageText.Text = $"리그 목록을 불러오지 못했습니다. 리그 이름을 직접 적어도 됩니다. ({ex.Message})";
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        foreach (var row in hotkeyRows)
        {
            if (ProblemFor(row, row.Chosen) is { } problem)
            {
                MessageText.Text = $"{row.Name} {row.Chosen}: {problem}";
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(LeagueCombo.Text))
        {
            MessageText.Text = "리그를 고르거나 적어 주세요.";
            return;
        }

        if (!int.TryParse(StatPercentBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent) || percent is < 1 or > 100)
        {
            MessageText.Text = "'찾을 옵션 수치'는 1에서 100 사이 숫자로 적어 주세요.";
            return;
        }

        settings.Server = SelectedServer;
        settings.League = LeagueCombo.Text.Trim();
        settings.Hotkey = hotkeyRows[0].Chosen.ToString();
        settings.TableHotkey = hotkeyRows[1].Chosen.ToString();
        settings.BuildHotkey = hotkeyRows[2].Chosen.ToString();
        settings.SearchHotkey = hotkeyRows[3].Chosen.ToString();
        settings.ValuableHotkey = hotkeyRows[4].Chosen.ToString();
        settings.RewardHotkey = hotkeyRows[5].Chosen.ToString();
        settings.ListingStatus = (StatusCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? settings.ListingStatus;
        settings.StatMinPercent = percent;
        settings.Contact = string.IsNullOrWhiteSpace(ContactBox.Text) ? null : ContactBox.Text.Trim();
        settings.OnlyWhenGameFocused = OnlyGameCheck.IsChecked == true;
        settings.AdvancedCopy = AdvancedCopyCheck.IsChecked == true;
        settings.CheckForUpdates = CheckUpdatesCheck.IsChecked == true;
        settings.UseTradeLogin = TradeLoginCheck.IsChecked == true;
        settings.PopupPosition = Enum.TryParse<PopupPosition>((PositionCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var position)
            ? position
            : PopupPosition.Inventory;

        Result = settings;
        DialogResult = true;
    }

    private static void Select(ComboBox combo, string tag)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }

        combo.SelectedIndex = 0;
    }

    /// <summary>거래소 로그인 칸을 지금 상태에 맞춘다. 카카오 거래소에서만 쓰므로 해외를 고르면 숨긴다.</summary>
    private void ShowTradeLogin(string? message = null)
    {
        TradeLoginPanel.Visibility = SelectedServer == GameServer.Kakao ? Visibility.Visible : Visibility.Collapsed;
        TradeLoginText.Text = message ?? tradeLogin.State switch
        {
            TradeLoginState.LoggedIn => "로그인되어 있습니다.",
            TradeLoginState.LoggedOut => "로그인되어 있지 않습니다.",
            _ => "쓰려면 로그인을 눌러 주세요.",
        };
        LogOutButton.Visibility = tradeLogin.State == TradeLoginState.LoggedIn ? Visibility.Visible : Visibility.Collapsed;
        LogInButton.Visibility = tradeLogin.State == TradeLoginState.LoggedIn ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnTradeLogInClick(object sender, RoutedEventArgs e)
    {
        await RunTradeLoginAsync("거래소를 여는 중...", async () =>
        {
            if (await tradeLogin.LogInAsync(this))
            {
                TradeLoginCheck.IsChecked = true;
                return "로그인했습니다. '저장'을 누르면 쓰기 시작합니다.";
            }

            return tradeLogin.RuntimeMissing ? "이 PC에 로그인 화면을 띄우는 구성 요소(Microsoft Edge WebView2)가 없습니다."
                : tradeLogin.State == TradeLoginState.Unknown ? "거래소에 연결하지 못했습니다. 잠시 뒤 다시 눌러 주세요."
                : "로그인을 마치지 않았습니다.";
        });
    }

    private async void OnTradeLogOutClick(object sender, RoutedEventArgs e)
    {
        await RunTradeLoginAsync("로그아웃하는 중...", async () =>
            await tradeLogin.LogOutAsync() ? "거래소에서 로그아웃했습니다." : "로그아웃했는지 확인하지 못했습니다. 다시 눌러 주세요.");
    }

    private async Task RunTradeLoginAsync(string working, Func<Task<string>> run)
    {
        LogInButton.IsEnabled = LogOutButton.IsEnabled = false;
        TradeLoginText.Text = working;
        string message;
        try
        {
            message = await run();
        }
        catch (Exception ex)
        {
            Log.Write($"[거래소 로그인] 실패: {ex}");
            message = "문제가 생겨 마치지 못했습니다. 다시 눌러 주세요.";
        }

        LogInButton.IsEnabled = LogOutButton.IsEnabled = true;
        ShowTradeLogin(message);
    }

    private void OnClearKakaoLoginClick(object sender, RoutedEventArgs e)
    {
        MessageText.Text = launcher.ClearKakaoLogin()
            ? "카카오게임즈와 거래소의 로그인 정보를 지웠어요. 다음에 쓸 때 다시 로그인합니다."
            : "로그인 정보를 지우지 못했어요. 게임 실행 창을 닫고 잠시 뒤 다시 눌러 주세요.";
        ShowTradeLogin();
    }
}
