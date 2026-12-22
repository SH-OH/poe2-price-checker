using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Poe2PriceChecker.Core.Launch;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 카카오 서버 게임 실행 창. 프로그램 안에 카카오게임즈 POE2 공식 사이트를 띄워 GAME START를 대신 누른다.
/// 로그인되어 있으면 작은 안내 창만 보이다가 게임이 켜지면 닫힌다. 로그인, 보안 확인, 점검처럼 사용자가 직접 봐야 하는
/// 화면이 나오면 창을 펼쳐 공식 사이트를 그대로 보여 준다. 비밀번호는 이 프로그램이 읽거나 저장하지 않고,
/// 로그인 상태(쿠키)만 WebView2 폴더에 남는다.
/// </summary>
public partial class KakaoLaunchWindow : Window
{
    /// <summary>스타터를 연 뒤 게임이 켜지기를 기다리는 최대 시간. 패치가 있으면 게임이 늦게 뜰 수 있다.</summary>
    private static readonly TimeSpan StarterTimeout = TimeSpan.FromSeconds(90);

    /// <summary>스타터를 열었는데 이 시간 안에 스타터 프로세스가 보이지 않으면 실패로 본다.</summary>
    private static readonly TimeSpan StarterAppearTimeout = TimeSpan.FromSeconds(20);

    /// <summary>스타터가 꺼진 뒤 이 시간 안에 게임이 보이지 않으면 실패로 본다.</summary>
    /// 보안 확인용 스타터는 1초쯤 돌고 꺼진 뒤, 완료 화면의 게임 시작 버튼을 누르면 다시 열리므로 여유를 둔다.
    private static readonly TimeSpan AfterStarterExitTimeout = TimeSpan.FromSeconds(15);

    /// <summary>사용자가 할 일이 없는데도 이 시간 안에 진행이 없으면 화면을 펼쳐 보여 준다.</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(40);

    /// <summary>GAME START를 누르는 최대 횟수. 로그인 뒤 다시 누르는 것까지 센다.</summary>
    private const int MaxStartRequests = 4;

    private readonly string userDataFolder;
    private readonly List<WebView2> popups = [];
    private CoreWebView2Environment? environment;
    private readonly DispatcherTimer watchdog = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DateTime opened = DateTime.Now;
    private DateTime? starterOpenedAt;
    private DateTime? starterLastSeen;
    private string? starterSeenText;
    private bool reported;
    private bool browserOpened;
    private int navigationCount;
    private string? lastStarterUri;
    private DateTime lastStarterAt;

    /// <summary>로그인 버튼을 대신 누르려고 기다리는 최대 시간. 그 안에 못 누르면 화면을 펼쳐 사용자에게 맡긴다.</summary>
    private static readonly TimeSpan AutoLoginWait = TimeSpan.FromSeconds(10);

    /// <summary>보안 확인 화면이 이 시간 넘게 그대로면 사용자가 할 일이 있는 것으로 보고 펼친다. 보통은 1초 안에 저절로 넘어간다.</summary>
    private static readonly TimeSpan SecurityWait = TimeSpan.FromSeconds(6);
    private bool expanded;
    private bool finished;
    private bool starting;
    private int startRequests;

    public KakaoLaunchWindow(string userDataFolder)
    {
        InitializeComponent();
        this.userDataFolder = userDataFolder;
        SourceInitialized += (_, _) => Native.NativeMethods.UseDarkTitleBar(this);
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) =>
        {
            watchdog.Stop();
            foreach (var popup in popups)
            {
                popup.Dispose();
            }

            popups.Clear();

            Browser.Dispose();
        };
        watchdog.Tick += (_, _) => OnWatchdog();
    }

    /// <summary>게임이 켜졌을 때.</summary>
    public event Action? GameStarted;

    private async Task InitializeAsync()
    {
        try
        {
            environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await Browser.EnsureCoreWebView2Async(environment);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            Log.Write("[게임 실행] WebView2 런타임 없음. 공식 사이트를 브라우저로 엶");
            OpenOfficialSite();
            Problem("이 PC에는 프로그램 안에서 로그인 화면을 띄우는 구성 요소(Microsoft Edge WebView2)가 없어요.",
                "공식 사이트를 브라우저로 열었어요. 로그인하고 GAME START를 눌러 주세요.");
            return;
        }
        catch (Exception ex)
        {
            Log.Write($"[게임 실행] 로그인 화면을 준비하지 못함: {ex}");
            OpenOfficialSite();
            Problem("로그인 화면을 준비하지 못했어요.", "공식 사이트를 브라우저로 열었어요. 로그인하고 GAME START를 눌러 주세요.");
            return;
        }

        var core = Browser.CoreWebView2;
        Hook(core);
        await InstallStartBridgeAsync(core);
        Log.Write("[게임 실행] 카카오게임즈 공식 사이트 여는 중");
        core.Navigate(KakaoLaunchPages.HomeUrl);
        watchdog.Start();
    }

    /// <summary>화면(본 화면이나 팝업) 하나에 이벤트를 단다.</summary>
    private void Hook(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
        core.LaunchingExternalUriScheme += OnLaunchingExternalUriScheme;

        // 스타터 주소는 페이지 이동이 시작될 때 먼저 가로챈다. 브라우저 엔진은 사람이 누르지 않은 상태에서 사이트가
        // 외부 프로그램을 열려고 하면 조용히 막을 수 있고(이때는 LaunchingExternalUriScheme도 오지 않는다),
        // 게임 시작 창처럼 주소를 연 직후 스스로 닫히는 창에서는 그 단계까지 가지 못할 수도 있다.
        core.NavigationStarting += (_, e) => CatchStarterNavigation(e, "페이지");
        core.FrameNavigationStarting += (_, e) => CatchStarterNavigation(e, "프레임");
        _ = WatchConsoleAsync(core);
    }

    /// <summary>
    /// 게임 시작 창이 홈페이지에 보내는 실행 신호를 프로그램도 받게 한다(<see cref="KakaoLaunchPages.StartBridgeScript"/>).
    /// 2026-12-23 기록: 완료 화면 뒤 게임 시작 창이 신호를 보내고 바로 닫히지만, 홈페이지는 스타터를 열지 않았다.
    /// 신호를 받으면 홈페이지와 같은 스타터 주소를 만들어 직접 연다. 홈페이지가 같은 주소를 열어도 한 번만 연다.
    /// </summary>
    private async Task InstallStartBridgeAsync(CoreWebView2 core)
    {
        try
        {
            core.WebMessageReceived += OnWebMessageReceived;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(KakaoLaunchPages.StartBridgeScript);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
        {
            Log.Write($"[게임 실행] 실행 신호 받기를 준비하지 못함: {ex.Message}");
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || source.Host != "pubsvc.kakaogames.com")
        {
            return;
        }

        string json;
        try
        {
            json = e.WebMessageAsJson;
        }
        catch (ArgumentException)
        {
            return;
        }

        if (KakaoLaunchPages.ParseStartSignal(json) is not { } signal)
        {
            return;
        }

        Log.Write($"[게임 실행] 게임 시작 창에서 실행 신호 받음 ({KakaoLaunchPages.DescribeStartSignal(signal)})");
        LaunchStarter(KakaoLaunchPages.BuildStarterUri(signal), "실행 신호");
    }

    /// <summary>페이지나 프레임이 스타터 주소로 이동하려 하면 막고 직접 연다. 다른 외부 주소는 종류만 기록한다.</summary>
    private void CatchStarterNavigation(CoreWebView2NavigationStartingEventArgs e, string where)
    {
        var uri = e.Uri ?? string.Empty;
        if (uri.StartsWith("https:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
            || uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (KakaoLaunchPages.IsStarterUri(uri))
        {
            e.Cancel = true;
            LaunchStarter(uri, $"{where} 이동");
            return;
        }

        Log.Write($"[게임 실행] {where} 이동 (외부 주소 {uri.Split(':')[0]}, 그대로 둠)");
    }

    /// <summary>
    /// 페이지 안의 오류와 경고를 기록에 남긴다(카카오게임즈 화면만, 200자까지, 긴 토큰은 가림).
    /// 브라우저 엔진이 외부 프로그램 실행을 막으면 여기에 "Not allowed to launch" 같은 메시지가 남는다.
    /// </summary>
    private async Task WatchConsoleAsync(CoreWebView2 core)
    {
        try
        {
            core.GetDevToolsProtocolEventReceiver("Log.entryAdded").DevToolsProtocolEventReceived += (_, e) =>
                LogConsole(core, e.ParameterObjectAsJson, "entry");
            core.GetDevToolsProtocolEventReceiver("Runtime.consoleAPICalled").DevToolsProtocolEventReceived += (_, e) =>
                LogConsole(core, e.ParameterObjectAsJson, "console");
            core.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown").DevToolsProtocolEventReceived += (_, e) =>
                LogConsole(core, e.ParameterObjectAsJson, "exception");
            await core.CallDevToolsProtocolMethodAsync("Log.enable", "{}");
            await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
        {
            Log.Write($"[게임 실행] 페이지 메시지 기록을 켜지 못함: {ex.Message}");
        }
    }

    private void LogConsole(CoreWebView2 core, string json, string kind)
    {
        try
        {
            if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var page) || !page.Host.EndsWith("kakaogames.com", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var line = KakaoLaunchPages.DescribeConsoleEvent(json, kind);
            if (line is not null && !KakaoLaunchPages.IsNoisyConsoleLine(line))
            {
                Log.Write($"[게임 실행] 페이지 메시지 {page.Host}{page.AbsolutePath}: {line}");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
        {
            // 창이 닫힌 뒤에 온 메시지는 버린다.
        }
    }

    private async void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (finished || sender is not CoreWebView2 core || !Uri.TryCreate(core.Source, UriKind.Absolute, out var uri))
        {
            return;
        }

        var page = KakaoLaunchPages.Classify(uri);
        var navigation = ++navigationCount;
        var where = ReferenceEquals(core, Browser.CoreWebView2) ? string.Empty : $" [팝업 {popups.Count}]";
        Log.Write($"[게임 실행] 페이지{where} {uri.Host}{uri.AbsolutePath} ({page}, {(e.IsSuccess ? "성공" : e.WebErrorStatus.ToString())})");

        if (!e.IsSuccess)
        {
            if (e.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted)
            {
                return;
            }

            Problem("카카오게임즈 사이트에 연결하지 못했어요.",
                "인터넷 연결을 확인한 뒤 다시 눌러 주세요. 계속 안 되면 '공식 사이트 열기'로 브라우저에서 실행할 수 있어요.");
            return;
        }

        switch (page)
        {
            case KakaoPage.Inspection:
                Expand("지금 카카오게임즈 점검 중이에요.", "점검이 끝난 뒤 다시 실행해 주세요.");
                break;
            case KakaoPage.Login:
                // 카카오 계정이 기억돼 있으면 로그인 버튼과 계정 선택을 대신 누르고, 화면은 띄우지 않는다.
                if (!await TryAutoLoginAsync(core, navigation))
                {
                    Expand("카카오게임즈에 로그인해 주세요.",
                        "아래 공식 로그인 화면에서 로그인하면 바로 게임을 켭니다. '로그인 상태 유지'를 켜 두면 다음부터는 이 화면이 뜨지 않아요. 비밀번호는 이 프로그램이 저장하지 않아요.");
                }

                break;
            case KakaoPage.Launcher when uri.Host == "pubsvc.kakaogames.com":
                // 게임 시작 창의 "로그인 하시겠습니까?" 확인을 대신 누른다. 확인 창이 없으면 아무것도 하지 않는다.
                await TryAutoLoginAsync(core, navigation);
                break;
            case KakaoPage.Security:
                // 보안 확인은 대개 확인 버튼 하나로 끝난다. 대신 누르고, 직접 입력할 것이 있거나 그대로 머물 때만 화면을 펼친다.
                await HandleSecurityAsync(core, navigation);
                break;
            case KakaoPage.Home when starterOpenedAt is null && ReferenceEquals(core, Browser.CoreWebView2):
                await RequestStartAsync(core);
                break;
            case KakaoPage.Other when !expanded:
                Expand("카카오게임즈 사이트에서 확인이 필요해요.", "아래 화면의 안내를 따라 주세요.");
                break;
        }
    }

    /// <summary>
    /// 로그인되어 있을 때 사용자가 누르던 버튼을 대신 누른다. 눌렀으면 true, 누를 것이 없거나 시간 안에 못 찾으면 false.
    /// 다른 페이지로 넘어가면 그만둔다.
    /// </summary>
    private async Task<bool> TryAutoLoginAsync(CoreWebView2 core, int navigation)
    {
        var watch = Stopwatch.StartNew();
        while (!finished && navigation == navigationCount && watch.Elapsed < AutoLoginWait)
        {
            string result;
            try
            {
                result = await RunAsUserAsync(core, KakaoLaunchPages.AutoLoginScript);
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
            {
                // 팝업이 닫혀 정리된 뒤라면 조용히 그만둔다.
                if (navigation == navigationCount)
                {
                    Log.Write($"[게임 실행] 자동 로그인 스크립트 실패: {ex.Message}");
                }

                return false;
            }

            var action = result.Trim('"');
            if (action == "none")
            {
                return false;
            }

            if (action != "wait")
            {
                Log.Write($"[게임 실행] 대신 누름: {action}");
                if (action == "game-start")
                {
                    SetStatus("게임 시작을 눌렀어요...", "카카오게임즈 스타터가 곧 게임을 켭니다.");
                }
                else
                {
                    SetStatus("카카오 로그인 중이에요...", "저장된 카카오 계정으로 로그인하고 있어요.");
                }
                return true;
            }

            await Task.Delay(500);
        }

        if (navigation == navigationCount && !finished)
        {
            Log.Write($"[게임 실행] 대신 누를 버튼을 {AutoLoginWait.TotalSeconds:0}초 안에 못 찾음. 보이는 버튼: {await ButtonsAsync(core)}");
        }

        return navigation != navigationCount;
    }

    /// <summary>보안 센터: 확인 버튼을 대신 누르고, 사용자 입력이 필요하거나 진행되지 않으면 화면을 펼친다.</summary>
    private async Task HandleSecurityAsync(CoreWebView2 core, int navigation)
    {
        var watch = Stopwatch.StartNew();
        var pressed = 0;
        while (!finished && starterOpenedAt is null && navigation == navigationCount && watch.Elapsed < SecurityWait + SecurityWait)
        {
            string action;
            try
            {
                action = (await RunAsUserAsync(core, KakaoLaunchPages.SecurityScript)).Trim('"');
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
                Log.Write($"[게임 실행] 보안 확인 스크립트 실패: {ex.Message}");
                break;
            }

            if (action == "user")
            {
                Log.Write($"[게임 실행] 보안 확인에 직접 입력이 필요함. 보이는 버튼: {await ButtonsAsync(core)}");
                Expand("카카오게임즈 보안 확인이 필요해요.", "아래 화면의 안내를 따라 주세요. 끝나면 게임을 켭니다.");
                return;
            }

            if (action is "pc-info" or "confirm")
            {
                pressed++;
                Log.Write($"[게임 실행] 보안 확인 대신 누름: {action} ({pressed}번째)");
                SetStatus("카카오게임즈 보안 확인 중이에요...", "확인이 끝나면 게임을 켭니다.");

                // 누른 뒤에는 사이트가 넘어갈 시간을 준다. 같은 버튼을 여러 번 누르지 않게 세 번까지만 누른다.
                await Task.Delay(3000);
                if (pressed >= 3)
                {
                    break;
                }

                continue;
            }

            if (starterOpenedAt is not null)
            {
                return;
            }

            await Task.Delay(500);
        }

        if (!finished && navigation == navigationCount && starterOpenedAt is null
            && Uri.TryCreate(core.Source, UriKind.Absolute, out var still) && KakaoLaunchPages.Classify(still) == KakaoPage.Security)
        {
            Log.Write($"[게임 실행] 보안 확인이 {watch.Elapsed.TotalSeconds:0}초 동안 넘어가지 않음. 보이는 버튼: {await ButtonsAsync(core)}");
            Expand("카카오게임즈 보안 확인이 필요해요.", "아래 화면의 안내를 따라 주세요. 끝나면 게임을 켭니다.");
        }
    }

    /// <summary>
    /// 버튼을 누르는 스크립트를 "사용자가 누른 것"으로 돌린다. 브라우저 엔진은 사용자가 누르지 않은 스크립트가
    /// 외부 프로그램(스타터)을 두 번째로 여는 것을 조용히 막는다(2026-12-23 기록: 보안 확인 뒤 게임 시작 버튼을
    /// 눌렀지만 스타터가 다시 열리지 않음). 개발자 도구 명령(Runtime.evaluate, userGesture)으로 돌리면 사용자가
    /// 누른 것처럼 취급된다. 이 명령을 쓸 수 없으면 보통 스크립트로 돌린다. 돌려주는 값은 스크립트의 글자 결과다.
    /// </summary>
    private static async Task<string> RunAsUserAsync(CoreWebView2 core, string script)
    {
        try
        {
            var request = System.Text.Json.JsonSerializer.Serialize(new { expression = script, userGesture = true, returnByValue = true });
            var reply = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", request);
            using var document = System.Text.Json.JsonDocument.Parse(reply);
            if (document.RootElement.TryGetProperty("result", out var result)
                && result.TryGetProperty("value", out var value)
                && value.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                return value.GetString() ?? string.Empty;
            }

            return string.Empty;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or System.Text.Json.JsonException)
        {
            Log.Write($"[게임 실행] 사용자 입력으로 돌리지 못해 보통 스크립트로 돌림: {ex.Message}");
            return (await core.ExecuteScriptAsync(script)).Trim('"');
        }
    }

    private static async Task<string> ButtonsAsync(CoreWebView2 core)
    {
        try
        {
            var raw = await core.ExecuteScriptAsync(KakaoLaunchPages.ButtonsScript);
            return System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? string.Empty;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or System.Text.Json.JsonException)
        {
            return "(읽지 못함)";
        }
    }

    /// <summary>홈페이지에서 GAME START를 누른다. 페이지 스크립트가 준비될 때까지 몇 번 다시 해 본다.</summary>
    private async Task RequestStartAsync(CoreWebView2 core)
    {
        if (starting)
        {
            return;
        }

        if (startRequests >= MaxStartRequests)
        {
            Expand("게임 시작이 진행되지 않아요.", "아래 공식 사이트에서 GAME START를 직접 눌러 주세요.");
            return;
        }

        starting = true;
        startRequests++;
        try
        {
            for (var attempt = 0; attempt < 8 && !finished; attempt++)
            {
                var result = await RunAsUserAsync(core, KakaoLaunchPages.StartScript);
                Log.Write($"[게임 실행] GAME START 시도 {startRequests}-{attempt + 1}: {result}");
                if (result.Contains("launch", StringComparison.Ordinal) || result.Contains("click", StringComparison.Ordinal))
                {
                    SetStatus("게임 시작을 요청했어요...", "로그인되어 있으면 곧 카카오게임즈 스타터가 게임을 켭니다.");

                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(1.5));
            }

            Expand("게임 시작 버튼을 찾지 못했어요.", "사이트 모양이 바뀌었을 수 있어요. 아래 공식 사이트에서 GAME START를 직접 눌러 주세요.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            Log.Write($"[게임 실행] GAME START 실패: {ex.Message}");
        }
        finally
        {
            starting = false;
        }
    }

    /// <summary>
    /// 사이트가 새 창을 열 때(GAME START 창, 로그인 창 등). 진짜 팝업으로 열어야 사이트가 원래 창(opener)과
    /// 주고받는 신호가 이어진다. 같은 화면으로 옮겨 열면 보안 확인 뒤 게임 실행 신호가 끊길 수 있다.
    /// 팝업은 이 창 안에 겹쳐 보여 주고, 사이트가 닫으면 없앤다.
    /// </summary>
    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (KakaoLaunchPages.IsStarterUri(e.Uri))
        {
            // 새 창으로 스타터 주소를 여는 경우.
            e.Handled = true;
            LaunchStarter(e.Uri, "새 창");
            return;
        }

        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || environment is null)
        {
            Log.Write($"[게임 실행] 새 창 막음: {e.Uri.Split(':')[0]}");
            e.Handled = true;
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var popup = new WebView2();
            BrowserLayers.Children.Add(popup);
            popups.Add(popup);
            await popup.EnsureCoreWebView2Async(environment);
            var core = popup.CoreWebView2;
            Hook(core);
            await InstallStartBridgeAsync(core);
            core.WindowCloseRequested += (_, _) => ClosePopup(popup);
            e.NewWindow = core;
            e.Handled = true;
            Log.Write($"[게임 실행] 팝업 열림: {uri.Host}{uri.AbsolutePath}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ArgumentException)
        {
            // 팝업을 못 만들면 예전처럼 같은 화면에서 연다.
            Log.Write($"[게임 실행] 팝업을 만들지 못해 같은 화면에서 엶: {ex.Message}");
            e.Handled = true;
            Browser.CoreWebView2?.Navigate(e.Uri);
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>
    /// 사이트가 팝업을 닫을 때. 게임 시작 창은 스타터 주소를 연 직후 스스로 닫히는데, 바로 없애면 스타터 주소가
    /// 프로그램에 넘어오기 전에 끊길 수 있다(2026-12-23 기록: 팝업이 닫힌 뒤 스타터가 열리지 않음).
    /// 그래서 화면에서만 숨기고 잠시 뒤에 없앤다.
    /// </summary>
    private async void ClosePopup(WebView2 popup)
    {
        Log.Write("[게임 실행] 팝업 닫힘 요청 (15초 뒤 정리)");
        popup.Visibility = Visibility.Collapsed;
        await Task.Delay(TimeSpan.FromSeconds(15));
        if (!popups.Remove(popup))
        {
            return;
        }

        BrowserLayers.Children.Remove(popup);
        popup.Dispose();
    }

    private void OnLaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs e)
    {
        // 카카오게임즈 스타터 주소만 윈도우에 넘기고, 다른 외부 프로그램 주소는 막는다.
        e.Cancel = true;
        var scheme = e.Uri.Split(':')[0];
        if (!KakaoLaunchPages.IsStarterUri(e.Uri))
        {
            Log.Write($"[게임 실행] 외부 프로그램 주소 막음: {scheme}");
            return;
        }

        LaunchStarter(e.Uri, "외부 주소");
    }

    /// <summary>
    /// 스타터 주소를 윈도우에 넘긴다. 같은 주소가 여러 경로(이동 시작, 새 창, 외부 주소)로 거의 동시에 오면 한 번만 연다.
    /// </summary>
    private void LaunchStarter(string starterUri, string via)
    {
        var scheme = starterUri.Split(':')[0];
        if (starterUri == lastStarterUri && DateTime.Now - lastStarterAt < TimeSpan.FromSeconds(5))
        {
            Log.Write($"[게임 실행] 같은 스타터 주소가 또 옴 ({via}), 무시");
            return;
        }

        lastStarterUri = starterUri;
        lastStarterAt = DateTime.Now;
        try
        {
            // 스타터는 바로 연다(관리자 권한을 물려받는다). v1.3.5에서 탐색기를 거쳐 보통 권한으로 열어 봤지만
            // 권한 확인 창만 늘고 나아지지 않았다. 막힌 곳은 보안 확인 뒤 완료 화면의 게임 시작 버튼으로 보인다.
            var elevated = Native.Elevation.OfCurrentProcess() == true;
            using (Process.Start(new ProcessStartInfo(starterUri) { UseShellExecute = true }))
            {
            }

            starterOpenedAt = DateTime.Now;
            starterLastSeen = null;
            starterSeenText = null;
            reported = false;
            Log.Write($"[게임 실행] {scheme} 스타터 실행 ({via}, 주소 {KakaoLaunchPages.DescribeStarterUri(starterUri)}, 이 프로그램 관리자 권한: {(elevated ? "예" : "아니오")})");
            Collapse("게임을 켜는 중이에요...",
                "카카오게임즈 스타터가 게임을 켜고 있어요. 게임이 뜨면 이 창은 저절로 닫혀요.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Write($"[게임 실행] 스타터 실행 실패 ({scheme}): {ex.Message}");
            Expand("카카오게임즈 스타터를 실행하지 못했어요.",
                "스타터가 설치돼 있지 않을 수 있어요. 아래 공식 사이트에서 GAME START를 누르면 설치 안내가 나와요.");
        }
    }

    private void OnWatchdog()
    {
        if (finished)
        {
            return;
        }

        if (GameLauncher.IsGameRunning())
        {
            finished = true;
            Log.Write("[게임 실행] 게임 프로세스 확인. 완료");
            Collapse("게임을 실행했어요.", "즐거운 게임 되세요. 이 창은 곧 닫혀요.");
            OpenSiteButton.Visibility = Visibility.Collapsed;
            GameStarted?.Invoke();
            var closer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            closer.Tick += (_, _) =>
            {
                closer.Stop();
                Close();
            };
            closer.Start();
            return;
        }

        if (starterOpenedAt is { } at && !reported)
        {
            WatchStarter(at);
            return;
        }

        if (starterOpenedAt is null && !expanded && DateTime.Now - opened > StallTimeout)
        {
            Expand("시간이 오래 걸리고 있어요.", "아래 공식 사이트 화면을 확인해 주세요. GAME START를 직접 눌러도 됩니다.");
        }
    }

    /// <summary>
    /// 스타터를 연 뒤: 스타터가 뜨는지, 게임 없이 꺼지는지 지켜보고, 막히면 바로 알린다.
    /// 브라우저에서 GAME START를 누르면 켜지는 경우가 있어서, 실패하면 브라우저로 실행하는 버튼을 앞에 둔다.
    /// </summary>
    private void WatchStarter(DateTime openedAt)
    {
        var now = DateTime.Now;

        // 스타터가 트레이에 계속 떠 있는 경우도 있으므로, 전체 대기 시간은 스타터와 상관없이 센다.
        if (now - openedAt > StarterTimeout)
        {
            Log.Write($"[게임 실행] {StarterTimeout.TotalSeconds:0}초 동안 게임이 켜지지 않음 (스타터: {starterSeenText ?? "못 봄"})");
            ReportStartFailure("게임이 켜지지 않았어요.");
            return;
        }

        var starters = GameLauncher.StarterProcesses();
        if (starters.Count > 0)
        {
            var text = string.Join(", ", starters);
            if (text != starterSeenText)
            {
                Log.Write($"[게임 실행] 스타터 떠 있음: {text} ({(now - openedAt).TotalSeconds:0}초 뒤)");
                starterSeenText = text;
            }

            starterLastSeen = now;
            return;
        }

        if (starterLastSeen is { } lastSeen)
        {
            if (now - lastSeen > AfterStarterExitTimeout)
            {
                Log.Write($"[게임 실행] 스타터가 게임을 켜지 않고 꺼짐 ({(lastSeen - openedAt).TotalSeconds:0}초 동안 떠 있었음)");
                ReportStartFailure("카카오게임즈 스타터가 게임을 켜지 않고 꺼졌어요.");
            }

            return;
        }

        if (now - openedAt > StarterAppearTimeout)
        {
            Log.Write($"[게임 실행] 스타터 프로세스가 {StarterAppearTimeout.TotalSeconds:0}초 동안 보이지 않음");
            ReportStartFailure("카카오게임즈 스타터가 켜지지 않았어요.");
        }
    }

    /// <summary>게임 실행이 막혔다고 알리고 브라우저로 실행하는 버튼을 앞에 둔다. 그 뒤에 게임이 켜지면 그대로 닫힌다.</summary>
    private void ReportStartFailure(string status)
    {
        reported = true;

        // 프로그램 안에서 끝까지 켜지 못하면, 잘 켜지는 방법인 평소 브라우저로 공식 사이트를 바로 연다(한 번만).
        if (!browserOpened)
        {
            browserOpened = true;
            Log.Write("[게임 실행] 자동 실행 실패. 평소 브라우저로 공식 사이트를 엶");
            OpenOfficialSite();
        }

        Problem(status, "평소 쓰는 브라우저로 카카오게임즈 공식 사이트를 열었어요. 거기서 GAME START를 눌러 주세요. 브라우저가 안 보이면 '브라우저로 실행'을 눌러 주세요.");
        OpenSiteButton.Content = "브라우저로 실행";
        OpenSiteButton.Style = (Style)FindResource("PrimaryButton");
        Activate();
    }

    private void SetStatus(string status, string detail)
    {
        StatusText.Text = status;
        DetailText.Text = detail;
    }

    /// <summary>문제가 생겼을 때. 창 크기는 그대로 두고 안내만 바꾼다.</summary>
    private void Problem(string status, string detail)
    {
        SetStatus(status, detail);
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource("Warn");
    }

    /// <summary>공식 사이트 화면을 펼쳐 사용자에게 보여 준다.</summary>
    private void Expand(string status, string detail)
    {
        SetStatus(status, detail);
        if (expanded)
        {
            return;
        }

        expanded = true;
        SizeToContent = SizeToContent.Manual;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(1040, area.Width - 40);
        Height = Math.Min(820, area.Height - 40);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
        BrowserArea.Height = double.NaN;
        Activate();
    }

    /// <summary>사용자가 할 일이 끝났으면 다시 작은 안내 창으로 접는다.</summary>
    private void Collapse(string status, string detail)
    {
        SetStatus(status, detail);
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource("Gold");
        if (!expanded)
        {
            return;
        }

        expanded = false;
        BrowserArea.Height = 0;
        Width = 480;
        SizeToContent = SizeToContent.Height;
    }

    private void OnOpenSiteClick(object sender, RoutedEventArgs e) => OpenOfficialSite();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>카카오게임즈 POE2 공식 사이트를 기본 브라우저로 연다.</summary>
    public static void OpenOfficialSite()
    {
        try
        {
            Process.Start(new ProcessStartInfo(KakaoLaunchPages.HomeUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Write($"[게임 실행] 공식 사이트를 열지 못함: {ex.Message}");
        }
    }
}
