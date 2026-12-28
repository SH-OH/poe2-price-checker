using System.Windows;

namespace Poe2PriceChecker.App;

/// <summary>창 하나의 자리와 크기(DIP).</summary>
public sealed record WindowPlace(double Left, double Top, double Width, double Height);

/// <summary>빌드 찾기의 "부캐 키우기" 탭을 보는 방식. Narrow면 이 탭을 볼 때만 창을 좁히고, NarrowPlace는 좁은 창의 마지막 자리다.</summary>
public sealed record BuildAltView(bool HideDone = false, bool Narrow = false, WindowPlace? NarrowPlace = null);

/// <summary>창을 닫은 자리와 크기를 기억했다가 다음에 그대로 연다.</summary>
internal static class WindowMemory
{
    /// <summary>창의 이 만큼은 화면 안에 있어야 끌어 옮길 수 있다. 모니터를 뺐을 때 화면 밖에 열리지 않게 한다.</summary>
    private const double Reachable = 80;

    /// <summary>모니터를 모두 합친 넓이(DIP).</summary>
    public static Rect AllScreens =>
        new(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);

    /// <summary>Show()를 부르기 전에 부른다. 지금 자리가 아니라 다른 자리를 기억해야 하는 창은 placeToSave로 알려 준다.</summary>
    public static void Attach(Window window, string key, AppSettings settings, Action<Action<AppSettings>> updateSettings, Func<WindowPlace?>? placeToSave = null)
    {
        var screen = AllScreens;
        if (settings.WindowPlaces.TryGetValue(key, out var saved) && IsReachable(saved, screen))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = saved.Left;
            window.Top = saved.Top;
            window.Width = Math.Clamp(saved.Width, window.MinWidth, Math.Max(window.MinWidth, screen.Width));
            window.Height = Math.Clamp(saved.Height, window.MinHeight, Math.Max(window.MinHeight, screen.Height));
        }

        window.Closing += (_, _) =>
        {
            var bounds = window.RestoreBounds;
            if (bounds.IsEmpty || double.IsNaN(bounds.Left) || double.IsInfinity(bounds.Left))
            {
                return;
            }

            var place = placeToSave?.Invoke() ?? new WindowPlace(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
            settings.WindowPlaces[key] = place;
            updateSettings(current => current.WindowPlaces[key] = place);
        };
    }

    /// <summary>숨겨 둔 창을 다시 보여 주기 전에 부른다. 그 사이 모니터를 빼서 화면 밖에 있게 된 창만 안으로 옮긴다.</summary>
    public static void BringOnScreen(Window window)
    {
        if (!IsReachable(new WindowPlace(window.Left, window.Top, window.ActualWidth, window.ActualHeight), AllScreens))
        {
            window.Left = SystemParameters.WorkArea.Left + Reachable;
            window.Top = SystemParameters.WorkArea.Top + Reachable;
        }
    }

    /// <summary>제목 줄을 잡을 수 있을 만큼 화면 안에 있는지.</summary>
    internal static bool IsReachable(WindowPlace place, Rect screen) =>
        place.Left + place.Width >= screen.Left + Reachable
        && place.Left <= screen.Right - Reachable
        && place.Top >= screen.Top
        && place.Top <= screen.Bottom - Reachable;
}
