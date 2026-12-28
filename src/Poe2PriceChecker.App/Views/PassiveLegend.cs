using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Poe2PriceChecker.Core.Builds;

namespace Poe2PriceChecker.App.Views;

/// <summary>패시브 트리 지도의 색 설명. 이번 구간에 나오는 색만 적는다.</summary>
public sealed class PassiveLegend : WrapPanel
{
    public void Show(TakenPassives taken, IReadOnlyList<BuildPassives> groups)
    {
        Children.Clear();
        Add("이미 찍은 길", Dot(PassiveTreeView.DoneBrush));
        Add("이번에 찍을 길", Dot(PassiveTreeView.NextBrush));
        if (groups.Any(group => group.WeaponSet == 1))
        {
            Add("무기 세트 1에만 찍을 길", Dot(PassiveTreeView.FirstSetBrush));
        }

        if (groups.Any(group => group.WeaponSet == 2))
        {
            Add("무기 세트 2에만 찍을 길", Dot(PassiveTreeView.SecondSetBrush));
        }

        if (taken.All.Count > taken.Shared.Count)
        {
            Add("이미 찍은 무기 세트 1, 2", Dot(PassiveTreeView.FirstSetDoneBrush), Dot(PassiveTreeView.SecondSetDoneBrush));
        }

        if (groups.Any(group => group.Refund is { Count: > 0 }))
        {
            Add("되돌릴 칸", new Path
            {
                Data = Geometry.Parse("M1,1 L10,10 M10,1 L1,10"),
                Stroke = PassiveTreeView.RefundBrush,
                StrokeThickness = 2.4,
                Width = 11,
                Height = 11,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        Children.Add(Label("칸에 마우스를 올리면 설명이 떠요. 끌어서 옮기고, 휠로 확대해요", "Faint", default));
    }

    private void Add(string text, params UIElement[] marks)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var mark in marks)
        {
            item.Children.Add(mark);
        }

        item.Children.Add(Label(text, "Muted", new Thickness(3, 0, 16, 0)));
        Children.Add(item);
    }

    private static Ellipse Dot(Brush brush) => new() { Width = 11, Height = 11, Fill = brush, Margin = new Thickness(0, 0, 3, 0) };

    private static TextBlock Label(string text, string brush, Thickness margin)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
        label.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return label;
    }
}
