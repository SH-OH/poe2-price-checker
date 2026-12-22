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
        foreach (var preset in Hotkey.Presets)
        {
            HotkeyCombo.Items.Add(preset);
        }

        if (!HotkeyCombo.Items.Contains(settings.Hotkey))
        {
            HotkeyCombo.Items.Add(settings.Hotkey);
        }

        HotkeyCombo.SelectedItem = settings.Hotkey;
        Select(StatusCombo, settings.ListingStatus);
        StatPercentBox.Text = settings.StatMinPercent.ToString(CultureInfo.InvariantCulture);
        ContactBox.Text = settings.Contact ?? string.Empty;
        OnlyGameCheck.IsChecked = settings.OnlyWhenGameFocused;
        AutoSearchRareCheck.IsChecked = settings.AutoSearchRareAndMagic;
        AdvancedCopyCheck.IsChecked = settings.AdvancedCopy;
        Select(PositionCombo, settings.PopupPosition.ToString());

        Loaded += async (_, _) =>
        {
            if (string.IsNullOrEmpty(settings.League))
            {
                await LoadLeaguesAsync();
            }
        };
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
        var hotkeyText = HotkeyCombo.SelectedItem as string ?? HotkeyCombo.Text;
        if (!Hotkey.TryParse(hotkeyText, out var hotkey))
        {
            MessageText.Text = "단축키를 알아볼 수 없습니다.";
            return;
        }

        if (hotkey.UsesMovementKey)
        {
            MessageText.Text = "W, A, S, D는 이동 키라서 단축키로 쓸 수 없습니다. 예: Alt+Z";
            return;
        }

        if (hotkey == Hotkey.CurrencyTable)
        {
            MessageText.Text = "F3은 화폐 시세표 단축키라서 시세 확인 단축키로 쓸 수 없습니다. 예: Alt+Z";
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
