using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Poe2PriceChecker.App.Native;
using Poe2PriceChecker.App.Views;
using Poe2PriceChecker.Core.Builds;
using Forms = System.Windows.Forms;

namespace Poe2PriceChecker.App;

/// <summary>
/// 트레이에 상주하는 프로그램. 단축키를 누르면 마우스 아래 아이템의 시세를 보여 준다.
/// </summary>
public partial class App : Application
{
    private Mutex? singleInstance;
    private AppUpdater? updater;
    private Forms.ToolStripMenuItem? updateItem;

    /// <summary>단축키가 있는 트레이 메뉴 항목과 그 단축키.</summary>
    private (Forms.ToolStripMenuItem Item, Func<string> Key)[] menuHotkeys = [];
    private Forms.NotifyIcon? tray;
    private HotkeyManager? hotkeys;
    private PriceCheckController? controller;
    private GameLauncher? launcher;
    private TradeLogin? tradeLogin;
    private BuildCatalogClient? builds;
    private BuildSeenStore? seenBuilds;
    private BuildWindow? buildWindow;
    private bool diagnosing;
    private AppSettings settings = new();
    private readonly List<int> hotkeyIds = [];

    public static string Version { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>거래소와 poe.ninja에 보내는 프로그램 정보.</summary>
    public static string UserAgent(string? contact) =>
        string.IsNullOrWhiteSpace(contact)
            ? $"Poe2PriceChecker/{Version}"
            : $"Poe2PriceChecker/{Version} (contact: {contact.Trim()})";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        singleInstance = new Mutex(initiallyOwned: true, "Poe2PriceChecker.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("POE2 시세 확인이 이미 실행 중입니다. 작업 표시줄 오른쪽 트레이 아이콘을 확인하세요.", "POE2 시세 확인");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        Log.Write($"시작 {Version}, {Environment.OSVersion}, 관리자 권한: {Elevation.Describe(Elevation.OfCurrentProcess())}, 키보드 배열: 0x{(long)NativeMethods.GetKeyboardLayout(0):X}");

        AppUpdater.CleanUpPreviousUpdate();
        settings = SettingsStore.Load();
        hotkeys = new HotkeyManager();
        tradeLogin = new TradeLogin(GameLauncher.KakaoLoginFolder, message => tray?.ShowBalloonTip(5000, "POE2 시세 확인", message, Forms.ToolTipIcon.Info));
        controller = new PriceCheckController(hotkeys, UpdateSettings, tradeLogin);
        controller.Apply(settings);
        CreateTray();

        if (string.IsNullOrEmpty(settings.League))
        {
            // 처음 실행: 서버와 리그부터 고른다.
            OpenSettings();
        }
        else
        {
            RegisterHotkeys();
        }

        tray!.ShowBalloonTip(4000, "POE2 시세 확인", $"아이템에 마우스를 올리고 {settings.Hotkey}: 시세 확인\n{settings.TableHotkey}: 화폐 시세표, {settings.BuildHotkey}: 빌드 찾기, {settings.SearchHotkey}: 거래소 검색, {settings.ValuableHotkey}: 비싼 아이템, {settings.RewardHotkey}: 보상 고르기", Forms.ToolTipIcon.Info);

        ApplyTradeLogin();
        updater = new AppUpdater(UserAgent(settings.Contact));
        if (settings.CheckForUpdates)
        {
            _ = CheckForUpdateAsync(quiet: true, delay: TimeSpan.FromSeconds(10));
        }

        Dispatcher.BeginInvoke(PreloadPriceWindow, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>거래소 로그인을 설정에 맞춘다. 카카오 거래소에서만 쓴다.</summary>
    private async void ApplyTradeLogin()
    {
        try
        {
            await (tradeLogin?.ApplyAsync(settings is { UseTradeLogin: true, Server: Core.GameServer.Kakao }) ?? Task.CompletedTask);
        }
        catch (Exception ex)
        {
            // 로그인하지 못해도 로그인 없는 검색은 된다.
            Log.Write($"[거래소 로그인] 준비 실패: {ex}");
        }
    }

    /// <summary>"게임 실행"과 설정이 함께 쓴다. 카카오 로그인을 지울 때는 같은 폴더를 쓰는 거래소 로그인도 끈다.</summary>
    private GameLauncher Launcher()
    {
        if (launcher is null)
        {
            launcher = new GameLauncher(message => tray?.ShowBalloonTip(3000, "POE2 시세 확인", message, Forms.ToolTipIcon.Info));
            launcher.ClearingLogin += () => tradeLogin?.Stop();
        }

        return launcher;
    }

    private static void PreloadPriceWindow()
    {
        var watch = Stopwatch.StartNew();
        try
        {
            PriceWindow.Preload();
            Log.Write($"[준비] 시세 창 미리 만듦 ({watch.ElapsedMilliseconds}ms)");
        }
        catch (Exception ex)
        {
            // 미리 만들지 못해도 단축키를 누를 때 만든다.
            Log.Write($"[준비] 시세 창을 미리 만들지 못함: {ex}");
        }
    }

    /// <summary>새 버전을 확인한다. 있으면 트레이 메뉴의 업데이트 항목을 바꾸고 알린다. quiet면 최신일 때 알리지 않는다.</summary>
    private async Task CheckForUpdateAsync(bool quiet, TimeSpan delay = default)
    {
        if (updater is null)
        {
            return;
        }

        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay);
        }

        var update = await updater.CheckAsync();
        if (update is null)
        {
            if (!quiet)
            {
                tray?.ShowBalloonTip(3000, "POE2 시세 확인", $"최신 버전(v{Version})을 쓰고 있어요.", Forms.ToolTipIcon.Info);
            }

            return;
        }

        if (updateItem is not null)
        {
            updateItem.Text = $"{update.Tag}(으)로 업데이트";
            updateItem.Font = new System.Drawing.Font(updateItem.Font, System.Drawing.FontStyle.Bold);
        }

        tray?.ShowBalloonTip(6000, "POE2 시세 확인 업데이트",
            $"새 버전 {update.Tag}이(가) 있어요. 이 알림이나 트레이 메뉴의 '업데이트'를 누르세요.", Forms.ToolTipIcon.Info);
    }

    /// <summary>트레이의 업데이트 항목이나 알림을 눌렀을 때.</summary>
    private async Task OnUpdateClickAsync()
    {
        if (updater is null)
        {
            return;
        }

        if (updater.Available is not { } update)
        {
            await CheckForUpdateAsync(quiet: false);
            return;
        }

        if (await updater.ConfirmAndPrepareAsync(update, message => tray?.ShowBalloonTip(3000, "POE2 시세 확인 업데이트", message, Forms.ToolTipIcon.Info)))
        {
            Shutdown();
        }
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        var launch = new Forms.ToolStripMenuItem("게임 실행", null, (_, _) => LaunchGame());
        launch.Font = new System.Drawing.Font(launch.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(launch);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menuHotkeys =
        [
            (new Forms.ToolStripMenuItem("거래소 검색", null, async (_, _) => await OpenSearchAsync()), () => settings.SearchHotkey),
            (new Forms.ToolStripMenuItem("화폐 시세표", null, async (_, _) => await OpenCurrencyTableAsync()), () => settings.TableHotkey),
            (new Forms.ToolStripMenuItem("비싼 아이템", null, async (_, _) => await OpenValuablesAsync()), () => settings.ValuableHotkey),
            (new Forms.ToolStripMenuItem("빌드 찾기", null, (_, _) => OpenBuilds()), () => settings.BuildHotkey),
        ];
        foreach (var (item, _) in menuHotkeys)
        {
            menu.Items.Add(item);
        }

        // 설정에서 단축키를 바꿔도 메뉴를 열 때마다 지금 키를 보여 준다.
        menu.Opening += (_, _) =>
        {
            foreach (var (item, key) in menuHotkeys)
            {
                item.ShortcutKeyDisplayString = key();
            }
        };
        menu.Items.Add("보상 목록 자리 고르기", null, (_, _) => controller?.ChooseRewardAreaNext());
        menu.Items.Add("설정...", null, (_, _) => OpenSettings());
        menu.Items.Add("아이템 목록과 시세표 새로 받기", null, async (_, _) => await RefreshDataAsync());
        menu.Items.Add("오류 기록 폴더 열기", null, (_, _) => OpenLogFolder());
        updateItem = new Forms.ToolStripMenuItem("업데이트 확인", null, async (_, _) => await OnUpdateClickAsync());
        menu.Items.Add(updateItem);
        menu.Items.Add("거래소 속도 진단", null, async (_, _) => await RunDiagnosticsAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => Shutdown());

        tray = new Forms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = $"POE2 시세 확인 {Version}",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.DoubleClick += (_, _) => OpenSettings();
        tray.BalloonTipClicked += async (_, _) =>
        {
            if (updater?.Available is not null)
            {
                await OnUpdateClickAsync();
            }
        };
    }

    /// <summary>프로그램 아이콘(돋보기 속 금빛 오브)을 트레이 크기로 읽는다. 없으면 윈도우 기본 아이콘.</summary>
    private static System.Drawing.Icon LoadTrayIcon()
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream("Poe2PriceChecker.app.ico");
        return stream is null
            ? System.Drawing.SystemIcons.Application
            : new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    /// <summary>설정에 저장된 단축키를 모두 다시 건다. 다른 프로그램이 쓰는 키는 한꺼번에 알린다.</summary>
    private void RegisterHotkeys()
    {
        if (hotkeys is null || controller is null)
        {
            return;
        }

        UnregisterHotkeys();
        (string Name, string Saved, Hotkey Fallback, Action Run)[] all =
        [
            ("시세 확인", settings.Hotkey, Hotkey.Default, () => _ = controller.OnHotkeyAsync()),
            ("화폐 시세표", settings.TableHotkey, Hotkey.CurrencyTable, () => _ = controller.OnCurrencyTableHotkeyAsync()),
            ("빌드 찾기", settings.BuildHotkey, Hotkey.Builds, OnBuildHotkey),
            ("거래소 검색", settings.SearchHotkey, Hotkey.Search, () => _ = controller.OnSearchHotkeyAsync()),
            ("비싼 아이템", settings.ValuableHotkey, Hotkey.Valuables, () => _ = controller.OnValuablesHotkeyAsync()),
            ("보상 고르기", settings.RewardHotkey, Hotkey.Rewards, () => _ = controller.OnRewardHotkeyAsync()),
        ];
        var failed = new List<string>();
        foreach (var (name, saved, fallback, run) in all)
        {
            var hotkey = Hotkey.TryParse(saved, out var parsed) ? parsed : fallback;
            try
            {
                hotkeyIds.Add(hotkeys.Register(hotkey, run));
            }
            catch (InvalidOperationException ex)
            {
                Log.Write($"[단축키] {name}({hotkey}) 등록 실패: {ex.Message}");
                failed.Add($"{name}: {hotkey}");
            }
        }

        if (failed.Count > 0)
        {
            tray?.ShowBalloonTip(6000, "쓸 수 없는 단축키가 있습니다",
                $"{string.Join(", ", failed)}\n다른 프로그램이 이미 쓰고 있습니다. 설정에서 다른 키로 바꿔 주세요.", Forms.ToolTipIcon.Warning);
        }
    }

    private void UnregisterHotkeys()
    {
        foreach (var id in hotkeyIds)
        {
            hotkeys?.Unregister(id);
        }

        hotkeyIds.Clear();
    }

    private void LaunchGame()
    {
        try
        {
            Launcher().Launch(settings.Server);
        }
        catch (Exception ex)
        {
            Log.Write($"[게임 실행] 실패: {ex}");
            Views.KakaoLaunchWindow.OpenOfficialSite();
        }
    }

    private async Task OpenCurrencyTableAsync()
    {
        if (controller is null)
        {
            return;
        }

        try
        {
            await controller.OpenCurrencyTableAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"[시세표] 창을 열지 못함: {ex}");
        }
    }

    private async Task OpenSearchAsync()
    {
        if (controller is null)
        {
            return;
        }

        try
        {
            await controller.OpenSearchAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"[거래소 검색] 창을 열지 못함: {ex}");
        }
    }

    private async Task OpenValuablesAsync()
    {
        if (controller is null)
        {
            return;
        }

        try
        {
            await controller.OpenValuablesAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"[비싼 아이템] 창을 열지 못함: {ex}");
        }
    }

    /// <summary>
    /// 빌드 찾기 단축키를 눌렀을 때. 창이 앞에 있으면 닫고, 아니면 연다.
    /// 화폐 시세표처럼 "POE2 창이 앞에 있을 때만" 설정을 따른다.
    /// </summary>
    private void OnBuildHotkey()
    {
        if (buildWindow is { IsActive: true } open)
        {
            open.Close();
            return;
        }

        var ours = Windows.OfType<Window>().Any(window => window.IsActive);
        if (settings.OnlyWhenGameFocused && !ours && !GameWindow.IsForeground())
        {
            Log.Write($"[단축키] 빌드 찾기: 앞 창이 POE2가 아니라 무시: {GameWindow.Describe().Summary}");
            return;
        }

        OpenBuilds();
    }

    /// <summary>빌드 찾기 창을 연다. 이미 열려 있으면 앞으로 가져온다.</summary>
    private void OpenBuilds()
    {
        try
        {
            if (buildWindow is null)
            {
                builds ??= new BuildCatalogClient(UserAgent(settings.Contact), AppPaths.CacheDirectory, log: Log.Write);
                seenBuilds ??= new BuildSeenStore(Path.Combine(AppPaths.DataDirectory, "builds-seen.json"), Log.Write, BuildCatalog.FirstRevision);
                buildWindow = new BuildWindow(builds, seenBuilds, settings.BuildCharacters, settings.BuildCharacterId, settings.BuildFolded, settings.BuildAlt)
                {
                    RememberPlace = (window, key) => WindowMemory.Attach(window, key, settings, UpdateSettings),
                };
                buildWindow.CharactersChanged += (characters, id) => UpdateSettings(saved =>
                {
                    saved.BuildCharacters = characters;
                    saved.BuildCharacterId = id;
                });
                buildWindow.FoldedChanged += folded => UpdateSettings(saved => saved.BuildFolded = folded);
                buildWindow.AltViewChanged += view => UpdateSettings(saved => saved.BuildAlt = view);
                buildWindow.PriceRequested += (price, maxLevel) => _ = controller?.ShowBuildPriceAsync(price, maxLevel);
                buildWindow.Closed += (_, _) => buildWindow = null;
                WindowMemory.Attach(buildWindow, "Builds", settings, UpdateSettings, () => buildWindow?.WidePlace);
                buildWindow.Show();
            }

            buildWindow.Activate();
        }
        catch (Exception ex)
        {
            Log.Write($"[빌드] 창을 열지 못함: {ex}");
        }
    }

    /// <summary>시세표에서 바꾼 정렬, 고른 서버를 설정 파일에 저장해 다음에 열 때 그대로 보여 준다.</summary>
    private void UpdateSettings(Action<AppSettings> change)
    {
        change(settings);
        try
        {
            SettingsStore.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"[설정] 저장 실패: {ex.Message}");
        }
    }

    private void OpenSettings()
    {
        // 설정 창에서 단축키를 새로 누를 때 지금 단축키가 가로채지 않게 잠시 풀어 둔다. 창을 닫으면 다시 건다.
        UnregisterHotkeys();

        var window = new SettingsWindow(settings, Launcher(), tradeLogin!);
        if (window.ShowDialog() == true && window.Result is { } updated)
        {
            settings = updated;
            SettingsStore.Save(settings);
            controller?.Apply(settings);
            Log.Write($"설정 저장: 거래소 로그인 {(settings.UseTradeLogin ? "씀" : "안 씀")}, 서버 {settings.Server}, 리그 {settings.League}, 단축키 {settings.Hotkey}, {settings.TableHotkey}, {settings.BuildHotkey}, {settings.SearchHotkey}, {settings.ValuableHotkey}, {settings.RewardHotkey}");
        }

        // 저장하지 않고 닫았어도, 로그인해 보려고 띄운 브라우저는 설정에 맞춰 끈다.
        ApplyTradeLogin();

        if (!string.IsNullOrEmpty(settings.League))
        {
            RegisterHotkeys();
        }
    }

    private async Task RefreshDataAsync()
    {
        if (controller is null)
        {
            return;
        }

        try
        {
            await controller.RefreshDataAsync();
            tray?.ShowBalloonTip(3000, "POE2 시세 확인", "아이템 목록과 시세표를 새로 받았습니다.", Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Write($"데이터 새로 받기 실패: {ex}");
            tray?.ShowBalloonTip(3000, "POE2 시세 확인", $"아이템 목록과 시세표를 받지 못했습니다: {ex.Message}", Forms.ToolTipIcon.Warning);
        }
    }

    private async Task RunDiagnosticsAsync()
    {
        if (controller is null || diagnosing)
        {
            return;
        }

        diagnosing = true;
        tray?.ShowBalloonTip(3000, "POE2 시세 확인", "거래소 속도를 재고 있습니다. 1~3분 걸릴 수 있습니다.", Forms.ToolTipIcon.Info);
        try
        {
            var results = await controller.RunDiagnosticsAsync();
            var lines = results.Select(result =>
                $"{result.Variant}\n   {result.Request}: {(result.Status is { } status ? status.ToString() : "실패")}, {result.Milliseconds / 1000.0:0.0}초");
            MessageBox.Show(
                "거래소 속도 진단 결과입니다. 자세한 내용은 log.txt에 남겼습니다.\n\n" + string.Join("\n", lines),
                "POE2 시세 확인 - 속도 진단");
        }
        catch (Exception ex)
        {
            Log.Write($"속도 진단 실패: {ex}");
            MessageBox.Show($"속도 진단 중 오류가 났습니다: {ex.Message}", "POE2 시세 확인");
        }
        finally
        {
            diagnosing = false;
        }
    }

    private static void OpenLogFolder()
    {
        System.IO.Directory.CreateDirectory(AppPaths.DataDirectory);
        Process.Start(new ProcessStartInfo(AppPaths.DataDirectory) { UseShellExecute = true });
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Write($"처리하지 못한 오류: {e.Exception}");
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        controller?.Dispose();
        tradeLogin?.Dispose();
        builds?.Dispose();
        hotkeys?.Dispose();
        updater?.Dispose();
        if (tray is not null)
        {
            tray.Visible = false;
            tray.Dispose();
        }

        singleInstance?.Dispose();
        base.OnExit(e);
    }
}
