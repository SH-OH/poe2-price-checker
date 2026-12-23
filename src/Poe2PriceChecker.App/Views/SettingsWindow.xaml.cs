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

    internal SettingsWindow(AppSettings current, GameLauncher launcher)
    {
        this.launcher = launcher;
        InitializeComponent();
        SourceInitialized += (_, _) => Native.NativeMethods.UseDarkTitleBar(this);
        settings = current.Clone();

        Select(ServerCombo, settings.Server.ToString());
        LeagueCombo.Text = settings.League ?? string.Empty;
        chosenHotkey = Hotkey.TryParse(settings.Hotkey, out var saved) ? saved : Hotkey.Default;
        HotkeyBox.Text = chosenHotkey.ToString();
        Select(StatusCombo, settings.ListingStatus);
        StatPercentBox.Text = settings.StatMinPercent.ToString(CultureInfo.InvariantCulture);
        ContactBox.Text = settings.Contact ?? string.Empty;
        OnlyGameCheck.IsChecked = settings.OnlyWhenGameFocused;
        AutoSearchRareCheck.IsChecked = settings.AutoSearchRareAndMagic;
        AdvancedCopyCheck.IsChecked = settings.AdvancedCopy;
        CheckUpdatesCheck.IsChecked = settings.CheckForUpdates;
        Select(PositionCombo, settings.PopupPosition.ToString());

        Loaded += async (_, _) =>
        {
            if (string.IsNullOrEmpty(settings.League))
            {
                await LoadLeaguesAsync();
            }
        };
    }

    /// <summary>단축키 칸에서 고른 키.</summary>
    private Hotkey chosenHotkey;

    private void OnHotkeyBoxFocus(object sender, RoutedEventArgs e)
    {
        HotkeyBox.Text = "원하는 키를 누르세요...";
        MessageText.Text = string.Empty;
    }

    private void OnHotkeyBoxBlur(object sender, RoutedEventArgs e) => HotkeyBox.Text = chosenHotkey.ToString();

    /// <summary>단축키 칸에서 누른 키를 단축키로 고른다. Ctrl, Alt, Shift만 누른 동안은 기다린다.</summary>
    private void OnHotkeyBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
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
            HotkeyBox.Text = new Hotkey(modifiers, System.Windows.Input.Key.None).ToString().Replace("+None", "+...").Replace("None", "...");
            return;
        }

        if (key == System.Windows.Input.Key.Tab && modifiers == System.Windows.Input.ModifierKeys.None)
        {
            // Tab은 다음 칸으로 넘어가는 데 쓴다.
            e.Handled = false;
            return;
        }

        var candidate = new Hotkey(modifiers, key);
        if (candidate.Problem() is { } problem)
        {
            MessageText.Text = $"{candidate}: {problem}";
            HotkeyBox.Text = "원하는 키를 누르세요...";
            return;
        }

        chosenHotkey = candidate;
        HotkeyBox.Text = candidate.ToString();
        MessageText.Text = string.Empty;
    }

    private void OnDefaultHotkeyClick(object sender, RoutedEventArgs e)
    {
        chosenHotkey = Hotkey.Default;
        HotkeyBox.Text = chosenHotkey.ToString();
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
        var hotkey = chosenHotkey;
        if (hotkey.Problem() is { } problem)
        {
            MessageText.Text = $"{hotkey}: {problem}";
            return;
        }

        if (string.IsNullOrWhiteSpace(LeagueCombo.Text))
        {
            MessageText.Text = "리그를 고르거나 적어 주세요.";
            return;
        }

        if (!int.TryParse(StatPercentBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent) || percent is < 1 or > 100)
        {
            MessageText.Text = "옵션 최솟값은 1에서 100 사이 숫자로 적어 주세요.";
            return;
        }

        settings.Server = SelectedServer;
        settings.League = LeagueCombo.Text.Trim();
        settings.Hotkey = hotkey.ToString();
        settings.ListingStatus = (StatusCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? settings.ListingStatus;
        settings.StatMinPercent = percent;
        settings.Contact = string.IsNullOrWhiteSpace(ContactBox.Text) ? null : ContactBox.Text.Trim();
        settings.OnlyWhenGameFocused = OnlyGameCheck.IsChecked == true;
        settings.AutoSearchRareAndMagic = AutoSearchRareCheck.IsChecked == true;
        settings.AdvancedCopy = AdvancedCopyCheck.IsChecked == true;
        settings.CheckForUpdates = CheckUpdatesCheck.IsChecked == true;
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

    private void OnClearKakaoLoginClick(object sender, RoutedEventArgs e)
    {
        MessageText.Text = launcher.ClearKakaoLogin()
            ? "카카오게임즈 로그인 정보를 지웠어요. 다음 게임 실행 때 다시 로그인합니다."
            : "로그인 정보를 지우지 못했어요. 게임 실행 창을 닫고 잠시 뒤 다시 눌러 주세요.";
    }
}
