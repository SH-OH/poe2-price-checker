using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Poe2PriceChecker.Core.Builds;

namespace Poe2PriceChecker.App.Views;

/// <summary>지도에 이름표를 붙일 칸. Text가 비어 있으면 이름표 없이 색만 칠한다. Tip은 이 칸에 마우스를 올렸을 때 맨 아래에 보일 말이다.</summary>
public sealed record PassiveMark(IReadOnlyList<int> Nodes, string Text, AscendancyState State, string Tip);

/// <summary>
/// 패시브 트리 지도. 이미 찍은 길은 금색, 이번에 찍을 길은 보라색으로 그린다. 무기 세트에만 찍는 길은
/// 게임과 같이 1번은 다홍색, 2번은 초록색이고 이미 찍은 칸은 같은 색을 어둡게 쓴다. 되돌릴 칸은 흰색 점선과 X로 그린다.
/// 주요 패시브에 찍는 순서를 적는다. 끌어서 옮기고 마우스 휠로 확대하며, 칸에 마우스를 올리면 이름과 효과가 뜬다.
/// </summary>
public sealed class PassiveTreeView : FrameworkElement
{
    private const double MinScale = 0.012;
    private const double MaxScale = 0.4;

    private static readonly Brush Back = Frozen(0x12, 0x10, 0x0F);
    private static readonly Brush EdgeBrush = Frozen(0x3A, 0x36, 0x33);
    private static readonly Brush SmallBrush = Frozen(0x57, 0x53, 0x4E);
    private static readonly Brush NotableBrush = Frozen(0x78, 0x71, 0x6C);
    internal static readonly Brush DoneBrush = Frozen(0xC0, 0x9A, 0x66);
    internal static readonly Brush NextBrush = Frozen(0xA7, 0x8B, 0xFA);
    internal static readonly Brush FirstSetBrush = Frozen(0xFF, 0x5A, 0x36);
    internal static readonly Brush FirstSetDoneBrush = Frozen(0x9A, 0x36, 0x20);
    internal static readonly Brush SecondSetBrush = Frozen(0x34, 0xD3, 0x5E);
    internal static readonly Brush SecondSetDoneBrush = Frozen(0x1F, 0x7A, 0x3A);
    internal static readonly Brush RefundBrush = Frozen(0xF5, 0xF5, 0xF4);
    private static readonly Brush LabelBack = Frozen(0x1C, 0x19, 0x17, 0xE6);
    private static readonly Brush LabelText = Frozen(0xE7, 0xE5, 0xE4);
    private static readonly Brush SubtleBrush = Frozen(0xA8, 0xA2, 0x9E);
    private static readonly Brush StatBrush = Frozen(0xA5, 0xB4, 0xFC);
    private static readonly Typeface Face = new(new FontFamily("Malgun Gothic, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static readonly Dictionary<PassiveTree, Drawing> Backgrounds = [];

    private readonly VisualCollection visuals;
    private readonly DrawingVisual baseLayer = new();
    private readonly DrawingVisual routeLayer = new();
    private readonly DrawingVisual labelLayer = new();
    private PassiveTree tree = PassiveTree.Bundled;

    private readonly List<(Point Point, string Text, Brush Brush)> labels = [];
    private Point? start;
    private Rect focus = Rect.Empty;
    private double scale = 0.04;
    private Vector offset;
    private Point? dragFrom;
    private bool fitted;

    private readonly ToolTip tip = new() { MaxWidth = 380, Padding = new Thickness(12, 9, 12, 10) };
    private readonly HashSet<int> doneNodes = [];
    private readonly Dictionary<int, BuildPassives> nextNodes = [];
    private readonly HashSet<int> refundNodes = [];
    private readonly Dictionary<int, PassiveMark> marked = [];
    private string className = string.Empty;
    private PassiveNode? hovered;

    public PassiveTreeView()
    {
        visuals = new VisualCollection(this) { baseLayer, routeLayer, labelLayer };
        ClipToBounds = true;
        Cursor = Cursors.SizeAll;
        DrawBase();

        tip.PlacementTarget = this;
        tip.Placement = PlacementMode.Relative;
        Unloaded += (_, _) => Hover(null);
        SizeChanged += (_, _) =>
        {
            if (fitted && !Fixed)
            {
                UpdateView();
            }
            else
            {
                ShowFocus();
            }
        };
    }

    /// <summary>시작 칸에 마우스를 올렸을 때 보일 말.</summary>
    public string StartText { get; init; } = "내 직업의 시작점";

    /// <summary>true면 끌기와 확대를 하지 않고, 크기가 바뀔 때마다 다시 맞춘다. 휠은 창을 넘기는 데 쓴다. 보통은 트리 전체를 보여 준다.</summary>
    public bool Fixed { get; init; }

    /// <summary>Fixed일 때 트리 전체가 아니라 이번 구간의 길만 보여 준다.</summary>
    public bool FixedOnFocus { get; init; }

    /// <summary>오른쪽 위에 버튼을 얹었는지. 그 자리에는 이름표를 놓지 않는다.</summary>
    public bool HasCornerButton { get; init; }

    protected override int VisualChildrenCount => visuals.Count;

    protected override Visual GetVisualChild(int index) => visuals[index];

    /// <summary>길을 새로 그린다. done은 앞 구간까지 찍은 것, groups는 이번 구간에 찍을 묶음이다.</summary>
    public void Show(string className, TakenPassives done, IReadOnlyList<BuildPassives> groups)
    {
        marked.Clear();
        Draw(className, done, groups, keepView: false);
    }

    /// <summary>
    /// 전직 트리나 아틀라스 트리를 그린다. 아직 찍지 않는 칸에도 순서를 적는다. name은 시작 칸을 찾을 때 쓰는 트리 이름이다.
    /// 같은 트리에서 체크만 바꿀 때는 keepView를 켜서 보던 곳에 그대로 둔다.
    /// </summary>
    public void ShowMarks(PassiveTree shown, string name, IReadOnlyList<PassiveMark> marks, bool keepView = false)
    {
        if (tree != shown)
        {
            tree = shown;
            keepView = false;
            DrawBase();
        }

        marked.Clear();
        foreach (var mark in marks)
        {
            foreach (var id in mark.Nodes)
            {
                marked[id] = mark;
            }
        }

        BuildPassives Group(IEnumerable<int> route, IReadOnlyList<int>? refund = null) => new(string.Empty, [], route.ToList(), Refund: refund);
        IEnumerable<int> In(AscendancyState state) => marks.Where(mark => mark.State == state).SelectMany(mark => mark.Nodes);
        var refund = In(AscendancyState.Refund).ToList();
        var done = new TakenPassives();
        done.Apply(Group(In(AscendancyState.Done).Concat(refund)));
        Draw(name, done, [Group(In(AscendancyState.Now), refund)], keepView);
    }

    private void DrawBase()
    {
        if (!Backgrounds.TryGetValue(tree, out var background))
        {
            Backgrounds[tree] = background = DrawBackground(tree);
        }

        using var context = baseLayer.RenderOpen();
        context.DrawDrawing(background);
    }

    private void Draw(string className, TakenPassives done, IReadOnlyList<BuildPassives> groups, bool keepView)
    {
        labels.Clear();
        Hover(null);
        this.className = className;
        doneNodes.Clear();
        doneNodes.UnionWith(done.All);
        nextNodes.Clear();
        refundNodes.Clear();
        foreach (var group in groups)
        {
            refundNodes.UnionWith(group.Refund ?? []);
            foreach (var routed in group.Route)
            {
                nextNodes[routed] = group;
            }
        }

        focus = Rect.Empty;
        var startId = tree.StartOf(className);
        start = startId is { } id && tree.Find(id) is { } node ? new Point(node.X, node.Y) : null;
        if (start is { } startPoint)
        {
            labels.Add((startPoint, "시작", DoneBrush));
        }

        using (var context = routeLayer.RenderOpen())
        {
            var taken = new HashSet<int>(done.Shared);
            if (startId is { } first)
            {
                taken.Add(first);
            }

            // 무기 세트의 길은 공용 길에 이어지지만, 두 세트끼리는 이어지지 않는다.
            var sets = new[] { 1, 2 }.ToDictionary(set => set, set => done.ActiveIn(set).Except(done.Shared).ToHashSet());
            DrawPath(context, taken, taken, DoneBrush, 26, 40);
            foreach (var (set, own) in sets)
            {
                DrawPath(context, [.. taken, .. own], own, set == 1 ? FirstSetDoneBrush : SecondSetDoneBrush, 26, 40);
            }

            var number = 0;
            foreach (var group in groups)
            {
                var brush = BrushOf(group);
                if (group.Refund is { Count: > 0 } refund)
                {
                    // 되돌린 뒤 이번 구간에 다시 찍는 칸은 새 색으로만 그린다.
                    var gone = refund.Where(node => !nextNodes.ContainsKey(node)).ToHashSet();
                    foreach (var own in sets.Values)
                    {
                        DrawRefund(context, [.. taken, .. own], gone);
                        own.ExceptWith(refund);
                    }

                    taken.ExceptWith(refund);
                    foreach (var spot in refund.Select(tree.Find).OfType<PassiveNode>())
                    {
                        focus.Union(new Point(spot.X, spot.Y));
                    }
                }

                var fresh = group.Route.ToHashSet();
                var all = new HashSet<int>(taken);
                all.UnionWith(fresh);
                if (group.WeaponSet is { } weaponSet && sets.TryGetValue(weaponSet, out var before))
                {
                    all.UnionWith(before);
                }

                DrawPath(context, all, fresh, brush, 40, 62);
                foreach (var notable in group.Notables)
                {
                    number++;
                    if (tree.Find(notable.Node) is { } spot)
                    {
                        labels.Add((new Point(spot.X, spot.Y), $"{number}. {notable.Ko}", brush));
                    }
                }

                foreach (var step in group.Route)
                {
                    if (tree.Find(step) is { } spot)
                    {
                        focus.Union(new Point(spot.X, spot.Y));
                    }
                }

                if (group.WeaponSet is null)
                {
                    taken = all;
                }
            }

            if (focus.IsEmpty)
            {
                foreach (var spot in taken.Select(tree.Find).OfType<PassiveNode>())
                {
                    focus.Union(new Point(spot.X, spot.Y));
                }
            }
        }

        foreach (var mark in marked.Values.Distinct())
        {
            if (mark.Text.Length > 0 && mark.Nodes.Count > 0 && tree.Find(mark.Nodes[^1]) is { } spot)
            {
                labels.Add((new Point(spot.X, spot.Y), mark.Text, BrushOf(mark.State)));
            }
        }

        if (keepView && fitted)
        {
            UpdateView();
        }
        else
        {
            ShowFocus();
        }
    }

    internal static Brush BrushOf(AscendancyState state) => state switch
    {
        AscendancyState.Done => DoneBrush,
        AscendancyState.Now => NextBrush,
        AscendancyState.Refund => RefundBrush,
        _ => SubtleBrush,
    };

    /// <summary>이번에 찍을 묶음의 색. 무기 세트마다 다르다.</summary>
    internal static Brush BrushOf(BuildPassives group) => group.WeaponSet switch
    {
        null => NextBrush,
        1 => FirstSetBrush,
        _ => SecondSetBrush,
    };

    /// <summary>이번 구간의 길이 모두 보이게 맞춘다.</summary>
    public void ShowFocus()
    {
        if (Fixed && !FixedOnFocus)
        {
            ShowWhole();
        }
        else if (!focus.IsEmpty)
        {
            Fit(Rect.Inflate(focus, 500, 400));
        }
    }

    public void ShowWhole()
    {
        var all = Rect.Empty;
        foreach (var node in tree.Nodes)
        {
            all.Union(new Point(node.X, node.Y));
        }

        // 전직 트리는 칸이 적어서, 가장자리 이름표가 들어갈 자리를 남긴다.
        Fit(Fixed ? Rect.Inflate(all, 150, 250) : all);
    }

    /// <summary>주요 패시브 하나를 가운데에 크게 보여 준다.</summary>
    public void ShowNode(int id)
    {
        if (tree.Find(id) is { } node)
        {
            scale = Math.Max(scale, 0.12);
            offset = new Vector(ActualWidth / 2 - node.X * scale, ActualHeight / 2 - node.Y * scale);
            UpdateView();
        }
    }

    public void Zoom(double factor) => ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), factor);

    private void Fit(Rect area)
    {
        if (ActualWidth < 1 || ActualHeight < 1)
        {
            return;
        }

        fitted = true;
        scale = Math.Clamp(Math.Min(ActualWidth / area.Width, ActualHeight / area.Height), MinScale, 0.16);
        offset = new Vector(
            ActualWidth / 2 - (area.X + area.Width / 2) * scale,
            ActualHeight / 2 - (area.Y + area.Height / 2) * scale);
        UpdateView();
    }

    private void ZoomAt(Point at, double factor)
    {
        var next = Math.Clamp(scale * factor, MinScale, MaxScale);
        var world = (at - offset) - new Point();
        world /= scale;
        scale = next;
        offset = (at - new Point()) - world * scale;
        UpdateView();
    }

    private void UpdateView()
    {
        var transform = new MatrixTransform(scale, 0, 0, scale, offset.X, offset.Y);
        transform.Freeze();
        baseLayer.Transform = transform;
        routeLayer.Transform = transform;
        DrawLabels();
    }

    /// <summary>이름표는 확대해도 글자 크기가 그대로여야 해서 볼 때마다 다시 그린다. 겹치면 번호만 적는다.</summary>
    private void DrawLabels()
    {
        var used = new List<Rect>();
        if (HasCornerButton)
        {
            used.Add(new Rect(Math.Max(0, ActualWidth - 42), 0, 42, 40));
        }

        var ring = hovered is { } over ? new Point(over.X * scale + offset.X, over.Y * scale + offset.Y) : (Point?)null;
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var spots = labels.Select(label => new Point(label.Point.X * scale + offset.X, label.Point.Y * scale + offset.Y)).ToList();
        using var context = labelLayer.RenderOpen();
        foreach (var (point, (_, text, brush)) in spots.Zip(labels))
        {
            if (point.X < -20 || point.Y < -20 || point.X > ActualWidth + 20 || point.Y > ActualHeight + 20)
            {
                continue;
            }

            var pen = new Pen(brush, 1.5);
            context.DrawEllipse(Back, pen, point, 6, 6);
            var full = Layout(text, pixelsPerDip);
            var box = Place(point, full, used, spots);
            if (box is null && text.IndexOf('.') is > 0 and var dot)
            {
                full = Layout(text[..dot], pixelsPerDip);
                box = Place(point, full, used, spots) ?? Place(point, full, used, []);
            }

            if (box is not { } spot)
            {
                continue;
            }

            used.Add(spot);
            context.DrawRoundedRectangle(LabelBack, new Pen(brush, 1), spot, 4, 4);
            context.DrawText(full, new Point(spot.X + 6, spot.Y + 2));
        }

        if (ring is { } center)
        {
            context.DrawEllipse(null, new Pen(LabelText, 2), center, 9, 9);
        }
    }

    /// <summary>이름표를 놓을 자리. 다른 이름표와 다른 칸의 동그라미(marks)를 가리지 않는 곳을 찾는다.</summary>
    private Rect? Place(Point point, FormattedText text, List<Rect> used, List<Point> marks)
    {
        var width = text.Width + 12;
        var height = text.Height + 4;
        Rect[] spots =
        [
            new(point.X + 11, point.Y - height / 2, width, height),
            new(point.X - 11 - width, point.Y - height / 2, width, height),
            new(point.X - width / 2, point.Y - 11 - height, width, height),
            new(point.X - width / 2, point.Y + 11, width, height),
        ];
        var bounds = new Rect(2, 2, Math.Max(0, ActualWidth - 4), Math.Max(0, ActualHeight - 4));
        foreach (var spot in spots)
        {
            if (bounds.Contains(spot) && !used.Any(spot.IntersectsWith)
                && !marks.Any(mark => mark != point && Rect.Inflate(spot, 6, 6).Contains(mark)))
            {
                return spot;
            }
        }

        return null;
    }

    private static FormattedText Layout(string text, double pixelsPerDip) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 12, LabelText, pixelsPerDip);

    /// <summary>all 안에서 이어진 줄 가운데 fresh에 닿는 줄과, fresh의 칸을 그린다.</summary>
    private void DrawPath(DrawingContext context, HashSet<int> all, HashSet<int> fresh, Brush brush, double thickness, double radius)
    {
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        foreach (var (from, to) in tree.Edges)
        {
            var a = tree.Nodes[from];
            var b = tree.Nodes[to];
            if (all.Contains(a.Id) && all.Contains(b.Id) && (fresh.Contains(a.Id) || fresh.Contains(b.Id)))
            {
                context.DrawLine(pen, new Point(a.X, a.Y), new Point(b.X, b.Y));
            }
        }

        foreach (var node in fresh.Select(tree.Find).OfType<PassiveNode>())
        {
            var size = node.Kind == PassiveKind.Small ? radius : radius * 1.7;
            context.DrawEllipse(brush, null, new Point(node.X, node.Y), size, size);
        }
    }

    /// <summary>되돌릴 칸은 색을 몰라도 알아보도록 점선과 X로 그린다.</summary>
    private void DrawRefund(DrawingContext context, HashSet<int> all, HashSet<int> gone)
    {
        var line = new Pen(RefundBrush, 22) { DashStyle = new DashStyle([2, 2], 0), DashCap = PenLineCap.Flat };
        line.Freeze();
        foreach (var (from, to) in tree.Edges)
        {
            var a = tree.Nodes[from];
            var b = tree.Nodes[to];
            if (all.Contains(a.Id) && all.Contains(b.Id) && (gone.Contains(a.Id) || gone.Contains(b.Id)))
            {
                context.DrawLine(line, new Point(a.X, a.Y), new Point(b.X, b.Y));
            }
        }

        var cross = new Pen(RefundBrush, 36) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        cross.Freeze();
        foreach (var node in gone.Where(all.Contains).Select(tree.Find).OfType<PassiveNode>())
        {
            var center = new Point(node.X, node.Y);
            var arm = node.Kind == PassiveKind.Small ? 62.0 : 95.0;
            context.DrawEllipse(Back, null, center, arm * 1.5, arm * 1.5);
            context.DrawLine(cross, center + new Vector(-arm, -arm), center + new Vector(arm, arm));
            context.DrawLine(cross, center + new Vector(-arm, arm), center + new Vector(arm, -arm));
        }
    }

    private static Drawing DrawBackground(PassiveTree tree)
    {
        var edges = new StreamGeometry();
        using (var context = edges.Open())
        {
            foreach (var (from, to) in tree.Edges)
            {
                context.BeginFigure(new Point(tree.Nodes[from].X, tree.Nodes[from].Y), isFilled: false, isClosed: false);
                context.LineTo(new Point(tree.Nodes[to].X, tree.Nodes[to].Y), isStroked: true, isSmoothJoin: false);
            }
        }

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(null, new Pen(EdgeBrush, 14), edges));
        group.Children.Add(new GeometryDrawing(SmallBrush, null, Dots(tree.Nodes.Where(node => node.Kind == PassiveKind.Small), 32)));
        group.Children.Add(new GeometryDrawing(NotableBrush, null, Dots(tree.Nodes.Where(node => node.Kind != PassiveKind.Small), 58)));
        group.Freeze();
        return group;
    }

    private static StreamGeometry Dots(IEnumerable<PassiveNode> nodes, double radius)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using var context = geometry.Open();
        foreach (var node in nodes)
        {
            var size = new Size(radius, radius);
            context.BeginFigure(new Point(node.X - radius, node.Y), isFilled: true, isClosed: true);
            context.ArcTo(new Point(node.X + radius, node.Y), size, 0, false, SweepDirection.Clockwise, false, false);
            context.ArcTo(new Point(node.X - radius, node.Y), size, 0, false, SweepDirection.Clockwise, false, false);
        }

        return geometry;
    }

    protected override void OnRender(DrawingContext drawingContext) =>
        drawingContext.DrawRectangle(Back, null, new Rect(RenderSize));

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    /// <summary>마우스와 가장 가까운 칸. 멀면 null. 작게 봐도 고를 수 있게 화면 거리로 잰다.</summary>
    private PassiveNode? NodeAt(Point point)
    {
        PassiveNode? nearest = null;
        var limit = Math.Max(9, 60 * scale);
        var best = limit * limit;
        foreach (var node in tree.Nodes)
        {
            var x = node.X * scale + offset.X - point.X;
            var y = node.Y * scale + offset.Y - point.Y;
            var distance = x * x + y * y;
            if (distance <= best)
            {
                best = distance;
                nearest = node;
            }
        }

        return nearest;
    }

    /// <summary>칸의 이름과 효과를 옆에 띄운다. null이면 감춘다.</summary>
    internal void Hover(PassiveNode? node)
    {
        if (node?.Id == hovered?.Id)
        {
            return;
        }

        hovered = node;
        // 열린 채로 자리를 바꾸면 따라오지 않아서 닫았다가 다시 연다.
        tip.IsOpen = false;
        if (node is { } shown && Describe(shown) is { } content)
        {
            tip.Content = content;
            tip.HorizontalOffset = shown.X * scale + offset.X + 16;
            tip.VerticalOffset = shown.Y * scale + offset.Y + 14;
            tip.IsOpen = true;
        }

        DrawLabels();
    }

    internal FrameworkElement? Describe(PassiveNode node)
    {
        if (node.Kind == PassiveKind.ClassStart)
        {
            return start is { } own && own == new Point(node.X, node.Y) ? Line(StartText, DoneBrush, 14, bold: true) : null;
        }

        if (tree.TextOf(node.Id, className) is not { } text)
        {
            return null;
        }

        var panel = new StackPanel();
        panel.Children.Add(Line(text.Ko, LabelText, 14.5, bold: true));
        var kind = node.Kind switch
        {
            PassiveKind.Keystone => "핵심 노드",
            PassiveKind.Notable => "주요 패시브",
            _ => "작은 노드",
        };
        panel.Children.Add(Line(node.Kind == PassiveKind.JewelSocket ? text.En : $"{text.En} · {kind}", SubtleBrush, 12, bold: false));
        foreach (var stat in text.Stats)
        {
            panel.Children.Add(Line(stat, StatBrush, 13, bold: false, top: 5));
        }

        if (text.En == "Attribute")
        {
            panel.Children.Add(Line("찍을 때 힘, 민첩, 지능 중에서 골라요.", SubtleBrush, 12.5, bold: false, top: 5));
        }

        if (node.Kind == PassiveKind.JewelSocket)
        {
            panel.Children.Add(Line("주얼을 끼우면 주얼에 붙은 옵션을 받아요.", StatBrush, 13, bold: false, top: 5));
        }

        if (marked.TryGetValue(node.Id, out var mark))
        {
            panel.Children.Add(Line(mark.Tip, BrushOf(mark.State), 12.5, bold: true, top: 7));
        }
        else if (nextNodes.TryGetValue(node.Id, out var group))
        {
            var set = group.WeaponSet is { } number ? $" (무기 세트 {number}에만)" : string.Empty;
            var again = refundNodes.Contains(node.Id) ? "되돌린 뒤 다시 찍을" : "찍을";
            panel.Children.Add(Line($"이번 구간에 {again} 칸이에요{set}", BrushOf(group), 12.5, bold: true, top: 7));
        }
        else if (refundNodes.Contains(node.Id))
        {
            panel.Children.Add(Line("이번 구간에 되돌릴 칸이에요", RefundBrush, 12.5, bold: true, top: 7));
        }
        else if (doneNodes.Contains(node.Id))
        {
            panel.Children.Add(Line("앞 구간에서 이미 찍은 칸이에요", DoneBrush, 12.5, bold: true, top: 7));
        }

        return panel;
    }

    private static TextBlock Line(string text, Brush brush, double size, bool bold, double top = 0) => new()
    {
        Text = text,
        Foreground = brush,
        FontFamily = Face.FontFamily,
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, top, 0, 0),
    };

    protected override void OnMouseLeave(MouseEventArgs e) => Hover(null);

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Hover(null);
        if (Fixed)
        {
            return;
        }

        ZoomAt(e.GetPosition(this), e.Delta > 0 ? 1.25 : 0.8);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Fixed)
        {
            return;
        }

        Hover(null);
        dragFrom = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragFrom is { } from && IsMouseCaptured)
        {
            var now = e.GetPosition(this);
            offset += now - from;
            dragFrom = now;
            UpdateView();
        }
        else
        {
            Hover(NodeAt(e.GetPosition(this)));
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        dragFrom = null;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b, byte a = 0xFF)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
