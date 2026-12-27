using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Poe2PriceChecker.App.Native;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 보상 목록 자리를 직접 고르는 창. 방금 읽은 게임 화면을 멈춘 그림으로 깔고, 그 위에서 마우스로 네모를 그린다.
/// </summary>
internal sealed class RewardAreaWindow : Window
{
    private readonly Canvas canvas = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross };
    private readonly Rectangle box = new() { StrokeThickness = 2, Visibility = Visibility.Collapsed };
    private readonly Path shade = new() { Fill = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)) };
    private Point start;

    /// <param name="bounds">게임 화면의 자리 (WPF 좌표).</param>
    public RewardAreaWindow(ScreenShot shot, Rect bounds)
    {
        Title = "보상 목록 자리 고르기";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        (Left, Top, Width, Height) = (bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        FontFamily = new FontFamily("Malgun Gothic, Segoe UI");
        box.Stroke = (Brush)FindResource("Gold");

        var picture = BitmapSource.Create(shot.Width, shot.Height, 96, 96, PixelFormats.Bgr32, null, shot.Bgr, shot.Width * 4);
        var root = new Grid();
        root.Children.Add(new Image { Source = picture, Stretch = Stretch.Fill });
        root.Children.Add(shade);
        canvas.Children.Add(box);
        root.Children.Add(canvas);
        root.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 40, 0, 0),
            Padding = new Thickness(18, 10, 18, 12),
            CornerRadius = new CornerRadius(6),
            Background = (Brush)FindResource("Bg"),
            BorderBrush = (Brush)FindResource("Gold"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "보상 이름이 모두 들어가게 마우스로 끌어 네모를 그려 주세요. Esc를 누르면 그만둡니다.",
                FontSize = 15,
                Foreground = (Brush)FindResource("Text"),
            },
        });
        Content = root;
        Loaded += (_, _) =>
        {
            Shade(Rect.Empty);
            Activate();
        };

        canvas.MouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(canvas);
            canvas.CaptureMouse();
        };
        canvas.MouseMove += (_, e) =>
        {
            if (canvas.IsMouseCaptured)
            {
                Draw(new Rect(start, e.GetPosition(canvas)));
            }
        };
        canvas.MouseLeftButtonUp += (_, e) => Finish(new Rect(start, e.GetPosition(canvas)));
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
    }

    /// <summary>고른 자리. 그만두었으면 null.</summary>
    public RewardArea? Area { get; private set; }

    private void Finish(Rect chosen)
    {
        canvas.ReleaseMouseCapture();
        chosen.Intersect(new Rect(0, 0, canvas.ActualWidth, canvas.ActualHeight));
        if (chosen.IsEmpty || chosen.Width < 60 || chosen.Height < 30)
        {
            // 실수로 한 번 누른 것이면 다시 그리게 둔다.
            box.Visibility = Visibility.Collapsed;
            Shade(Rect.Empty);
            return;
        }

        Area = new RewardArea(
            chosen.Left / canvas.ActualWidth, chosen.Top / canvas.ActualHeight,
            chosen.Right / canvas.ActualWidth, chosen.Bottom / canvas.ActualHeight);
        Close();
    }

    private void Draw(Rect chosen)
    {
        box.Visibility = Visibility.Visible;
        (box.Width, box.Height) = (chosen.Width, chosen.Height);
        Canvas.SetLeft(box, chosen.Left);
        Canvas.SetTop(box, chosen.Top);
        Shade(chosen);
    }

    /// <summary>고른 자리만 밝게 남긴다.</summary>
    private void Shade(Rect hole) => shade.Data = new CombinedGeometry(
        GeometryCombineMode.Exclude,
        new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)),
        hole.IsEmpty ? Geometry.Empty : new RectangleGeometry(hole));
}
