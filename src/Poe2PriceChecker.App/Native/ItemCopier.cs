using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace Poe2PriceChecker.App.Native;

/// <summary>
/// 마우스 아래 아이템의 텍스트를 복사한다. 단축키 한 번에 Ctrl+C를 한 번만 보내고,
/// 클립보드도 그때 한 번만 읽는다(GGG 매크로 규칙).
/// </summary>
internal static class ItemCopier
{
    private static readonly TimeSpan ClipboardTimeout = TimeSpan.FromMilliseconds(600);

    public static async Task<string?> CopyHoveredItemAsync()
    {
        var before = NativeMethods.GetClipboardSequenceNumber();
        SendCtrlC();

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < ClipboardTimeout && NativeMethods.GetClipboardSequenceNumber() == before)
        {
            await Task.Delay(25);
        }

        if (NativeMethods.GetClipboardSequenceNumber() == before)
        {
            return null;
        }

        // 게임이 클립보드를 아직 쥐고 있으면 잠깐 기다렸다 다시 읽는다.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (ExternalException)
            {
                await Task.Delay(40);
            }
        }

        return null;
    }

    private static void SendCtrlC()
    {
        var inputs = new List<NativeMethods.INPUT>();

        // 단축키 때문에 누르고 있는 Alt, Shift는 떼어 둔다. Alt가 섞이면 고급 복사(Ctrl+Alt+C)가 된다.
        foreach (var modifier in new[] { NativeMethods.VK_MENU, NativeMethods.VK_SHIFT })
        {
            if (IsDown(modifier))
            {
                inputs.Add(Key(modifier, up: true));
            }
        }

        var ctrlHeld = IsDown(NativeMethods.VK_CONTROL);
        if (!ctrlHeld)
        {
            inputs.Add(Key(NativeMethods.VK_CONTROL, up: false));
        }

        inputs.Add(Key(NativeMethods.VK_C, up: false));
        inputs.Add(Key(NativeMethods.VK_C, up: true));

        if (!ctrlHeld)
        {
            inputs.Add(Key(NativeMethods.VK_CONTROL, up: true));
        }

        var array = inputs.ToArray();
        NativeMethods.SendInput((uint)array.Length, array, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static bool IsDown(ushort virtualKey) => (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private static NativeMethods.INPUT Key(ushort virtualKey, bool up) => new()
    {
        Type = NativeMethods.INPUT_KEYBOARD,
        Union = new NativeMethods.InputUnion
        {
            Keyboard = new NativeMethods.KEYBDINPUT
            {
                VirtualKey = virtualKey,
                Flags = up ? NativeMethods.KEYEVENTF_KEYUP : 0,
            },
        },
    };
}

/// <summary>지금 앞에 있는 창이 POE2인지 본다.</summary>
internal static class GameWindow
{
    public static bool IsForeground()
    {
        var handle = NativeMethods.GetForegroundWindow();
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(handle, out var processId);
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
