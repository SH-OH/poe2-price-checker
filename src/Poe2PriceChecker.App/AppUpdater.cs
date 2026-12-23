using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using Poe2PriceChecker.Core.Update;

namespace Poe2PriceChecker.App;

/// <summary>
/// 자동 업데이트. 켤 때 GitHub 릴리즈(공개 저장소)에서 새 버전을 확인하고, 사용자가 "업데이트"를 고르면
/// zip을 내려받아(크기와 SHA-256 확인) 압축을 풀고, 이 프로그램이 꺼진 뒤 exe를 바꿔 다시 켠다.
/// exe 교체는 숨긴 PowerShell 스크립트가 한다(실행 중인 exe는 자기 자신을 덮어쓸 수 없으므로).
/// 이 프로그램은 관리자 권한으로 돌기 때문에 스크립트와 다시 켠 프로그램도 관리자 권한이고, 권한 확인 창이 다시 뜨지 않는다.
/// </summary>
internal sealed class AppUpdater : IDisposable
{
    private static string UpdateDirectory => Path.Combine(AppPaths.DataDirectory, "update");
    private static string ScriptLogFile => Path.Combine(UpdateDirectory, "update-log.txt");

    private readonly HttpClient http;
    private readonly UpdateChecker checker;
    private bool busy;

    public AppUpdater(string userAgent)
    {
        http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        checker = new UpdateChecker(http);
    }

    /// <summary>찾은 새 버전. 없으면 null.</summary>
    public UpdateInfo? Available { get; private set; }

    public static Version CurrentVersion => UpdateChecker.TryParseVersion(App.Version, out var version) ? version : new Version(0, 0, 0);

    /// <summary>
    /// 지난 업데이트의 뒷정리: 바꾸기 전 exe(.old)와 내려받은 파일을 지우고, 스크립트 기록을 log.txt로 옮긴다.
    /// </summary>
    public static void CleanUpPreviousUpdate()
    {
        try
        {
            if (File.Exists(ScriptLogFile))
            {
                foreach (var line in File.ReadAllLines(ScriptLogFile))
                {
                    Log.Write($"[업데이트] {line}");
                }
            }

            if (Environment.ProcessPath is { } exe && File.Exists(exe + ".old"))
            {
                File.Delete(exe + ".old");
                Log.Write($"[업데이트] {App.Version}(으)로 업데이트를 마쳤습니다.");
            }

            if (Directory.Exists(UpdateDirectory))
            {
                Directory.Delete(UpdateDirectory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"[업데이트] 지난 업데이트 파일을 지우지 못했습니다: {ex.Message}");
        }
    }

    /// <summary>새 버전이 있는지 확인한다. 인터넷이 안 되거나 GitHub이 답하지 않으면 조용히 null.</summary>
    public async Task<UpdateInfo?> CheckAsync()
    {
        try
        {
            Available = await checker.CheckAsync(CurrentVersion);
            Log.Write(Available is { } update
                ? $"[업데이트] 새 버전 {update.Tag} 있음 ({update.AssetName}, {update.Size / 1024 / 1024}MB)"
                : $"[업데이트] 최신 버전입니다 ({App.Version})");
            return Available;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Log.Write($"[업데이트] 새 버전을 확인하지 못했습니다: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 사용자에게 물어본 뒤 업데이트한다. 바꿀 준비가 끝나면 true를 돌려주고, 호출한 쪽이 프로그램을 끈다.
    /// </summary>
    public async Task<bool> ConfirmAndPrepareAsync(UpdateInfo update, Action<string> status)
    {
        if (busy)
        {
            return false;
        }

        var notes = PlainNotes(update.Notes);
        var answer = MessageBox.Show(
            $"새 버전 {update.Tag}이(가) 있어요. 지금 버전은 v{App.Version}이에요.\n\n{notes}\n\n지금 업데이트할까요? 내려받은 뒤 프로그램이 잠깐 꺼졌다가 다시 켜져요.",
            "POE2 시세 확인 업데이트", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (answer != MessageBoxResult.Yes)
        {
            return false;
        }

        busy = true;
        try
        {
            if (Environment.ProcessPath is not { } currentExe || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("이 프로그램의 실행 파일 위치를 찾지 못했어요.");
            }

            Directory.CreateDirectory(UpdateDirectory);
            var zip = Path.Combine(UpdateDirectory, update.AssetName);
            status($"{update.Tag} 내려받는 중...");
            Log.Write($"[업데이트] {update.Tag} 내려받는 중: {update.DownloadUrl}");
            await checker.DownloadAsync(update, zip);

            var extracted = Path.Combine(UpdateDirectory, "new");
            if (Directory.Exists(extracted))
            {
                Directory.Delete(extracted, recursive: true);
            }

            ZipFile.ExtractToDirectory(zip, extracted);
            var newExe = Path.Combine(extracted, Path.GetFileName(currentExe));
            if (!File.Exists(newExe))
            {
                newExe = Path.Combine(extracted, "Poe2PriceChecker.exe");
            }

            if (!File.Exists(newExe))
            {
                throw new InvalidDataException("내려받은 파일에 Poe2PriceChecker.exe가 없어요.");
            }

            var script = Path.Combine(UpdateDirectory, "update.ps1");
            File.WriteAllText(script, BuildScript(Environment.ProcessId, newExe, currentExe, ScriptLogFile), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Process.Start(new ProcessStartInfo("powershell.exe")
            {
                ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script },
                UseShellExecute = false,
                CreateNoWindow = true,
            })?.Dispose();
            Log.Write($"[업데이트] {update.Tag} 준비 완료. 프로그램을 끄고 바꿉니다.");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException
            or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Write($"[업데이트] 실패: {ex}");
            MessageBox.Show($"업데이트하지 못했어요: {ex.Message}\n\n릴리즈 페이지에서 직접 내려받을 수 있어요.\n{update.PageUrl}",
                "POE2 시세 확인 업데이트", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            busy = false;
        }
    }

    /// <summary>
    /// 이 프로그램이 꺼지기를 기다렸다가 exe를 바꾸고 다시 켜는 PowerShell 스크립트.
    /// 바꾸기 전 exe는 .old로 남겨 두고, 새 exe 복사가 실패하면 되돌린다. 다음에 켤 때 .old를 지운다.
    /// </summary>
    internal static string BuildScript(int processId, string newExe, string currentExe, string logFile)
    {
        static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
        return $$"""
            $ErrorActionPreference = 'Stop'
            $log = {{Quote(logFile)}}
            $source = {{Quote(newExe)}}
            $target = {{Quote(currentExe)}}
            $backup = $target + '.old'
            function Write-UpdateLog([string]$message) {
                Add-Content -LiteralPath $log -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $message) -Encoding UTF8
            }
            try { Wait-Process -Id {{processId}} -Timeout 60 -ErrorAction SilentlyContinue } catch { }
            $done = $false
            for ($i = 0; $i -lt 20 -and -not $done; $i++) {
                try {
                    if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Force }
                    Move-Item -LiteralPath $target -Destination $backup -Force
                    try {
                        Copy-Item -LiteralPath $source -Destination $target -Force
                        $done = $true
                        Write-UpdateLog 'replaced exe'
                    } catch {
                        Move-Item -LiteralPath $backup -Destination $target -Force
                        throw
                    }
                } catch {
                    if ($i -eq 19) { Write-UpdateLog ('replace failed: ' + $_.Exception.Message) }
                    Start-Sleep -Milliseconds 500
                }
            }
            Start-Process -FilePath $target
            """;
    }

    /// <summary>릴리즈 노트 마크다운을 알림 창에 보일 글로 줄인다.</summary>
    internal static string PlainNotes(string markdown)
    {
        var lines = markdown.ReplaceLineEndings("\n").Split('\n')
            .Select(line => Regex.Replace(line, @"^#+\s*", string.Empty))
            .Select(line => line.Replace("**", string.Empty).Replace("`", string.Empty).TrimEnd())
            .Where(line => line.Length > 0)
            .Take(14)
            .ToList();
        var text = string.Join("\n", lines);
        return text.Length > 900 ? text[..900] + "…" : text;
    }

    public void Dispose() => http.Dispose();
}
