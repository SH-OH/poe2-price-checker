using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Poe2PriceChecker.Core.Rewards;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 게임의 보상 목록 옆에 붙는 가격표. 보상 줄마다 값을 하나씩 보여 주고 추천하는 줄을 금색으로 표시한다.
/// 마우스 클릭은 그대로 게임으로 지나가고, 게임의 포커스를 뺏지 않는다.
/// </summary>
internal sealed class RewardOverlay : Window
{
    /// <summary>가격표가 들어갈 너비.</summary>
    private const double TagWidth = 330;

    /// <summary>보상 줄과 가격표 사이의 간격.</summary>
    private const double TagGap = 8;

    private const double FooterHeight = 34;

    private readonly Canvas canvas = new();
    private ScreenPlace place;

    /// <summary>화면 좌표(픽셀)로 준 자리에 창을 놓는다. 모니터마다 배율이 달라도 게임 화면과 어긋나지 않게 하려는 것이다.</summary>
    private readonly record struct ScreenPlace(int Left, int Top, int Width, int Height);

    public RewardOverlay()
    {
        Title = "POE2 보상 고르기";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        IsHitTestVisible = false;
        FontFamily = new FontFamily("Malgun Gothic, Segoe UI");
        FontSize = 13;
        Content = canvas;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(handle, ExtendedStyle, GetWindowLongPtr(handle, ExtendedStyle) | ClickThrough | NoActivate | ToolWindow);
        };
    }

    /// <summary>보상 줄마다 가격표를 단다. boxes와 screen은 화면 좌표(픽셀)다.</summary>
    public void ShowValues(IReadOnlyList<RewardValue> values, IReadOnlyList<PixelBox> boxes, PixelBox screen, double? exaltedPerDivine, string footer)
    {
        Open(screen);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var right = boxes.Max(box => box.Right) + (int)(TagGap * scale);
        var width = (int)(TagWidth * scale);

        // 오른쪽에 자리가 없으면 목록 왼쪽에 단다.
        var onRight = right + width <= screen.Right;
        var left = onRight ? right : Math.Max(screen.Left, boxes.Min(box => box.Left) - width - (int)(TagGap * scale));
        var top = boxes[0].Top;
        MoveTo(new ScreenPlace(left, top, width, boxes[^1].Bottom - top + (int)(FooterHeight * scale)));
        Draw(values, boxes.Select(box => (Top: (box.Top - top) / scale, Height: box.Height / scale)).ToList(), onRight, exaltedPerDivine, footer);
    }

    /// <summary>보상 목록 없이 게임 화면 위쪽 가운데에 알림만 띄운다.</summary>
    public void ShowMessage(string title, string detail, PixelBox screen)
    {
        Open(screen);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = Math.Min(screen.Width, (int)(520 * scale));
        MoveTo(new ScreenPlace(screen.Left + (screen.Width - width) / 2, screen.Top + screen.Height / 8, width, (int)(110 * scale)));
        canvas.Children.Clear();
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Paint("Gold") });
        text.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Foreground = Paint("Text"), Margin = new Thickness(0, 4, 0, 0) });
        canvas.Children.Add(new Border
        {
            Width = width / scale,
            Background = Paint("Bg"),
            BorderBrush = Paint("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10, 14, 11),
            Child = text,
        });
    }

    /// <summary>가격표를 그린다. rows는 창 안에서의 위치(배율을 나눈 값)다.</summary>
    internal void Draw(IReadOnlyList<RewardValue> values, IReadOnlyList<(double Top, double Height)> rows, bool onRight, double? exaltedPerDivine, string footer)
    {
        canvas.Children.Clear();
        for (var i = 0; i < values.Count; i++)
        {
            Place(PriceTag(values[i], Math.Min(36, rows[i].Height - 4), exaltedPerDivine), rows[i].Top, rows[i].Height, onRight);
        }

        var note = new Border
        {
            Background = Paint("Bg"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 4),
            Opacity = 0.92,
            Child = new TextBlock { Text = footer, FontSize = 11.5, Foreground = Paint("Muted") },
        };
        Place(note, rows[^1].Top + rows[^1].Height + 4, FooterHeight - 6, onRight);
    }

    private void Place(UIElement element, double top, double height, bool onRight)
    {
        var slot = new Grid { Width = TagWidth, Height = height };
        slot.Children.Add(new ContentControl
        {
            Content = element,
            HorizontalAlignment = onRight ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Canvas.SetTop(slot, top);
        canvas.Children.Add(slot);
    }

    private Border PriceTag(RewardValue value, double height, double? exaltedPerDivine)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (value.IsBest)
        {
            line.Children.Add(new Border
            {
                Background = Paint("Gold"),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 1, 6, 2),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "추천", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Paint("Bg") },
            });
        }

        if (value.Exalted is { } exalted)
        {
            line.Children.Add(new TextBlock
            {
                Text = ValuableWindow.PriceText(exalted, exaltedPerDivine),
                FontSize = value.IsBest ? 16 : 14,
                FontWeight = value.IsBest ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = Paint(value.IsBest ? "Gold" : "Text"),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        if (value.Note is { } note)
        {
            line.Children.Add(new TextBlock
            {
                Text = note,
                FontSize = 12,
                Foreground = Paint("Muted"),
                Margin = new Thickness(value.Exalted is null ? 0 : 8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        return new Border
        {
            Height = Math.Max(24, height),
            Background = Paint("Bg"),
            BorderBrush = Paint(value.IsBest ? "Gold" : "Line"),
            BorderThickness = new Thickness(value.IsBest ? 2 : 1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 0, 12, 0),
            Child = line,
        };
    }

    private Brush Paint(string key) => (Brush)FindResource(key);

    /// <summary>먼저 게임이 있는 모니터에 띄워야 그 모니터의 배율을 알 수 있다.</summary>
    private void Open(PixelBox screen)
    {
        if (!IsVisible)
        {
            new WindowInteropHelper(this).EnsureHandle();
            MoveTo(new ScreenPlace(screen.Left, screen.Top, 1, 1));
            Show();
        }
    }

    private void MoveTo(ScreenPlace target)
    {
        place = target;
        SetWindowPos(new WindowInteropHelper(this).Handle, TopmostWindow, place.Left, place.Top, place.Width, place.Height, NoActivateMove);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        // 윈도우가 배율에 맞춰 창 크기를 바꾸는 것을 막고 정한 자리를 지킨다.
        base.OnDpiChanged(oldDpi, newDpi);
        MoveTo(place);
    }

    private const int ExtendedStyle = -20;
    private const long ClickThrough = 0x20;
    private const long ToolWindow = 0x80;
    private const long NoActivate = 0x08000000;
    private const uint NoActivateMove = 0x0010;
    private static readonly IntPtr TopmostWindow = new(-1);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern long GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern long SetWindowLongPtr(IntPtr window, int index, long value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
