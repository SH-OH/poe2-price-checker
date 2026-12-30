using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using Poe2PriceChecker.App.Views;
using Poe2PriceChecker.Core;
using Poe2PriceChecker.Core.Launch;

namespace Poe2PriceChecker.App;

/// <summary>
/// 트레이의 "게임 실행". 카카오 서버는 프로그램 안에 공식 사이트를 띄워 로그인하고 GAME START를 누른다.
/// 해외 서버는 Steam이 있으면 Steam으로, 없으면 공식 사이트를 연다.
/// </summary>
internal sealed class GameLauncher(Action<string> notify)
{
    /// <summary>카카오게임즈 로그인 상태(쿠키)를 남기는 WebView2 폴더.</summary>
    public static string KakaoLoginFolder => Path.Combine(AppPaths.DataDirectory, "KakaoLogin");

    private KakaoLaunchWindow? kakaoWindow;

    /// <summary>로그인 폴더를 지우기 전. 이 폴더를 쓰는 다른 브라우저를 먼저 꺼야 지워진다.</summary>
    public event Action? ClearingLogin;

    public void Launch(GameServer server)
    {
        if (IsGameRunning())
        {
            Log.Write("[게임 실행] 이미 실행 중");
            notify("POE2가 이미 실행 중이에요.");
            return;
        }

        if (server == GameServer.International)
        {
            LaunchInternational();
            return;
        }

        if (kakaoWindow is { IsLoaded: true })
        {
            kakaoWindow.Activate();
            return;
        }

        Directory.CreateDirectory(KakaoLoginFolder);
        kakaoWindow = new KakaoLaunchWindow(KakaoLoginFolder);
        kakaoWindow.Closed += (_, _) => kakaoWindow = null;
        kakaoWindow.Show();
    }

    /// <summary>저장된 카카오게임즈 로그인 상태를 지운다. 성공하면 true.</summary>
    public bool ClearKakaoLogin()
    {
        kakaoWindow?.Close();
        ClearingLogin?.Invoke();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(KakaoLoginFolder))
                {
                    Directory.Delete(KakaoLoginFolder, recursive: true);
                }

                Log.Write("[게임 실행] 카카오 로그인 정보 지움");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 창을 닫은 직후에는 WebView2가 파일을 잠깐 잡고 있다.
                Thread.Sleep(400);
            }
        }

        Log.Write("[게임 실행] 카카오 로그인 정보를 지우지 못함 (파일 사용 중)");
        return false;
    }

    /// <summary>지금 떠 있는 카카오게임즈 스타터 프로세스 이름(번호). 없으면 빈 목록.</summary>
    public static IReadOnlyList<string> StarterProcesses()
    {
        var found = new List<string>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (KakaoLaunchPages.IsStarterProcess(process.ProcessName))
                {
                    found.Add($"{process.ProcessName}({process.Id})");
                }
            }
        }

        return found;
    }

    public static bool IsGameRunning()
    {
        var running = false;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                running |= KakaoLaunchPages.IsGameProcess(process.ProcessName);
            }
        }

        return running;
    }

    private void LaunchInternational()
    {
        var hasSteam = Registry.ClassesRoot.OpenSubKey("steam") is { } key && Dispose(key);
        var target = hasSteam ? KakaoLaunchPages.SteamRunUrl : KakaoLaunchPages.InternationalHomeUrl;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            Log.Write($"[게임 실행] 해외 서버: {(hasSteam ? "Steam" : "공식 사이트")}");
            notify(hasSteam
                ? "Steam으로 POE2를 실행했어요."
                : "Steam이 없어 POE2 공식 사이트를 열었어요. 거기서 게임을 받거나 실행해 주세요.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Write($"[게임 실행] 해외 서버 실행 실패: {ex.Message}");
            notify("게임을 실행하지 못했어요. Steam이나 POE2 런처에서 직접 실행해 주세요.");
        }
    }

    private static bool Dispose(RegistryKey key)
    {
        key.Dispose();
        return true;
    }
}
