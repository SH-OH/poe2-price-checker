using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace Poe2PriceChecker.App.Native;

/// <summary>복사 결과. 실패했을 때 사용자에게 보여 줄 이유를 함께 담는다.</summary>
internal sealed record CopyResult(string? Text, string? FailureHint);

/// <summary>
/// 마우스 아래 아이템의 텍스트를 복사한다. 단축키 한 번에 Ctrl+C를 한 번만 보내고,
/// 클립보드도 그때 한 번만 읽는다(GGG 매크로 규칙). 과정은 log.txt에 남긴다.
/// Alt는 누르지 않는다. 1.0부터 게임은 Alt를 누르면 아이템 정보를 화면에 고정하고(조사), 그러면 복사가 안 될 때가 있다.
/// </summary>
internal static class ItemCopier
{
    private static readonly TimeSpan ClipboardTimeout = TimeSpan.FromMilliseconds(1000);

    // 게임은 한 프레임 안에 눌렀다 뗀 키를 놓칠 수 있어서, 키 사이에 짧은 간격을 둔다.
    private const int KeyGapMs = 20;

    /// <param name="withAlt">true면 Ctrl+Alt+C를 보낸다. Ctrl+C만으로 옵션의 굴림 범위가 복사되지 않을 때만 쓴다.</param>
    public static async Task<CopyResult> CopyHoveredItemAsync(bool withAlt)
    {
        var log = new StringBuilder("[복사] ");
        var game = GameWindow.Describe();
        var selfElevated = Elevation.OfCurrentProcess();
        log.Append($"앞 창: {game.Summary}, 이 프로그램 관리자 권한: {Elevation.Describe(selfElevated)}, ");
        log.Append($"게임 관리자 권한: {Elevation.Describe(game.Elevated)}, ");
        log.Append($"누른 키: {HeldKeys()}, ");

        var before = NativeMethods.GetClipboardSequenceNumber();
        log.Append(withAlt ? "보낸 키: Ctrl+Alt+C, " : "보낸 키: Ctrl+C, ");
        var sent = await SendCopyKeysAsync(withAlt, log);

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < ClipboardTimeout && NativeMethods.GetClipboardSequenceNumber() == before)
        {
            await Task.Delay(25);
        }

        var after = NativeMethods.GetClipboardSequenceNumber();
        log.Append($"클립보드 번호 {before}→{after} ({watch.ElapsedMilliseconds}ms), ");

        if (after == before)
        {
            log.Append("결과: 클립보드가 바뀌지 않음");
            Log.Write(log.ToString());
            return new CopyResult(null, FailureHint(game, selfElevated, sent, withAlt));
        }

        // 게임이 클립보드를 아직 쥐고 있으면 잠깐 기다렸다 다시 읽는다.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!Clipboard.ContainsText())
                {
                    log.Append($"결과: 클립보드에 글자가 없음 (유니코드 글자 형식: {NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_UNICODETEXT)})");
                    Log.Write(log.ToString());
                    return new CopyResult(null, "게임이 아닌 다른 프로그램이 클립보드를 바꿨을 수 있습니다. 다시 시도해 주세요.");
                }

                var text = Clipboard.GetText();
                var firstLine = text.Split('\n', 2)[0].Trim();
                log.Append($"결과: 글자 {text.Length}자, 첫 줄 \"{Shorten(firstLine, 40)}\" (읽기 {attempt + 1}번째), 옵션 설명 줄 {(text.Contains("\n{", StringComparison.Ordinal) ? "있음" : "없음")}");
                Log.Write(log.ToString());
                return new CopyResult(text, null);
            }
            catch (ExternalException ex)
            {
                log.Append($"읽기 {attempt + 1}번째 실패(0x{ex.HResult:X8}, 클립보드를 연 창 {NativeMethods.GetOpenClipboardWindow()}), ");
                await Task.Delay(40);
            }
        }

        log.Append("결과: 클립보드를 읽지 못함");
        Log.Write(log.ToString());
        return new CopyResult(null, "클립보드를 다른 프로그램이 쓰고 있습니다. 클립보드 관리 프로그램이 있다면 잠시 끄고 다시 시도해 주세요.");
    }

    private static string FailureHint(GameWindow.Info game, bool? selfElevated, bool sent, bool withAlt)
    {
        if (!game.IsGame)
        {
            return $"단축키를 누를 때 앞에 있던 창이 POE2가 아닙니다({game.ProcessName}). 게임 창을 클릭한 뒤 다시 시도해 주세요.";
        }

        if (!sent || (game.Elevated != false && selfElevated != true))
        {
            return "게임이 관리자 권한으로 실행 중이면 이 프로그램의 키 입력이 막힙니다. 이 프로그램도 관리자 권한으로 실행해 보세요.";
        }

        var next = withAlt
            ? "계속 안 되면 설정에서 '아이템을 복사할 때 Alt도 누르기'를 꺼 주세요."
            : "계속 안 되면 트레이 메뉴의 '오류 기록 폴더 열기'에서 log.txt를 보내 주세요.";
        return $"게임 안에서 아이템에 마우스를 올린 채로 단축키를 눌러 주세요. 아이템 정보가 화면에 고정돼 있으면 먼저 닫아 주세요. {next}";
    }

    private static async Task<bool> SendCopyKeysAsync(bool withAlt, StringBuilder log)
    {
        var allSent = true;

        // 단축키 때문에 누르고 있는 Shift는 떼어 둔다. Alt를 쓰지 않을 때는 Alt도 뗀다.
        var release = withAlt ? new[] { NativeMethods.VK_SHIFT } : new[] { NativeMethods.VK_MENU, NativeMethods.VK_SHIFT };
        foreach (var modifier in release)
        {
            if (IsDown(modifier))
            {
                allSent &= Send(modifier, up: true, log);
            }
        }

        var ctrlHeld = IsDown(NativeMethods.VK_CONTROL);
        if (!ctrlHeld)
        {
            allSent &= Send(NativeMethods.VK_CONTROL, up: false, log);
            await Task.Delay(KeyGapMs);
        }

        // Alt도 쓸 때: Alt를 누르고 있지 않으면 눌렀다가 C를 뗀 뒤 다시 뗀다. 이미 누르고 있으면(Alt가 들어간 단축키) 그대로 쓴다.
        var altPressed = false;
        if (withAlt && !IsDown(NativeMethods.VK_MENU))
        {
            allSent &= Send(NativeMethods.VK_MENU, up: false, log);
            altPressed = true;
            await Task.Delay(KeyGapMs);
        }

        allSent &= Send(NativeMethods.VK_C, up: false, log);
        await Task.Delay(KeyGapMs);
        allSent &= Send(NativeMethods.VK_C, up: true, log);

        if (altPressed)
        {
            await Task.Delay(KeyGapMs);
            allSent &= Send(NativeMethods.VK_MENU, up: true, log);
        }

        if (!ctrlHeld)
        {
            await Task.Delay(KeyGapMs);
            allSent &= Send(NativeMethods.VK_CONTROL, up: true, log);
        }

        log.Append(allSent ? "키 보내기 성공, " : "키 보내기 일부 실패, ");
        return allSent;
    }

    private static bool Send(ushort virtualKey, bool up, StringBuilder log)
    {
        var input = new[] { Key(virtualKey, up) };
        var count = NativeMethods.SendInput(1, input, Marshal.SizeOf<NativeMethods.INPUT>());
        if (count == 1)
        {
            return true;
        }

        log.Append($"SendInput 실패(키 0x{virtualKey:X2}, 오류 {Marshal.GetLastWin32Error()}), ");
        return false;
    }

    private static string HeldKeys()
    {
        var keys = new List<string>();
        if (IsDown(NativeMethods.VK_CONTROL)) keys.Add("Ctrl");
        if (IsDown(NativeMethods.VK_SHIFT)) keys.Add("Shift");
        if (IsDown(NativeMethods.VK_MENU)) keys.Add("Alt");
        return keys.Count == 0 ? "없음" : string.Join("+", keys);
    }

    private static string Shorten(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    private static bool IsDown(ushort virtualKey) => (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    /// <summary>
    /// 가상 키 코드와 함께 스캔 코드도 채운다. 게임은 보통 스캔 코드로 키를 읽어서,
    /// 스캔 코드가 0이면 입력을 무시할 수 있다(Sidekick, Exiled Exchange 2가 쓰는 libuiohook과 같은 방식).
    /// </summary>
    private static NativeMethods.INPUT Key(ushort virtualKey, bool up)
    {
        var scan = NativeMethods.MapVirtualKey(virtualKey, NativeMethods.MAPVK_VK_TO_VSC_EX);
        var flags = up ? NativeMethods.KEYEVENTF_KEYUP : 0;
        if ((scan & 0xFF00) != 0)
        {
            flags |= NativeMethods.KEYEVENTF_EXTENDEDKEY;
        }

        return new NativeMethods.INPUT
        {
            Type = NativeMethods.INPUT_KEYBOARD,
            Union = new NativeMethods.InputUnion
            {
                Keyboard = new NativeMethods.KEYBDINPUT
                {
                    VirtualKey = virtualKey,
                    ScanCode = (ushort)(scan & 0xFF),
                    Flags = flags,
                },
            },
        };
    }
}

/// <summary>지금 앞에 있는 창이 POE2인지 본다.</summary>
internal static class GameWindow
{
    internal sealed record Info(bool IsGame, string ProcessName, uint ProcessId, bool? Elevated)
    {
        public string Summary => $"{ProcessName}({ProcessId})";
    }

    public static bool IsForeground() => Describe().IsGame;

    /// <summary>이 창이 POE2 게임 창인지.</summary>
    public static bool IsGameWindow(IntPtr handle)
    {
        NativeMethods.GetWindowThreadProcessId(handle, out var processId);
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    public static Info Describe()
    {
        var handle = NativeMethods.GetForegroundWindow();
        if (handle == IntPtr.Zero)
        {
            return new Info(false, "없음", 0, null);
        }

        NativeMethods.GetWindowThreadProcessId(handle, out var processId);
        string name;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            name = process.ProcessName;
        }
        catch (ArgumentException)
        {
            name = "알 수 없음";
        }
        catch (InvalidOperationException)
        {
            name = "알 수 없음";
        }

        var isGame = name.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase);
        return new Info(isGame, name, processId, Elevation.OfProcess(processId));
    }
}

/// <summary>
/// 관리자 권한(UAC 상승) 여부. 게임만 관리자 권한이면 윈도우가 이 프로그램의 키 입력을 조용히 막는다(UIPI).
/// </summary>
internal static class Elevation
{
    public static bool? OfCurrentProcess() => OfHandle(NativeMethods.GetCurrentProcess(), closeProcess: false);

    public static bool? OfProcess(uint processId)
    {
        if (processId == 0)
        {
            return null;
        }

        var process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        return process == IntPtr.Zero ? null : OfHandle(process, closeProcess: true);
    }

    public static string Describe(bool? elevated) => elevated switch
    {
        true => "예",
        false => "아니오",
        null => "확인 불가(관리자 권한일 수 있음)",
    };

    private static bool? OfHandle(IntPtr process, bool closeProcess)
    {
        try
        {
            if (!NativeMethods.OpenProcessToken(process, NativeMethods.TOKEN_QUERY, out var token))
            {
                return null;
            }

            try
            {
                return NativeMethods.GetTokenInformation(token, NativeMethods.TokenElevation, out var elevated, sizeof(int), out _)
                    ? elevated != 0
                    : null;
            }
            finally
            {
                NativeMethods.CloseHandle(token);
            }
        }
        finally
        {
            if (closeProcess)
            {
                NativeMethods.CloseHandle(process);
            }
        }
    }
}
