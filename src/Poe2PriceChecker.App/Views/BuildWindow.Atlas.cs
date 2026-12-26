using System.Windows;
using System.Windows.Media;
using Poe2PriceChecker.Core.Builds;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 빌드 찾기의 아틀라스 탭. 엔드게임에서 찍는 아틀라스 패시브를 트리마다 찍는 순서와 까닭으로 보여 준다.
/// 내용은 모든 빌드가 같지만, 어디까지 찍었는지는 캐릭터마다 체크한다.
/// </summary>
public partial class BuildWindow
{
    private AtlasTree? atlasTree;

    private void ShowAtlas()
    {
        if (Catalog.Atlas is not { } atlas || character is null)
        {
            AtlasSourceSection.Visibility = Visibility.Collapsed;
            return;
        }

        AtlasPointList.ItemsSource = atlas.Points.Select(Plain).ToList();
        AtlasMasterList.ItemsSource = atlas.Masters.Select(Plain).ToList();
        AtlasMastersNote.Text = atlas.MastersNote;
        AtlasGuideList.ItemsSource = Catalog.CurrentAtlasGuides.Select(guide => new GuideRow(guide)).ToList();
        AtlasSourceNote.Text = atlas.SourceNote ?? string.Empty;
        AtlasSourceSection.Visibility = Visibility.Visible;
        ShowAtlasLevel();
        ShowAtlasTree(atlas.Trees.FirstOrDefault(tree => tree.Id == character.AtlasTree) ?? atlas.Trees[0], keepView: false);

        static NoteRow Plain(BuildNote note) => new(note.Name, note.How, note.When, null);
    }

    /// <summary>아틀라스가 아직 안 열릴 레벨이면 알려 준다.</summary>
    private void ShowAtlasLevel() =>
        AtlasEarlyBox.Visibility = character?.Level < BuildAtlas.OpensAt ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>트리 하나를 그린다. 체크만 바뀌었을 때는 keepView로 지도에서 보던 곳을 지킨다.</summary>
    private void ShowAtlasTree(AtlasTree shown, bool keepView)
    {
        if (Catalog.Atlas is not { } atlas || character is not { } current)
        {
            return;
        }

        atlasTree = shown;
        var progress = new AtlasProgress(shown, current.Done);
        AtlasTreeList.ItemsSource = atlas.Trees.Select(tree => new AtlasTreeChoice(tree, new AtlasProgress(tree, current.Done), tree == shown)).ToList();
        AtlasSummary.Text = shown.Summary;
        AtlasProgressText.Text = $"{shown.Points}포인트 중 {progress.Taken.Count}포인트";

        var map = PassiveTree.Atlas(shown.Name);
        var number = 0;
        var phases = shown.Phases.Select(phase => new AtlasPhaseRow(
            phase,
            phase.Steps.Select((step, index) =>
            {
                var state = progress.Done.Contains(step) ? AscendancyState.Done : phase == progress.Phase ? AscendancyState.Now : AscendancyState.Later;
                return new AtlasStepRow(step, shown.Key(step), ++number, index == 0, state, map?.TextOf(step.Node, shown.Name)) { Done = state == AscendancyState.Done };
            }).ToList(),
            this,
            $"{current.Id}/{shown.Key(phase.Steps[0])}")).ToList();
        AtlasPhaseList.ItemsSource = phases;

        var next = phases.SelectMany(phase => phase.Steps).FirstOrDefault(row => row.Step == progress.Next);
        AtlasNextBox.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        AtlasNextTitle.Text = next is null ? string.Empty : $"다음에 찍을 칸: {next.Ko} ({next.Cost})";
        AtlasNextWhy.Text = next is null ? string.Empty : next.Pick.Length == 0 ? next.Why : $"{next.Why} 고르기: {next.Pick}";

        // 게임에서 캐릭터끼리 아틀라스를 함께 쓰는지는 확인하지 못해서, 가져올지는 사용자가 정한다.
        var others = current.HasAtlas ? [] : characters.Where(other => other != current && other.HasAtlas).Select(other => new AtlasCopy(other, NameOf(other))).ToList();
        AtlasCopyList.ItemsSource = others;
        AtlasCopyBox.Visibility = others.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var free = map is null ? [] : atlas.Free.Where(node => map.Find(node.Node) is not null).ToList();
        AtlasFreeList.ItemsSource = free.Select(node => new NoteRow(map!.TextOf(node.Node, shown.Name)?.Ko ?? string.Empty, string.Join("\n", map.TextOf(node.Node, shown.Name)?.Stats ?? []), $"'{node.Place}'에 처음 들어가면", null)).ToList();
        AtlasFreeSection.Visibility = free.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AtlasCautionList.ItemsSource = shown.Cautions;

        AtlasMapTitle.Text = progress.Phase is { } now ? $"{shown.Name} 트리: 지금은 '{now.Name}'" : $"{shown.Name} 트리: 다 찍었어요";
        AtlasMapSection.Visibility = map is null ? Visibility.Collapsed : Visibility.Visible;
        if (map is not null)
        {
            var marks = phases.SelectMany(phase => phase.Steps.Select(row => new PassiveMark(
                    row.Step.Route,
                    row.State == AscendancyState.Now ? $"{row.Number} {row.Ko}" : string.Empty,
                    row.State,
                    row.State switch
                    {
                        AscendancyState.Done => "찍었다고 체크한 칸이에요",
                        AscendancyState.Now => $"지금 구간에 찍을 칸이에요 ({row.Number} {row.Ko})",
                        _ => $"'{phase.Name}'에 찍을 칸이에요 ({row.Number} {row.Ko})",
                    })))
                .Concat(free.Select(node => new PassiveMark([node.Node], string.Empty, AscendancyState.Later, $"포인트 없이 '{node.Place}'에 처음 들어가면 켜져요")))
                .ToList();
            AtlasMap.ShowMarks(map, shown.Name, marks, keepView);
        }
    }

    private string NameOf(BuildCharacter item) => item.DisplayName(BuildOf(item)?.Name ?? "다른 캐릭터");

    private void OnAtlasTreeClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AtlasTreeChoice choice && character is not null)
        {
            character.AtlasTree = choice.Tree.Id;
            ShowAtlasTree(choice.Tree, keepView: false);
            SaveCharacters();
        }
    }

    private void OnAtlasStepClick(object sender, RoutedEventArgs e)
    {
        SaveCheck(sender);
        RefreshAtlas();
    }

    /// <summary>이미 많이 찍은 사람이 하나씩 누르지 않게, 구간을 한꺼번에 체크하거나 지운다.</summary>
    private void OnAtlasPhaseClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AtlasPhaseRow row || character is null)
        {
            return;
        }

        var keys = row.Steps.Select(step => step.Key).ToList();
        if (row.AllDone)
        {
            character.Done.ExceptWith(keys);
        }
        else
        {
            character.Done.UnionWith(keys);
        }

        SaveCharacters();
        RefreshAtlas();
    }

    private void OnAtlasCopyClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AtlasCopy copy && character is not null)
        {
            character.CopyAtlasFrom(copy.From);
            SaveCharacters();
            RefreshAtlas();
            AtlasMap.ShowFocus();
        }
    }

    private void RefreshAtlas()
    {
        if (atlasTree is { } shown)
        {
            ShowAtlasTree(shown, keepView: true);
        }
    }

    private void OnAtlasStepShowClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AtlasStepRow row)
        {
            ShowOnAtlasMap(row.Step.Node);
        }
    }

    private void OnAtlasNextClick(object sender, RoutedEventArgs e)
    {
        if (atlasTree is { } shown && character is not null && new AtlasProgress(shown, character.Done).Next is { } next)
        {
            ShowOnAtlasMap(next.Node);
        }
    }

    private void ShowOnAtlasMap(int node)
    {
        AtlasMapSection.IsExpanded = true;
        UpdateLayout();
        AtlasMap.ShowNode(node);
        AtlasMap.BringIntoView();
    }

    private void OnAtlasFocusClick(object sender, RoutedEventArgs e) => AtlasMap.ShowFocus();

    private void OnAtlasWholeClick(object sender, RoutedEventArgs e) => AtlasMap.ShowWhole();

    private void OnAtlasZoomInClick(object sender, RoutedEventArgs e) => AtlasMap.Zoom(1.4);

    private void OnAtlasZoomOutClick(object sender, RoutedEventArgs e) => AtlasMap.Zoom(1 / 1.4);

    private sealed record AtlasCopy(BuildCharacter From, string Name)
    {
        public string Text => $"'{Name}'에서 가져오기";
    }

    private sealed class AtlasTreeChoice(AtlasTree tree, AtlasProgress progress, bool selected)
    {
        public AtlasTree Tree { get; } = tree;
        public string Name { get; } = tree.Name;
        public string Progress { get; } = $"{progress.Taken.Count}/{tree.Points}";
        public bool Selected { get; } = selected;
    }

    private sealed class AtlasPhaseRow(AtlasPhase phase, IReadOnlyList<AtlasStepRow> steps, BuildWindow window, string foldKey) : FoldRow(window, foldKey)
    {
        public string Name { get; } = phase.Name;
        public string When { get; } = phase.When;
        public string Note { get; } = phase.Note;
        public IReadOnlyList<AtlasStepRow> Steps { get; } = steps;
        public bool AllDone { get; } = steps.All(step => step.Done);
        public string Progress { get; } = $"{phase.Points}포인트 중 {steps.Where(step => step.Done).Sum(step => step.Step.Route.Count)}";
        public string AllText => AllDone ? "체크 지우기" : "모두 찍었어요";
    }

    private sealed class AtlasStepRow(AtlasStep step, string key, int number, bool first, AscendancyState state, PassiveText? text) : CheckRow(key, first, null)
    {
        public AtlasStep Step { get; } = step;
        public AscendancyState State { get; } = state;
        public Brush Brush { get; } = PassiveTreeView.BrushOf(state);
        public string Number { get; } = $"{number}.";
        public string Ko { get; } = text?.Ko ?? "새로 생긴 칸";
        public string En { get; } = text?.En ?? string.Empty;
        public string Cost { get; } = $"{step.Route.Count}포인트";
        public string Why { get; } = step.Why;
        public string Pick { get; } = step.Pick ?? string.Empty;
        public string PickWhy { get; } = step.PickWhy ?? string.Empty;
        public Visibility PickVisibility { get; } = step.Pick is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
