using System.Windows.Input;
using System.Windows.Interop;

namespace Poe2PriceChecker.App.Native;

/// <summary>
/// 전역 단축키 등록. 화면에 보이지 않는 메시지 전용 창으로 WM_HOTKEY를 받는다.
/// 게임 파일이나 메모리는 건드리지 않고, 윈도우가 제공하는 단축키 기능만 쓴다.
/// </summary>
internal sealed class HotkeyManager : IDisposable
{
    private static readonly IntPtr MessageOnlyParent = new(-3);

    private readonly HwndSource source;
    private readonly Dictionary<int, Action> handlers = [];
    private int nextId = 1;

    public HotkeyManager()
    {
        source = new HwndSource(new HwndSourceParameters("Poe2PriceCheckerHotkeys")
        {
            ParentWindow = MessageOnlyParent,
            WindowStyle = 0,
        });
        source.AddHook(WndProc);
    }

    /// <summary>화면 좌표(픽셀)를 WPF 좌표로 바꿀 때 쓴다.</summary>
    public HwndSource Source => source;

    public int Register(Hotkey hotkey, Action handler)
    {
        var id = nextId++;
        var modifiers = NativeMethods.MOD_NOREPEAT;
        if (hotkey.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= NativeMethods.MOD_CONTROL;
        if (hotkey.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= NativeMethods.MOD_ALT;
        if (hotkey.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= NativeMethods.MOD_SHIFT;
        if (hotkey.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= NativeMethods.MOD_WIN;

        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(hotkey.Key);
        if (!NativeMethods.RegisterHotKey(source.Handle, id, modifiers, virtualKey))
        {
            throw new InvalidOperationException($"단축키 {hotkey}를 등록하지 못했습니다. 다른 프로그램이 이미 쓰고 있을 수 있습니다.");
        }

        handlers[id] = handler;
        return id;
    }

    public void Unregister(int id)
    {
        if (handlers.Remove(id))
        {
            NativeMethods.UnregisterHotKey(source.Handle, id);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && handlers.TryGetValue(wParam.ToInt32(), out var handler))
        {
            handled = true;
            handler();
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var id in handlers.Keys.ToList())
        {
            Unregister(id);
        }

        source.RemoveHook(WndProc);
        source.Dispose();
    }
}
