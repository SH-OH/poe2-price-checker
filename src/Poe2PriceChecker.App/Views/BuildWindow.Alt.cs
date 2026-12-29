using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Poe2PriceChecker.Core.Builds;
using Forms = System.Windows.Forms;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 빌드 찾기의 "부캐 키우기" 탭. 내 레벨의 구간에서 앞 구간과 달라진 것만 한 번에 훑어보게 하고, 자세한 내용은 원래 탭으로 보낸다.
/// 체크는 원래 탭과 같은 이름으로 저장해서 어느 쪽에서 체크해도 함께 바뀐다.
/// 좁은 창은 이 탭을 볼 때만 쓴다. 다른 탭은 좁으면 찌그러지므로 넓은 창으로 돌아간다.
/// </summary>
public partial class BuildWindow
{
    /// <summary>좁은 창에서 이 탭을 보고 있는지. 화면의 줄 모양이 이 값에 따라 바뀐다.</summary>
    public static readonly DependencyProperty IsSlimProperty =
        DependencyProperty.Register(nameof(IsSlim), typeof(bool), typeof(BuildWindow), new PropertyMetadata(false));

    private const double WideMinWidth = 720;
    private const double SlimMinWidth = 380;
    private const double SlimWidth = 430;
    private const double SlimMaxWidth = 640;

    private BuildAltView altView;
    private bool placed;
    private WindowPlace? widePlace;
    private double? altReturn;
    private bool showSameSkills;
    private bool showSameGear;
    private TakenPassives currentTaken = new();
    private PassiveMapWindow? mapWindow;

    public bool IsSlim
    {
        get => (bool)GetValue(IsSlimProperty);
        private set => SetValue(IsSlimProperty, value);
    }

    /// <summary>끝낸 것 숨기기, 좁은 창과 그 자리가 바뀌었을 때.</summary>
    internal event Action<BuildAltView>? AltViewChanged;

    /// <summary>함께 뜨는 창의 자리와 크기를 기억하게 한다. Show()를 부르기 전에 부른다.</summary>
    internal Action<Window, string>? RememberPlace { get; init; }

    /// <summary>좁은 창으로 보는 중이면 넓은 창의 자리, 아니면 null.</summary>
    internal WindowPlace? WidePlace => IsSlim ? widePlace : null;

    // ───────────────────────── 요약 ─────────────────────────

    private void ShowAlt(Build shown)
    {
        var level = character!.Level;
        var brief = new StageBrief(shown, stageIndex);
        var stage = brief.Stage;
        var current = Catalog.CurrentBuilds;
        AltCharacterList.ItemsSource = characters
            .Where(item => current.Any(candidate => candidate.Id == item.BuildId))
            .Select(item => new AltCharacter(item, NameOf(item), item == character))
            .Append(new AltCharacter(null, "캐릭터 관리", false))
            .ToList();

        AltStageName.Text = stage.Name;
        AltStageLevels.Text = Levels(stage);
        AltNextText.Text = brief.Next is { } after ? $"'{after.Name}'까지 {stage.To - level + 1}레벨" : "마지막 구간이에요";
        AltLevelBar.Value = (double)(level - stage.From + 1) / (stage.To - stage.From + 1);

        // "무리", "보스전"처럼 이름이 짧은 빌드는 이름 칸을 좁혀서 설명과 가깝게 둔다.
        AltFightList.Tag = stage.Fight.Any(step => step.Name.Length > 11) ? 230d : 136d;
        AltFightList.ItemsSource = stage.Fight;
        AltFightNote.Text = $"{Levels(stage)}에서 스킬을 쓰는 순서예요";

        var needs = brief.IsFirst ? shown.Start.Needs ?? [] : [];
        AltNeedList.ItemsSource = needs.Select(need => new NoteRow(need.Name, need.Detail, null, null) { Prices = PricesOf(need.Prices, need.Item) }).ToList();
        AltNeedSection.Visibility = VisibleIf(needs.Count > 0);

        var quests = StageBrief.QuestsIn(shown, stageIndex, Catalog.Quests);
        var todos = TodosOf(shown, stage, quests);
        AltTodoList.ItemsSource = Unfinished(todos, row => row.Done, AltTodoHidden);
        AltTodoNote.Text = $"{todos.Count}개 중 {todos.Count(row => row.Done)}개 완료";
        var missed = Enumerable.Range(0, stageIndex).Sum(index => MissedIn(shown, index));
        AltQuestButton.Content = missed > 0 ? $"앞 막에서 받았다고 체크하지 않은 퀘스트 보상 {missed}개 보기 ›" : "퀘스트 보상 모두 보기 ›";
        AltQuestButton.Visibility = VisibleIf(missed > 0 || quests.Count > 0);

        var skills = brief.ChangedSkills.Select(skill => SkillOf(shown, skill)).ToList();
        AltSkillList.ItemsSource = Unfinished(skills, row => row.AllDone, AltSkillHidden);
        AltSkillNote.Text = brief.IsFirst ? "처음에 쓰는 것이에요" : brief.ChangedSkills.Count == 0 ? "달라진 스킬이 없어요" : "노란색이 새 젬";
        var sameSkills = brief.SameSkills.Select(skill => SkillOf(shown, skill)).ToList();
        AltSameSkillList.ItemsSource = sameSkills;
        AltSameSkillList.Visibility = VisibleIf(showSameSkills);
        AltSameSkillButton.Content = $"{Arrow(showSameSkills)} 그대로 쓰는 스킬 {sameSkills.Count}개: {string.Join(", ", sameSkills.Select(row => row.Ko))}";
        AltSameSkillButton.Visibility = VisibleIf(sameSkills.Count > 0);
        var dropped = DropsOf(brief);
        AltDroppedList.ItemsSource = dropped;
        AltDroppedNote.Text = dropped.Count > 0 ? $" · 빼기 {dropped.Count}개" : string.Empty;
        AltDroppedGuess.Visibility = VisibleIf(dropped.Any(row => row.Guess));

        var passives = PassivesOf(shown, stage);
        AltPassiveList.ItemsSource = Unfinished(passives, row => row.Done, AltPassiveHidden);
        AltPassiveNote.Text = $"이번 구간 {stage.Passives.Sum(group => group.Route.Count)}포인트";
        AltRefundText.Text = RefundText(stage, "이번 구간에") is { Length: > 0 } refund ? $"{refund} 순서가 중요하니 '자세히'를 눌러 패시브 탭에서 보세요." : string.Empty;
        AltRefundBox.Visibility = VisibleIf(AltRefundText.Text.Length > 0);
        var ascendancy = AscendancyNotes(shown, stage);
        AltAscendancyList.ItemsSource = ascendancy;
        AltPassiveEmpty.Visibility = VisibleIf(passives.Count == 0 && ascendancy.Count == 0);

        AltGearList.ItemsSource = brief.ChangedGear.Select(gear => new GearRow(gear, null)).ToList();
        AltGearNote.Text = brief.IsFirst ? "처음에 볼 장비예요" : brief.ChangedGear.Count == 0 ? "볼 옵션이 달라진 부위가 없어요" : "볼 옵션이 달라진 부위만 펼쳐요";
        AltSameGearList.ItemsSource = brief.SameGear.Select(gear => new GearRow(gear, null)).ToList();
        AltSameGearList.Visibility = VisibleIf(showSameGear);
        AltSameGearButton.Content = $"{Arrow(showSameGear)} 볼 옵션이 그대로인 부위 {brief.SameGear.Count}개: {string.Join(", ", brief.SameGear.Select(gear => gear.Slot))}";
        AltSameGearButton.Visibility = VisibleIf(brief.SameGear.Count > 0);

        ShowAhead(brief);
        AltJumpList.ItemsSource = new List<AltJump>
        {
            new("딜", null, AltFightSection),
            new("할 일", todos.Count(row => !row.Done), AltTodoSection),
            new("젬", skills.Sum(row => row.Left), AltSkillSection),
            new("패시브", passives.Count(row => !row.Done), AltPassiveSection),
            new("장비", null, AltGearSection),
            new("다음", null, AltNextSection),
        }.Where(jump => jump.Section.Visibility == Visibility.Visible).ToList();
    }

    private void ShowAhead(StageBrief brief)
    {
        AltNextSection.Visibility = VisibleIf(brief.Next is not null);
        if (brief.Next is not { } next)
        {
            return;
        }

        AltNextNote.Text = $"레벨 {next.From}부터 '{next.Name}'";
        AltAheadSkillList.ItemsSource = brief.SkillsAhead.Select(skill => skill.Learn > next.From ? $"{skill.Ko} (레벨 {skill.Learn}부터)" : skill.Ko).ToList();
        AltAheadSkillBox.Visibility = VisibleIf(brief.SkillsAhead.Count > 0);
        var refund = RefundText(next, "다음 구간에");
        AltAheadRefundText.Text = $"{refund} 골드를 미리 모아 두세요.";
        AltAheadRefundBox.Visibility = VisibleIf(refund.Length > 0);
        AltBuyList.ItemsSource = brief.BuysAhead.Select(buy => new AltBuy(buy, next)).ToList();
        AltAheadEmpty.Visibility = VisibleIf(brief.SkillsAhead.Count == 0 && refund.Length == 0 && brief.BuysAhead.Count == 0);
    }

    private static string RefundText(BuildStage stage, string when)
    {
        if (stage.Passives.Any(group => group.Reset))
        {
            return $"{when} 패시브를 모두 되돌리고 새로 찍어요.";
        }

        var count = stage.Passives.Sum(group => group.Refund?.Count ?? 0);
        return count == 0 ? string.Empty : $"{when} 패시브를 {count}칸 되돌려요.";
    }

    private static List<DropRow> DropsOf(StageBrief brief) => brief.DroppedSkills.Select(drop => new DropRow(drop)).ToList();

    private static List<string> AscendancyNotes(Build shown, BuildStage stage)
    {
        var notes = new List<string>();
        if (shown.SwapIn(stage) is { } swap)
        {
            notes.Add(swap);
        }

        foreach (var step in shown.AscendancyIn(stage).Steps)
        {
            var state = step.StateIn(stage);
            if (state == AscendancyState.Now)
            {
                notes.Add($"{step.TrialName}에서 '{step.Ko}' 찍기 (레벨 {step.From}쯤)");
            }
            else if (state == AscendancyState.Refund)
            {
                notes.Add($"'{step.Ko}' 되돌리기");
            }
        }

        return notes;
    }

    private List<NotableRow> PassivesOf(Build shown, BuildStage stage)
    {
        var number = 0;
        return stage.Passives
            .SelectMany(group => group.Notables.Select(notable => Checked(new NotableRow(notable, shown.PassiveKey(stage, notable), ++number, false, PassiveTreeView.BrushOf(group)))))
            .ToList();
    }

    /// <summary>할 일에 퀘스트 보상을 합친 목록. 같은 일이 양쪽에 있으면 할 일 줄에 보상을 붙여 한 줄로 만든다.</summary>
    private List<AltTodo> TodosOf(Build shown, BuildStage stage, IReadOnlyList<CampaignQuest> quests)
    {
        var left = quests.ToList();
        var rows = new List<AltTodo>();
        foreach (var todo in stage.Todos)
        {
            var quest = StageBrief.QuestOf(todo, left);
            if (quest is not null)
            {
                left.Remove(quest);
            }

            rows.Add(Checked(new AltTodo(todo, shown.TodoKey(stage, todo), quest, quest is null ? null : shown.QuestKey(quest), PickOf(quest))));
        }

        rows.AddRange(left.Select(quest => Checked(new AltTodo(null, shown.QuestKey(quest), quest, null, PickOf(quest)))));
        return rows;

        string? PickOf(CampaignQuest? quest) => quest is null ? null : shown.QuestPicks.GetValueOrDefault(quest.Id);
    }

    /// <summary>그 구간에서 받았다고 체크하지 않은 퀘스트 보상의 수. 같은 할 일을 끝냈으면 받은 것으로 본다.</summary>
    private int MissedIn(Build shown, int index)
    {
        var stage = shown.Stages[index];
        var quests = StageBrief.QuestsIn(shown, index, Catalog.Quests);
        var received = stage.Todos
            .Where(todo => character!.Done.Contains(shown.TodoKey(stage, todo)))
            .Select(todo => StageBrief.QuestOf(todo, quests))
            .ToHashSet();
        return quests.Count(quest => !received.Contains(quest) && !character!.Done.Contains(shown.QuestKey(quest)));
    }

    private AltSkill SkillOf(Build shown, SkillBrief brief) => new(
        brief,
        brief.Skill.Supports.Select(name => Checked(new SupportChip(name, shown.SupportKey(brief.Skill, name), Catalog.SupportLevelOf(name))
        {
            IsNew = brief.IsNew || brief.NewSupports.Contains(name),
        })).ToList());

    private T Checked<T>(T row) where T : CheckRow
    {
        row.Done = character!.Done.Contains(row.Key);
        return row;
    }

    /// <summary>"끝낸 것 숨기기"를 켰으면 끝낸 줄을 빼고, 몇 개를 뺐는지 hidden에 적는다.</summary>
    private List<T> Unfinished<T>(List<T> rows, Func<T, bool> isDone, Button hidden)
    {
        var shown = altView.HideDone ? rows.Where(row => !isDone(row)).ToList() : rows;
        hidden.Content = $"끝낸 것 {rows.Count - shown.Count}개를 숨겼어요. 누르면 모두 보여요";
        hidden.Visibility = VisibleIf(shown.Count < rows.Count);
        return shown;
    }

    private static string Arrow(bool open) => open ? "▼" : "▶";

    private static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    // ───────────────────────── 누르기 ─────────────────────────

    private void OnAltCheckClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AltTodo { QuestKey: { } questKey } todo && character is not null)
        {
            // 한 줄로 합친 퀘스트는 퀘스트 보상 탭에서도 함께 체크한다.
            _ = todo.Done ? character.Done.Add(questKey) : character.Done.Remove(questKey);
        }

        SaveCheck(sender);
        if (build is { } shown)
        {
            // 개수를 고치면서 줄을 새로 만든다. 키보드로 체크하던 중이면 같은 줄에 초점을 돌려준다.
            var key = ((sender as FrameworkElement)?.DataContext as CheckRow)?.Key;
            var keyboard = (sender as UIElement)?.IsKeyboardFocused == true;
            ShowAlt(shown);
            if (keyboard)
            {
                UpdateLayout();
                CheckBoxes(AltPanel).FirstOrDefault(box => (box.DataContext as CheckRow)?.Key == key)?.Focus();
            }
        }
    }

    private static IEnumerable<CheckBox> CheckBoxes(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is CheckBox box)
            {
                yield return box;
            }

            foreach (var inner in CheckBoxes(child))
            {
                yield return inner;
            }
        }
    }

    private void OnAltCharacterClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AltCharacter row)
        {
            return;
        }

        if (row.Character is not { } next)
        {
            OnBackClick(sender, e);
        }
        else if (next != character)
        {
            next.Tab = Tab.Alt.ToString();
            character = next;
            SaveCharacters();
            Render();
        }
    }

    private void OnAltMoreClick(object sender, RoutedEventArgs e)
    {
        if (Enum.TryParse<Tab>((sender as FrameworkElement)?.Tag as string, out var next))
        {
            OpenTab(next);
        }
    }

    private void OnAltBackClick(object sender, RoutedEventArgs e)
    {
        var offset = altReturn ?? 0;
        OpenTab(Tab.Alt);
        // 창 너비가 함께 바뀌므로, 새 너비로 다시 놓인 다음에 옮겨야 자리가 맞는다.
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => Scroll.ScrollToVerticalOffset(offset));
    }

    private void OnAltJumpClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AltJump jump)
        {
            // 접어 둔 칸으로 가면 펴서 보여 준다. 위의 칸은 그대로 두므로 옮길 자리는 달라지지 않는다.
            jump.Section.IsExpanded = true;
            UpdateLayout();
            Scroll.ScrollToVerticalOffset(jump.Section.TranslatePoint(new Point(0, -10), (UIElement)Scroll.Content).Y);
        }
    }

    private void OnAltSameSkillClick(object sender, RoutedEventArgs e)
    {
        showSameSkills = !showSameSkills;
        RefreshAlt();
    }

    private void OnAltSameGearClick(object sender, RoutedEventArgs e)
    {
        showSameGear = !showSameGear;
        RefreshAlt();
    }

    private void OnAltHideDoneClick(object sender, RoutedEventArgs e) => HideDone(AltHideDone.IsChecked == true);

    private void OnAltShowDoneClick(object sender, RoutedEventArgs e) => HideDone(false);

    private void HideDone(bool hide)
    {
        AltHideDone.IsChecked = hide;
        SaveAltView(altView with { HideDone = hide });
        RefreshAlt();
    }

    private void RefreshAlt()
    {
        if (build is { } shown && tab == Tab.Alt)
        {
            ShowAlt(shown);
        }
    }

    private void SaveAltView(BuildAltView view)
    {
        if (view != altView)
        {
            altView = view;
            AltViewChanged?.Invoke(view);
        }
    }

    // ───────────────────────── 좁은 창 ─────────────────────────

    /// <summary>탭과 창 너비에 따라 위쪽 줄과 버튼을 보이거나 감춘다.</summary>
    private void ShowBars()
    {
        var inBuild = BuildView.Visibility == Visibility.Visible;
        var inAlt = inBuild && tab == Tab.Alt;
        TabBar.Visibility = VisibleIf(inBuild && !IsSlim);
        // 요약에는 "캐릭터 관리"가 따로 있다. 같은 버튼을 빼서 "좁게" 버튼과 이름이 들어갈 자리를 만든다.
        BackButton.Visibility = VisibleIf(inBuild && !inAlt);
        PlannerButton.Visibility = VisibleIf(inBuild && !IsSlim && build?.Planner is not null);
        StepperLabel.Visibility = VisibleIf(!IsSlim);
        // 좁은 창의 윗줄에는 긴 이름이 한 줄에 다 안 들어가므로, 설명 줄을 접고 이름을 두 줄까지 보여 준다.
        SubtitleText.Visibility = VisibleIf(!IsSlim);
        TitleText.TextWrapping = IsSlim ? TextWrapping.Wrap : TextWrapping.NoWrap;
        TitleText.FontSize = IsSlim ? 14 : 16;
        TitleText.MaxHeight = IsSlim ? 40 : double.PositiveInfinity;
        AltJumpBar.Visibility = VisibleIf(inAlt);
        AltBackBar.Visibility = VisibleIf(inBuild && !inAlt && altReturn is not null);
        WidthButton.Visibility = VisibleIf(inAlt);
        WidthButton.Content = IsSlim ? "넓게" : "좁게";
        WidthButton.ToolTip = IsSlim ? "창을 원래 너비로 넓히고 다른 탭도 보여 줘요" : "게임 옆에 두고 볼 수 있게 창을 좁혀요. 다른 탭을 열면 잠시 넓어져요";
    }

    private void OnWidthClick(object sender, RoutedEventArgs e)
    {
        RememberNarrowPlace();
        SaveAltView(altView with { Narrow = !altView.Narrow });
        FitWidth();
        ShowBars();
    }

    private void RememberNarrowPlace()
    {
        if (IsSlim)
        {
            SaveAltView(altView with { NarrowPlace = CurrentPlace });
        }
    }

    private WindowPlace CurrentPlace => new(Left, Top, ActualWidth, ActualHeight);

    /// <summary>좁은 창을 골랐고 "부캐 키우기"를 보고 있을 때만 창을 좁힌다. 나머지는 넓은 창으로 되돌린다.</summary>
    private void FitWidth()
    {
        var slim = altView.Narrow && tab == Tab.Alt && BuildView.Visibility == Visibility.Visible;
        if (!placed || slim == IsSlim)
        {
            return;
        }

        if (slim)
        {
            // 처음 열 때는 아직 그리기 전이라 ActualWidth가 0이다.
            var wide = new WindowPlace(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            widePlace = wide;
            IsSlim = true;
            MinWidth = SlimMinWidth;
            MaxWidth = SlimMaxWidth;
            Place(altView.NarrowPlace is { } saved && WindowMemory.IsReachable(saved, WindowMemory.AllScreens)
                ? saved
                : wide with { Left = OnRightHalf(wide) ? wide.Left + wide.Width - SlimWidth : wide.Left, Width = SlimWidth });
        }
        else
        {
            RememberNarrowPlace();
            var narrow = CurrentPlace;
            var width = Math.Max(WideMinWidth, widePlace?.Width ?? WideMinWidth);
            var height = widePlace?.Height ?? narrow.Height;
            var right = OnRightHalf(narrow);
            IsSlim = false;
            MaxWidth = double.PositiveInfinity;
            MinWidth = WideMinWidth;
            // 좁은 창이 붙어 있던 쪽 가장자리를 그대로 두고 넓힌다. 화면을 벗어나면 안으로 옮긴다.
            var area = ScreenOf(narrow);
            Place(new WindowPlace(
                Math.Max(area.Left, Math.Min(right ? narrow.Left + narrow.Width - width : narrow.Left, area.Right - width)),
                Math.Max(area.Top, Math.Min(narrow.Top, area.Bottom - height)),
                width,
                height));
        }
    }

    private void Place(WindowPlace place)
    {
        Width = Math.Clamp(place.Width, MinWidth, MaxWidth);
        Height = Math.Max(MinHeight, place.Height);
        Left = place.Left;
        Top = place.Top;
    }

    private bool OnRightHalf(WindowPlace place)
    {
        var area = ScreenOf(place);
        return place.Left + place.Width / 2 > area.Left + area.Width / 2;
    }

    /// <summary>창 가운데가 있는 모니터에서 작업 표시줄을 뺀 넓이(DIP).</summary>
    private Rect ScreenOf(WindowPlace place)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var center = new System.Drawing.Point((int)((place.Left + place.Width / 2) * dpi.DpiScaleX), (int)((place.Top + place.Height / 2) * dpi.DpiScaleY));
        var area = Forms.Screen.FromPoint(center).WorkingArea;
        return new Rect(area.X / dpi.DpiScaleX, area.Y / dpi.DpiScaleY, area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
    }

    // ───────────────────────── 패시브 트리 크게 보기 ─────────────────────────

    private void OnMapPopupClick(object sender, RoutedEventArgs e)
    {
        if (mapWindow is null)
        {
            mapWindow = new PassiveMapWindow { Owner = this };
            mapWindow.Closed += (_, _) => mapWindow = null;
            RememberPlace?.Invoke(mapWindow, "PassiveMap");
            ShowMapWindow();
            mapWindow.Show();
        }

        mapWindow.Activate();
    }

    private void ShowMapWindow()
    {
        if (mapWindow is not null && build is { } shown)
        {
            var stage = shown.Stages[stageIndex];
            mapWindow.Show(shown, stage, Levels(stage), currentTaken);
        }
    }

    // ───────────────────────── 화면에 묶는 줄 ─────────────────────────

    /// <summary>위쪽의 캐릭터 버튼. Character가 null이면 캐릭터 목록으로 간다.</summary>
    private sealed class AltCharacter(BuildCharacter? character, string name, bool selected)
    {
        public BuildCharacter? Character { get; } = character;
        public string Name { get; } = name;
        public string Level { get; } = character is null ? string.Empty : $"  {character.Level}";
        public bool Selected { get; } = selected;
    }

    /// <summary>칸으로 바로 가는 버튼. Left는 남은 개수이고, 셀 것이 없는 칸이면 null이다.</summary>
    private sealed class AltJump(string name, int? left, Expander section)
    {
        public string Name { get; } = name;
        public string Count { get; } = left switch { null => string.Empty, 0 => " ✓", _ => $" {left}" };
        public Brush Brush { get; } = left == 0 ? DoneCount : LeftCount;
        public Expander Section { get; } = section;

        private static readonly Brush LeftCount = Frozen(0xE7, 0xB4, 0x78);
        private static readonly Brush DoneCount = Frozen(0x4A, 0xDE, 0x80);
    }

    /// <summary>할 일 한 줄. 퀘스트 보상만 있는 줄이면 todo가 null이고, 할 일과 퀘스트를 합친 줄이면 questKey가 있다.</summary>
    private sealed class AltTodo(BuildTodo? todo, string key, CampaignQuest? quest, string? questKey, string? pick) : CheckRow(key, false, null), IPricedRow
    {
        public string? QuestKey { get; } = questKey;
        public string What { get; } = todo?.What ?? quest!.Todo;
        public string? Why { get; } = todo?.Why ?? quest?.Tip;
        public string Area { get; } = quest is null ? string.Empty : $"{quest.Area} · 지역 레벨 {quest.AreaLevel}";
        public string Reward { get; } = quest?.Reward ?? string.Empty;
        public string Pick { get; } = pick is null ? string.Empty : $"추천: {pick}";
        public IReadOnlyList<BuildPrice> Prices { get; } = todo is null ? [] : PricesOf(todo.Prices, todo.Item);
        public Visibility PriceVisibility => PriceChoice.VisibilityOf(Prices);
        public string PriceTip => PriceChoice.TipOf(Prices);
    }

    private sealed class AltSkill(SkillBrief brief, IReadOnlyList<SupportChip> supports)
    {
        public string Ko { get; } = brief.Skill.Ko;
        public string Use { get; } = brief.Skill.Use;
        public string NewText { get; } = brief.IsNew ? " 새로" : string.Empty;
        public IReadOnlyList<SupportChip> Supports { get; } = supports;
        public bool AllDone { get; } = supports.Count > 0 && supports.All(support => support.Done);

        /// <summary>아직 끼우지 않은 젬의 수.</summary>
        public int Left { get; } = supports.Count(support => !support.Done);

        public string Facts { get; } = string.Concat(
            brief.Skill.FromItem ? " 장비에 붙은 스킬" : string.Empty,
            brief.Skill.Learn is > 1 and var learn ? $" 레벨 {learn}부터" : string.Empty,
            brief.Skill.WeaponSet is { } set ? $" 무기 세트 {set}" : string.Empty);

        public string Note { get; } = brief.OldSupports.Count > 0 ? $"빼는 젬: {string.Join(", ", brief.OldSupports)}"
            : supports.Count == 0 && !brief.Skill.FromItem ? "보조 젬 없이 써도 돼요"
            : string.Empty;
    }

    /// <summary>이제 빼는 스킬 한 줄. 스킬 탭에서도 쓴다.</summary>
    private sealed class DropRow(SkillDrop drop)
    {
        public string Ko { get; } = drop.Skill.Ko;
        public string Instead { get; } = drop.Reason?.Instead is { } skill ? $"대신 {skill}  " : string.Empty;
        public bool Guess { get; } = drop.Reason is { Guess: true };
        public string Why { get; } = drop.Reason is { } reason ? reason.Guess ? $"{reason.Why} (추정)" : reason.Why : string.Empty;
        public string Again { get; } = drop.AgainFrom is { } level ? $"레벨 {level}부터 다시 써요. 젬은 버리지 마세요" : string.Empty;
    }

    private sealed class AltBuy(BuyAhead buy, BuildStage stage) : IPricedRow
    {
        public string Slot { get; } = buy.Slot;
        public string Name { get; } = buy.Price.Item?.Ko ?? buy.Price.Label;
        public IReadOnlyList<BuildPrice> Prices { get; } = [buy.Price];
        public BuildStage? PriceStage { get; } = stage;
        public Visibility PriceVisibility => PriceChoice.VisibilityOf(Prices);
        public string PriceTip => PriceChoice.TipOf(Prices);
    }
}
