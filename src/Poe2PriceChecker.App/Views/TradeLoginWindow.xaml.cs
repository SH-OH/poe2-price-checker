using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 카카오 거래소의 공식 로그인 화면을 그대로 보여 주는 창. 로그인도 보안 확인도 사용자가 직접 하고, 이 프로그램은 대신 누르지 않는다.
/// 로그인해야 볼 수 있는 거래소 화면까지 오면 스스로 닫힌다.
/// </summary>
public partial class TradeLoginWindow : Window
{
    private readonly CoreWebView2Environment environment;

    /// <summary>로그인해야 볼 수 있는 거래소 화면까지 갔는지.</summary>
    public bool ReachedTrade { get; private set; }

    public TradeLoginWindow(CoreWebView2Environment environment)
    {
        this.environment = environment;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        SourceInitialized += (_, _) => Native.NativeMethods.UseDarkTitleBar(this);
        Loaded += async (_, _) => await OpenAsync();
        Closed += (_, _) => Browser.Dispose();
    }

    private async Task OpenAsync()
    {
        try
        {
            await Browser.EnsureCoreWebView2Async(environment);
            var core = Browser.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.NavigationCompleted += OnNavigationCompleted;
            core.Navigate(TradeLoginPages.TradeUrl);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException or ArgumentException)
        {
            Log.Write($"[거래소 로그인] 로그인 화면을 준비하지 못함: {ex}");
            StatusText.Text = "로그인 화면을 준비하지 못했습니다.";
            DetailText.Text = "창을 닫고 다시 눌러 주세요.";
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!Uri.TryCreate(Browser.CoreWebView2?.Source, UriKind.Absolute, out var page))
        {
            return;
        }

        // 주소의 ? 뒤에는 로그인 값이 있을 수 있어 적지 않는다.
        Log.Write($"[거래소 로그인] 페이지 {page.Host}{page.AbsolutePath} ({(e.IsSuccess ? "성공" : $"{e.WebErrorStatus}, {e.HttpStatusCode}")})");
        if (e.IsSuccess && TradeLoginPages.IsTradePage(page))
        {
            ReachedTrade = true;
            Close();
            return;
        }

        // 보안 확인 화면은 403으로 오지만 정상이다. 답을 아예 받지 못했을 때만 연결 문제다.
        var disconnected = !e.IsSuccess && e.HttpStatusCode == 0
            && e.WebErrorStatus is not (CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted);
        StatusText.Text = disconnected ? "거래소에 연결하지 못했습니다." : "카카오 거래소에 로그인해 주세요.";
        DetailText.Text = disconnected
            ? "인터넷 연결을 확인하고 창을 닫은 뒤 다시 눌러 주세요."
            : "아래는 공식 로그인 화면입니다. 비밀번호와 로그인 값은 이 프로그램이 읽지 않습니다. 로그인을 마치면 이 창은 저절로 닫힙니다.";
    }
}
