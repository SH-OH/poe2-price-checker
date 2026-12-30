using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Poe2PriceChecker.App.Views;
using Poe2PriceChecker.Core;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.App;

/// <summary>
/// 카카오 거래소에 로그인한 브라우저(WebView2)를 보이지 않게 띄워 두고, 로그인 없이는 거절당하는 검색만 그 안에서 보낸다.
/// 로그인은 사용자가 공식 화면에서 직접 한다. 비밀번호는 이 프로그램이 읽지 않는다.
/// 로그인 값(쿠키)은 브라우저 폴더에만 남고, 껐다 켜도 로그인이 풀리지 않게 기한을 늘릴 때만 잠깐 다룬다. 값은 보거나 적지 않는다.
/// </summary>
internal sealed class TradeLogin(string userDataFolder, Action<string> notify) : ITradeMember, IDisposable
{
    /// <summary>창 없이 쓰는 브라우저의 부모(HWND_MESSAGE).</summary>
    private static readonly IntPtr MessageOnly = new(-3);

    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(30);

    /// <summary>브라우저가 스스로 꺼졌을 때 다시 띄우는 최대 횟수.</summary>
    private const int MostRestarts = 3;

    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private CoreWebView2Environment? environment;
    private CoreWebView2Controller? controller;
    private Task<bool>? opening;
    private int restarts;

    /// <summary>끌 때마다 오른다. 띄우는 도중에 껐는지 알 수 있다.</summary>
    private int stops;

    /// <summary>설정에서 켰는지.</summary>
    public bool Enabled { get; private set; }

    public TradeLoginState State { get; private set; } = TradeLoginState.Unknown;

    /// <summary>이 PC에 로그인 화면을 띄우는 구성 요소가 없을 때 true.</summary>
    public bool RuntimeMissing { get; private set; }

    public bool IsReady => Enabled && State == TradeLoginState.LoggedIn && controller is not null;

    /// <summary>설정에 맞춰 켜거나 끈다. 켜면 로그인되어 있는지 한 번 확인하고, 아니면 알린다.</summary>
    public async Task ApplyAsync(bool enabled)
    {
        Enabled = enabled;
        if (!enabled)
        {
            Stop();
            return;
        }

        if (await CheckAsync(CancellationToken.None) || !Enabled)
        {
            return;
        }

        if (RuntimeMissing)
        {
            notify("이 PC에는 거래소 로그인에 필요한 구성 요소(Microsoft Edge WebView2)가 없어요. 로그인 없이 찾을게요.");
        }
        else if (State == TradeLoginState.LoggedOut)
        {
            notify("거래소에 로그인되어 있지 않아요. 설정에서 로그인하면 옵션을 더 넣어 찾아요.");
        }
    }

    /// <summary>공식 로그인 화면을 띄운다. 로그인을 마치면 true.</summary>
    public async Task<bool> LogInAsync(Window owner)
    {
        // 보이지 않는 브라우저를 먼저 띄워 두어야 로그인 창을 닫아도 브라우저가 꺼지지 않고 로그인이 이어진다.
        if (!await OpenAsync() || environment is null)
        {
            return false;
        }

        var window = new TradeLoginWindow(environment) { Owner = owner };
        window.ShowDialog();
        return await CheckAsync(CancellationToken.None);
    }

    /// <summary>이 PC에서 거래소 로그인을 지운다. 카카오 계정의 로그인은 그대로 둔다.</summary>
    public async Task<bool> LogOutAsync()
    {
        if (!await OpenAsync() || controller is not { } open)
        {
            return false;
        }

        open.CoreWebView2.CookieManager.DeleteCookies(TradeLoginPages.CookieName, TradeLoginPages.TradeUrl);

        // 스스로 로그아웃한 것이므로 "풀렸어요"라고 알리지 않게 한다.
        State = TradeLoginState.Unknown;
        await CheckAsync(CancellationToken.None);
        Log.Write($"[거래소 로그인] 로그아웃: {State}");
        return State == TradeLoginState.LoggedOut;
    }

    public Task<bool> CheckAsync(CancellationToken cancellationToken) =>
        dispatcher.InvokeAsync(async () =>
        {
            var before = State;
            var answer = await OpenAsync() ? await EvaluateAsync(TradeLoginPages.CheckScript, cancellationToken) : null;
            State = answer is null ? TradeLoginState.Unknown : TradeLoginPages.ParseCheck(answer);
            if (State != before)
            {
                Log.Write($"[거래소 로그인] 상태: {State}");
            }

            if (before == TradeLoginState.LoggedIn && State == TradeLoginState.LoggedOut && Enabled)
            {
                notify("거래소 로그인이 풀렸어요. 설정에서 다시 로그인할 때까지 로그인 없이 찾을게요.");
            }

            if (State == TradeLoginState.LoggedIn)
            {
                await KeepLoginAsync();
            }

            return State == TradeLoginState.LoggedIn;
        }).Task.Unwrap();

    /// <summary>프로그램을 껐다 켜거나 업데이트해도 로그인이 남도록 쿠키의 기한을 늘린다. 실패해도 이번 로그인은 그대로 쓴다.</summary>
    private async Task KeepLoginAsync()
    {
        if (controller is not { } open)
        {
            return;
        }

        try
        {
            var manager = open.CoreWebView2.CookieManager;
            var cookies = await manager.GetCookiesAsync(TradeLoginPages.TradeUrl).WaitAsync(TradeApiClient.RequestTimeout);

            // 기다리는 동안 로그아웃했거나 껐으면 지운 로그인을 되살리지 않는다.
            if (open != controller || State != TradeLoginState.LoggedIn)
            {
                return;
            }

            foreach (var cookie in cookies.Where(cookie => cookie.Name == TradeLoginPages.CookieName))
            {
                if (TradeLoginPages.NewExpiry(cookie.IsSession, cookie.Expires, DateTime.UtcNow) is { } until)
                {
                    var before = cookie.IsSession ? "끄면 지워짐" : $"{cookie.Expires:yyyy-MM-dd}까지";
                    cookie.Expires = until;
                    manager.AddOrUpdateCookie(cookie);
                    Log.Write($"[거래소 로그인] 로그인 기한: {before} → {until:yyyy-MM-dd}까지");
                }
            }
        }
        catch (Exception ex) when (IsBrowserFailure(ex))
        {
            Log.Write($"[거래소 로그인] 로그인 기한을 늘리지 못함: {ex.Message}");
        }
    }

    public Task<HttpResponseMessage?> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        dispatcher.InvokeAsync(async () =>
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var address = new Uri(ServerInfo.Kakao.ApiBase, request.RequestUri!);
            var answer = await EvaluateAsync(TradeLoginPages.RequestScript(address, request.Method.Method, body), cancellationToken);
            return answer is null ? null : TradeLoginPages.ParseReply(answer);
        }).Task.Unwrap();

    /// <summary>보이지 않는 브라우저를 끈다. 로그인 상태는 브라우저 폴더에 남는다.</summary>
    public void Stop()
    {
        stops++;
        State = TradeLoginState.Unknown;
        opening = null;
        environment = null;
        var open = controller;
        controller = null;
        try
        {
            open?.Close();
        }
        catch (Exception ex) when (IsBrowserFailure(ex))
        {
            Log.Write($"[거래소 로그인] 브라우저를 닫지 못함: {ex.Message}");
        }
    }

    public void Dispose() => Stop();

    /// <summary>보이지 않는 브라우저를 준비한다. 여러 곳에서 함께 불러도 하나만 띄운다.</summary>
    private async Task<bool> OpenAsync()
    {
        if (controller is not null)
        {
            return true;
        }

        var mine = opening ??= StartAsync();
        var opened = await mine;
        if (!opened && opening == mine)
        {
            // 다음에 다시 해 볼 수 있게 한다.
            opening = null;
        }

        return opened && controller is not null;
    }

    private async Task<bool> StartAsync()
    {
        // 부른 쪽이 opening에 적은 다음에 시작한다.
        await Task.Yield();
        CoreWebView2Controller? created = null;
        var started = stops;
        try
        {
            Directory.CreateDirectory(userDataFolder);
            var made = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            RuntimeMissing = false;
            created = await made.CreateCoreWebView2ControllerAsync(MessageOnly);
            created.IsVisible = false;
            var core = created.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;

            var loaded = new TaskCompletionSource<bool>();
            core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            core.Navigate(TradeLoginPages.QuietUrl);
            if (!await loaded.Task.WaitAsync(OpenTimeout))
            {
                Log.Write("[거래소 로그인] 거래소에 연결하지 못함");
                created.Close();
                return false;
            }

            if (started != stops)
            {
                created.Close();
                return false;
            }

            var mine = created;
            core.ProcessFailed += (_, e) => OnProcessFailed(mine, e.ProcessFailedKind);
            environment = made;
            controller = created;
            return true;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            RuntimeMissing = true;
            Log.Write("[거래소 로그인] WebView2 런타임 없음");
        }
        catch (Exception ex) when (IsBrowserFailure(ex) || ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"[거래소 로그인] 브라우저를 준비하지 못함: {ex}");
            created?.Close();
        }

        return false;
    }

    /// <summary>브라우저가 꺼지면 몇 번까지만 다시 띄운다. 그동안의 검색은 로그인 없이 한다.</summary>
    private void OnProcessFailed(CoreWebView2Controller failed, CoreWebView2ProcessFailedKind kind)
    {
        Log.Write($"[거래소 로그인] 브라우저 문제: {kind}");
        if (failed != controller || kind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive))
        {
            return;
        }

        // 이벤트 안에서 바로 닫을 수 없다.
        dispatcher.BeginInvoke(() =>
        {
            Stop();
            if (Enabled && restarts++ < MostRestarts)
            {
                _ = CheckAsync(CancellationToken.None);
            }
        });
    }

    /// <summary>거래소와 주소가 같은 페이지 안에서 스크립트를 돌리고 답을 기다린다. 문제가 있으면 null.</summary>
    private async Task<string?> EvaluateAsync(string script, CancellationToken cancellationToken)
    {
        if (controller is not { } open)
        {
            return null;
        }

        try
        {
            return await open.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", TradeLoginPages.Evaluation(script))
                .WaitAsync(TradeApiClient.RequestTimeout, cancellationToken);
        }
        catch (Exception ex) when (IsBrowserFailure(ex))
        {
            Log.Write($"[거래소 로그인] 브라우저가 답하지 않음: {ex.Message}");
            return null;
        }
    }

    private static bool IsBrowserFailure(Exception ex) =>
        ex is TimeoutException or InvalidOperationException or COMException or ObjectDisposedException or ArgumentException or NotImplementedException;
}
