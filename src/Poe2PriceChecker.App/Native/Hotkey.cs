using System.Windows.Input;

namespace Poe2PriceChecker.App.Native;

/// <summary>"Alt+Z" 같은 단축키.</summary>
public readonly record struct Hotkey(ModifierKeys Modifiers, Key Key)
{
    /// <summary>
    /// 설정 화면에서 고를 수 있는 시세 확인 단축키. 이동에 쓰는 W, A, S, D와 겹치지 않게 골랐다.
    /// F3은 화폐 시세표 단축키라서 뺐다.
    /// </summary>
    public static IReadOnlyList<string> Presets { get; } = ["Alt+Z", "Alt+X", "Ctrl+Shift+Z", "F2", "F4"];

    public static Hotkey Default { get; } = new(ModifierKeys.Alt, Key.Z);

    /// <summary>화폐 시세표를 여는 단축키. 고정이다.</summary>
    public static Hotkey CurrencyTable { get; } = new(ModifierKeys.None, Key.F3);

    /// <summary>게임에서 이동에 쓰는 키. 수정키와 같이 눌러도 이동이 끊기므로 단축키로 쓰지 않는다.</summary>
    public static IReadOnlySet<Key> MovementKeys { get; } = new HashSet<Key> { Key.W, Key.A, Key.S, Key.D };

    /// <summary>이동 키(W, A, S, D)를 쓰는 단축키인지.</summary>
    public bool UsesMovementKey => MovementKeys.Contains(Key);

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
