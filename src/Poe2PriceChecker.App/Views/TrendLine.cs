using System.Windows;
using System.Windows.Media;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 화폐 시세표의 작은 7일 선. 받은 값을 곧은 선으로 잇고 꺾인 자리를 둥글리지 않는다.
/// 가로 점선은 7일 전 가격(0%)이라, 선이 그 위에 있으면 오른 것이고 아래에 있으면 내린 것이다.
/// </summary>
public sealed class TrendLine : FrameworkElement
{
    /// <summary>변동이 이보다 작으면(%) 높이를 꽉 채우지 않는다. 1%짜리 흔들림이 크게 보이지 않게 하려는 것.</summary>
    private const double MinSpan = 10;

    private const double LineWidth = 2;
    private const double EndSize = 6;

    private static readonly Pen BaseLine = MakeBaseLine();

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(TrendLine), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(TrendLine), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>7일 전 가격과 견준 변동(%). 오래된 것부터.</summary>
    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnRender(DrawingContext context)
    {
        // 선이 없는 빈자리에 마우스를 올려도 설명이 뜨게 투명하게 칠해 둔다.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Values is not { Count: >= 2 } values || ActualWidth < 20 || ActualHeight < 10)
        {
            return;
        }

        var low = Math.Min(0, values.Min());
        var high = Math.Max(0, values.Max());
        var missing = MinSpan - (high - low);
        if (missing > 0)
        {
            low -= missing / 2;
            high += missing / 2;
        }

        const double Margin = EndSize / 2;
        var width = ActualWidth - (2 * Margin);
        var height = ActualHeight - (2 * Margin);
        double Y(double value) => Margin + ((high - value) / (high - low) * height);
        Point At(int index) => new(Margin + (width * index / (values.Count - 1)), Y(values[index]));

        var zero = Math.Floor(Y(0)) + 0.5;
        context.DrawLine(BaseLine, new Point(0, zero), new Point(ActualWidth, zero));

        var line = new StreamGeometry();
        using (var draw = line.Open())
        {
            draw.BeginFigure(At(0), isFilled: false, isClosed: false);
            for (var index = 1; index < values.Count; index++)
            {
                draw.LineTo(At(index), isStroked: true, isSmoothJoin: false);
            }
        }

        line.Freeze();
        context.DrawGeometry(null, new Pen(Stroke, LineWidth) { LineJoin = PenLineJoin.Miter, StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat }, line);

        // 지금 값은 네모로 짚어 준다.
        var last = At(values.Count - 1);
        context.DrawRectangle(Stroke, null, new Rect(last.X - (EndSize / 2), last.Y - (EndSize / 2), EndSize, EndSize));
    }

    private static Pen MakeBaseLine()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x78, 0x71, 0x6C));
        var pen = new Pen(brush, 1) { DashStyle = new DashStyle([3, 3], 0) };
        pen.Freeze();
        return pen;
    }
}
