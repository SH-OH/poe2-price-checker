using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Poe2PriceChecker.App.Native;
using Poe2PriceChecker.App.Views;
using Forms = System.Windows.Forms;

namespace Poe2PriceChecker.App;

/// <summary>
/// 트레이에 상주하는 프로그램. 단축키를 누르면 마우스 아래 아이템의 시세를 보여 준다.
/// </summary>
public partial class App : Application
{
    private Mutex? singleInstance;
    private Forms.NotifyIcon? tray;
    private HotkeyManager? hotkeys;
    private PriceCheckController? controller;
    private GameLauncher? launcher;
    private bool diagnosing;
    private AppSettings settings = new();
    private int? hotkeyId;
    private int? tableHotkeyId;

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

        settings = SettingsStore.Load();
        hotkeys = new HotkeyManager();
        controller = new PriceCheckController(hotkeys, UpdateSettings);
        controller.Apply(settings);
        CreateTray();

        if (string.IsNullOrEmpty(settings.League))
        {
            // 처음 실행: 서버와 리그부터 고른다.
            OpenSettings();
        }
        else
        {
            RegisterHotkey();
        }

        tray!.ShowBalloonTip(4000, "POE2 시세 확인", $"게임에서 아이템에 마우스를 올리고 {settings.Hotkey}를 누르세요. 화폐 시세표는 F3.", Forms.ToolTipIcon.Info);
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        var launch = new Forms.ToolStripMenuItem("게임 실행", null, (_, _) => LaunchGame());
        launch.Font = new System.Drawing.Font(launch.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(launch);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("화폐 시세표", null, async (_, _) => await OpenCurrencyTableAsync());
        menu.Items.Add("설정...", null, (_, _) => OpenSettings());
        menu.Items.Add("거래소 데이터 새로 받기", null, async (_, _) => await RefreshDataAsync());
        menu.Items.Add("기록 폴더 열기", null, (_, _) => OpenLogFolder());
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
    }

    /// <summary>프로그램 아이콘(돋보기 속 금빛 오브)을 트레이 크기로 읽는다. 없으면 윈도우 기본 아이콘.</summary>
    private static System.Drawing.Icon LoadTrayIcon()
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream("Poe2PriceChecker.app.ico");
        return stream is null
            ? System.Drawing.SystemIcons.Application
            : new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    private void RegisterHotkey()
    {
        if (hotkeys is null || controller is null)
        {
            return;
        }

        if (hotkeyId is { } previous)
        {
            hotkeys.Unregister(previous);
            hotkeyId = null;
        }

        if (!Hotkey.TryParse(settings.Hotkey, out var hotkey))
        {
            hotkey = Hotkey.Default;
        }

        try
        {
            hotkeyId = hotkeys.Register(hotkey, () => _ = controller.OnHotkeyAsync());
        }
        catch (InvalidOperationException ex)
        {
            Log.Write(ex.Message);
            MessageBox.Show(ex.Message + "\n설정에서 다른 단축키를 고르세요.", "POE2 시세 확인");
        }

        RegisterTableHotkey();
    }

    /// <summary>F3: 화폐 시세표를 연다. 다른 프로그램이 F3을 이미 쓰고 있으면 기록만 남기고 넘어간다(트레이 메뉴로 열 수 있다).</summary>
    private void RegisterTableHotkey()
    {
        if (hotkeys is null || controller is null || tableHotkeyId is not null)
        {
            return;
        }

        try
        {
            tableHotkeyId = hotkeys.Register(Hotkey.CurrencyTable, () => _ = controller.OnCurrencyTableHotkeyAsync());
        }
        catch (InvalidOperationException ex)
        {
            Log.Write($"화폐 시세표 단축키(F3)를 등록하지 못했습니다. 다른 프로그램이 F3을 쓰고 있을 수 있습니다: {ex.Message}");
            tray?.ShowBalloonTip(5000, "화폐 시세표 단축키(F3)를 쓸 수 없습니다", "다른 프로그램이 F3을 쓰고 있습니다. 트레이 메뉴의 '화폐 시세표'로 여세요.", Forms.ToolTipIcon.Warning);
        }
    }

    private void LaunchGame()
    {
        launcher ??= new GameLauncher(message => tray?.ShowBalloonTip(3000, "POE2 시세 확인", message, Forms.ToolTipIcon.Info));
        try
        {
            launcher.Launch(settings.Server);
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
        launcher ??= new GameLauncher(message => tray?.ShowBalloonTip(3000, "POE2 시세 확인", message, Forms.ToolTipIcon.Info));
        // 설정 창에서 단축키를 새로 누를 때 지금 단축키가 가로채지 않게 잠시 풀어 둔다. 창을 닫으면 다시 건다.
        if (hotkeyId is { } current)
        {
            hotkeys?.Unregister(current);
            hotkeyId = null;
        }

        var window = new SettingsWindow(settings, launcher);
        if (window.ShowDialog() == true && window.Result is { } updated)
        {
            settings = updated;
            SettingsStore.Save(settings);
            controller?.Apply(settings);
            Log.Write($"설정 저장: 서버 {settings.Server}, 리그 {settings.League}, 단축키 {settings.Hotkey}");
        }

        if (!string.IsNullOrEmpty(settings.League))
        {
            RegisterHotkey();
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
            tray?.ShowBalloonTip(3000, "POE2 시세 확인", "거래소 데이터를 새로 받았습니다.", Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Write($"데이터 새로 받기 실패: {ex}");
            tray?.ShowBalloonTip(3000, "POE2 시세 확인", $"거래소 데이터를 받지 못했습니다: {ex.Message}", Forms.ToolTipIcon.Warning);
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
        hotkeys?.Dispose();
        if (tray is not null)
        {
            tray.Visible = false;
            tray.Dispose();
        }

        singleInstance?.Dispose();
        base.OnExit(e);
    }
}
