using System.Windows.Input;

namespace Poe2PriceChecker.App.Native;

/// <summary>"F2", "Ctrl+Q" 같은 단축키.</summary>
public readonly record struct Hotkey(ModifierKeys Modifiers, Key Key)
{
    /// <summary>시세 확인 기본 단축키. v1.5.0부터 F2(예전에는 Alt+Z).</summary>
    public static Hotkey Default { get; } = new(ModifierKeys.None, Key.F2);

    /// <summary>화폐 시세표 기본 단축키.</summary>
    public static Hotkey CurrencyTable { get; } = new(ModifierKeys.None, Key.F3);

    /// <summary>빌드 찾기 기본 단축키. 게임이 기본으로 쓰지 않는 키다.</summary>
    public static Hotkey Builds { get; } = new(ModifierKeys.None, Key.F4);

    /// <summary>거래소 검색 기본 단축키.</summary>
    public static Hotkey Search { get; } = new(ModifierKeys.None, Key.F5);

    /// <summary>비싼 아이템 목록 기본 단축키.</summary>
    public static Hotkey Valuables { get; } = new(ModifierKeys.None, Key.F6);

    /// <summary>보상 고르기 기본 단축키.</summary>
    public static Hotkey Rewards { get; } = new(ModifierKeys.None, Key.F7);

    /// <summary>게임에서 이동에 쓰는 키. 수정키와 같이 눌러도 이동이 끊기므로 단축키로 쓰지 않는다.</summary>
    public static IReadOnlySet<Key> MovementKeys { get; } = new HashSet<Key> { Key.W, Key.A, Key.S, Key.D };

    /// <summary>이동 키(W, A, S, D)를 쓰는 단축키인지.</summary>
    public bool UsesMovementKey => MovementKeys.Contains(Key);

    /// <summary>수정키 없이(또는 Shift만 붙여) 눌러도 채팅·스킬 입력을 빼앗지 않는 키.</summary>
    private static bool IsStandaloneKey(Key key) =>
        key is >= Key.F1 and <= Key.F24
        || key is Key.Insert or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Pause or Key.Scroll;

    /// <summary>단축키로 쓰지 않는 키: 수정키 자체, 그리고 윈도우가 따로 쓰는 키.</summary>
    private static bool IsModifierOrSystemKey(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.System or Key.None or Key.ImeProcessed or Key.DeadCharProcessed
            or Key.Apps or Key.Capital or Key.NumLock or Key.PrintScreen or Key.Tab;

    /// <summary>
    /// 단축키로 쓸 수 있는지 본다. 쓸 수 없으면 이유를, 쓸 수 있으면 null을 돌려준다.
    /// 전역 단축키로 잡힌 키는 게임에 전달되지 않으므로, 채팅·이동·복사에 쓰는 키는 막는다.
    /// </summary>
    public string? Problem()
    {
        if (IsModifierOrSystemKey(Key))
        {
            return "Ctrl, Alt, Shift 말고 다른 키를 함께 눌러 주세요.";
        }

        if (UsesMovementKey)
        {
            return "W, A, S, D는 이동 키라서 단축키로 쓸 수 없습니다.";
        }

        if (Key is Key.Escape or Key.Enter && (Modifiers & ~ModifierKeys.Shift) == ModifierKeys.None)
        {
            return "Esc와 Enter는 시세 창을 닫고 검색하는 데 써서 쓸 수 없습니다.";
        }

        var main = Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows);
        if (main == ModifierKeys.None && !IsStandaloneKey(Key))
        {
            return "글자·숫자 키는 채팅과 스킬에 쓰이므로 Ctrl이나 Alt와 함께 눌러 주세요. F1~F12 같은 키는 혼자 써도 됩니다.";
        }

        if (Key == Key.C && Modifiers.HasFlag(ModifierKeys.Control) || Key == Key.V && Modifiers == ModifierKeys.Control)
        {
            return "Ctrl+C, Ctrl+V는 아이템 복사·붙여넣기에 써서 쓸 수 없습니다.";
        }

        if (Key == Key.F4 && Modifiers == ModifierKeys.Alt || Key == Key.Escape && Modifiers.HasFlag(ModifierKeys.Control)
            || Key == Key.Delete && Modifiers.HasFlag(ModifierKeys.Control) && Modifiers.HasFlag(ModifierKeys.Alt))
        {
            return "윈도우가 쓰는 키라서 쓸 수 없습니다.";
        }

        if (Modifiers.HasFlag(ModifierKeys.Windows))
        {
            return "Win 키 조합은 윈도우가 많이 써서 쓸 수 없습니다.";
        }

        return null;
    }

    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var modifiers = ModifierKeys.None;
        Key? key = null;
        foreach (var part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= ModifierKeys.Control;
                    break;
                case "alt":
                    modifiers |= ModifierKeys.Alt;
                    break;
                case "shift":
                    modifiers |= ModifierKeys.Shift;
                    break;
                case "win":
                    modifiers |= ModifierKeys.Windows;
                    break;
                default:
                    if (key is not null || !Enum.TryParse<Key>(part, ignoreCase: true, out var parsed))
                    {
                        return false;
                    }

                    key = parsed;
                    break;
            }
        }

        if (key is null)
        {
            return false;
        }

        hotkey = new Hotkey(modifiers, key.Value);
        return true;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Key.ToString());
        return string.Join('+', parts);
    }
}
