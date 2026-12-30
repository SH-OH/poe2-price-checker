using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Poe2PriceChecker.Core.Builds;

namespace Poe2PriceChecker.App.Views;

/// <summary>
/// 빌드 찾기. 키우는 캐릭터마다 레벨과 빌드를 기억하고, 시작 조건, 할 일, 스킬, 패시브, 장비, 퀘스트 보상, 엔드게임을 탭으로 보여 준다.
/// 최신 패치 뒤에 갱신된 가이드가 있는 빌드만 보여 주고, 마지막으로 본 뒤 바뀐 곳에는 표시를 붙인다.
/// </summary>
public partial class BuildWindow : Window
{
    /// <summary>바뀐 곳을 처음부터 다 펼치지 않고 이만큼만 보여 준다.</summary>
    private const int ShortChangeList = 3;

    private static readonly Brush GoodBack = Frozen(0x10, 0x23, 0x1A);
    private static readonly Brush GoodLine = Frozen(0x1F, 0x5B, 0x3A);
    private static readonly Brush WarnBack = Frozen(0x2A, 0x22, 0x12);
    private static readonly Brush WarnLine = Frozen(0x7A, 0x5B, 0x1C);

    private enum Tab
    {
        Alt,
        Start,
        Todo,
        Skill,
        Passive,
        Gear,
        Quest,
        Endgame,
        Atlas,
        Help,
    }

    private static readonly (Tab Tab, string Name)[] Tabs =
    [
        (Tab.Alt, "부캐 키우기"), (Tab.Start, "시작하기"), (Tab.Todo, "할 일"), (Tab.Skill, "스킬"), (Tab.Passive, "패시브"),
        (Tab.Gear, "장비"), (Tab.Quest, "퀘스트 보상"), (Tab.Endgame, "엔드게임"), (Tab.Atlas, "아틀라스"), (Tab.Help, "도움말"),
    ];

    private readonly BuildCatalogClient client;
    private readonly BuildSeenStore seen;
    private readonly List<BuildCharacter> characters;
    private readonly HashSet<string> folded;
    private Build? build;
    private BuildCharacter? character;
    private int stageIndex;
    private Tab tab;
    private IReadOnlyList<BuildChange> changes = [];
    private bool allChanges;
    private bool checking = true;
    private bool checkFailed;

    public BuildWindow(BuildCatalogClient client, BuildSeenStore seen, IEnumerable<BuildCharacter> characters, string? characterId, IEnumerable<string>? folded = null,
        BuildAltView? altView = null)
    {
        InitializeComponent();
        this.altView = altView ?? new BuildAltView();
        AltHideDone.IsChecked = this.altView.HideDone;
        this.client = client;
        this.seen = seen;
        this.characters = [.. characters];
        foreach (var item in this.characters)
        {
            item.Level = Math.Clamp(item.Level, 1, 100);
        }

        character = this.characters.Find(item => item.Id == characterId);
        this.folded = new HashSet<string>(folded ?? [], StringComparer.Ordinal);
        foreach (var section in Sections(this))
        {
            section.IsExpanded = !this.folded.Contains((string)section.Tag);
        }

        AddHandler(Expander.ExpandedEvent, new RoutedEventHandler(OnSectionToggled));
        AddHandler(Expander.CollapsedEvent, new RoutedEventHandler(OnSectionToggled));
        PreviewKeyDown += (_, e) =>
        {
            // 이름을 바꾸거나 지울지 묻는 중이면 그것만 취소한다.
            if (e.Key == Key.Escape && !CancelCharacterEdit())
            {
                Close();
            }
        };
        // 창을 보여 주기 직전에 자리가 정해진다. 그때 좁은 창으로 바꿔야 넓은 창이 잠깐 비치지 않는다.
        SourceInitialized += (_, _) =>
        {
            placed = true;
            FitWidth();
            ShowBars();
        };
        Closing += (_, _) => RememberNarrowPlace();
        Closed += (_, _) => SaveCharacters();
        Loaded += async (_, _) => await RefreshAsync();
        Render();
    }

    /// <summary>캐릭터의 레벨, 탭, 체크 등이나 보고 있는 캐릭터(없으면 null)가 바뀌었을 때.</summary>
    public event Action<List<BuildCharacter>, string?>? CharactersChanged;

    /// <summary>접은 구역이 바뀌었을 때.</summary>
    public event Action<List<string>>? FoldedChanged;

    /// <summary>"시세 보기"를 눌렀을 때. 두 번째 값은 찰 수 있는 레벨이고, 레벨과 상관없으면 null이다.</summary>
    public event Action<BuildPrice, int?>? PriceRequested;

    private BuildCatalog Catalog => client.Current;

    private async Task RefreshAsync()
    {
        var before = Catalog.Revision;
        try
        {
            checkFailed = !await client.RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"[빌드] 목록 확인 중 오류: {ex}");
            checkFailed = true;
        }

        checking = false;
        // 이름을 쓰는 중에 목록을 다시 그리면 쓰던 것이 사라지므로, 그때는 다음에 그린다.
        if (Catalog.Revision != before && !EditingCharacter)
        {
            // 기다리는 사이 캐릭터 목록으로 돌아갔으면 목록에 머문다.
            if (build is not null && PickView.Visibility == Visibility.Visible)
            {
                ShowPick();
            }
            else
            {
                Render();
            }
        }
        else
        {
            ShowPatch();
        }
    }

    private void Render()
    {
        build = Catalog.CurrentBuilds.FirstOrDefault(candidate => candidate.Id == character?.BuildId);
        if (build is null || character is null)
        {
            ShowPick();
        }
        else
        {
            // 예전 기록에서 옮겨 온 캐릭터는 본 탭이 없다. 이미 키우는 중이므로 할 일부터 보여 준다.
            tab = Enum.TryParse<Tab>(character.Tab, out var last) && Enum.IsDefined(last) ? last : Tab.Todo;
            stageIndex = build.StageIndexFor(character.Level);
            changes = seen.ChangesFor(Catalog, build);
            allChanges = false;
            ShowBuild(build);
        }

        ShowPatch();
    }

    private void ShowPatch()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var version = Catalog.Patch.Version;
        var good = true;
        if (Catalog.Builds.Count == 0)
        {
            good = false;
            PatchText.Text = "이 실행 파일에는 빌드 가이드가 들어 있지 않아요.";
        }
        else if (Catalog.CurrentBuilds.Count == 0)
        {
            good = false;
            PatchText.Text = $"새 패치({version})가 나왔는데, 아직 새 버전에 맞춘 가이드가 없어서 추천을 잠시 멈췄어요. 가이드가 올라오면 다시 보여 드릴게요.";
        }
        else if (Catalog.IsStale(today))
        {
            good = false;
            PatchText.Text = $"패치({version}) 기준이에요. {Catalog.CheckedOn:M월 d일} 뒤로 목록을 확인하지 않아서, 그 사이 새 패치가 나왔을 수 있어요.";
        }
        else
        {
            PatchText.Text = $"최신 패치({version}) 기준이에요. {Catalog.CheckedOn:M월 d일}에 확인했어요.";
        }

        PatchBox.Background = good ? GoodBack : WarnBack;
        PatchBox.BorderBrush = good ? GoodLine : WarnLine;
        // 빌드를 보는 중에는 제목 아래에 패치가 적혀 있으므로, 알릴 것이 있을 때만 상자를 보여 준다.
        var inBuild = BuildView.Visibility == Visibility.Visible;
        PatchBox.Visibility = inBuild && good ? Visibility.Collapsed : Visibility.Visible;
        PatchBox.Margin = new Thickness(0, 0, 0, inBuild ? 14 : 0);
        FooterText.Text = checking ? "새 목록이 있는지 확인하는 중..."
            : checkFailed ? "인터넷에서 새 목록을 받지 못해서 저장된 목록을 보여 줘요."
            : "캐릭터와 체크한 내용은 이 컴퓨터에 저장돼요.";
    }

    private void ShowPick()
    {
        TitleText.Text = "빌드 찾기";
        SubtitleText.Text = "캐릭터마다 레벨과 빌드를 고르면 처음부터 엔드게임까지 순서대로 알려 줘요";
        PlannerBox.Visibility = LevelStepper.Visibility = Visibility.Collapsed;
        BuildView.Visibility = Visibility.Collapsed;
        PickView.Visibility = Visibility.Visible;
        mapWindow?.Close();
        altReturn = null;
        FitWidth();
        ShowBars();

        var current = Catalog.CurrentBuilds;
        CharacterList.ItemsSource = characters.Select(item => new CharacterRow(item, BuildOf(item), current.Any(shown => shown.Id == item.BuildId), item == character)).ToList();
        CharacterBox.Visibility = characters.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        BuildList.ItemsSource = current.Select(item => new BuildChoice(item, characters.Any(owned => owned.BuildId == item.Id))).ToList();
        NewSection.Visibility = current.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NewSection.IsExpanded = characters.Count == 0;
        LevelSlider.Value = 1;
        var paused = Catalog.Builds.Where(item => !Catalog.IsCurrent(item)).Select(item => item.Name).ToList();
        PausedText.Margin = new Thickness(0, current.Count == 0 ? 14 : 4, 0, 0);
        PausedText.Text = paused.Count == 0 ? string.Empty : $"최신 가이드를 기다리는 빌드: {string.Join(", ", paused)}";
        PausedText.Visibility = paused.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShowPatch();
        Scroll.ScrollToTop();
    }

    private void ShowBuild(Build shown)
    {
        var name = character!.DisplayName(shown.Name);
        TitleText.Text = name;
        SubtitleText.Text = $"{(name == shown.Name ? string.Empty : $"{shown.Name} · ")}{shown.ClassName} · {shown.Ascendancy} · 패치 {shown.Patch ?? Catalog.Patch.Version} 기준, {shown.CheckedOn ?? Catalog.CheckedOn:M월 d일} 확인";
        TitleText.ToolTip = name;
        SubtitleText.ToolTip = SubtitleText.Text;
        LevelStepper.Visibility = Visibility.Visible;
        PlannerBox.Visibility = Visibility.Collapsed;
        StepperText.Text = character.Level.ToString();
        PickView.Visibility = Visibility.Collapsed;
        BuildView.Visibility = Visibility.Visible;

        ShowChanges(shown);
        ShowStart(shown);
        ShowQuests(shown);
        EndgameList.ItemsSource = Catalog.Endgame.Select(step => Note(BuildSection.Endgame, step.Name, step)).ToList();
        TermList.ItemsSource = shown.Terms;
        GuideList.ItemsSource = Catalog.CurrentGuides(shown).Select(guide => new GuideRow(guide)).ToList();
        SourceNoteText.Text = shown.SourceNote ?? string.Empty;
        ShowStage(shown);
        ShowAtlas();
        ShowTab();
        Scroll.ScrollToTop();
    }

    // ───────────────────────── 탭과 레벨 구간 ─────────────────────────

    private void ShowTab()
    {
        character!.Tab = tab.ToString();
        TabList.ItemsSource = Tabs.Select(item => new TabChoice(item.Tab, item.Name, item.Tab == tab, changes.Any(change => TabOf(change.Section) == item.Tab))).ToList();
        AltPanel.Visibility = Shown(Tab.Alt);
        StartPanel.Visibility = Shown(Tab.Start);
        TodoPanel.Visibility = Shown(Tab.Todo);
        SkillPanel.Visibility = Shown(Tab.Skill);
        PassivePanel.Visibility = Shown(Tab.Passive);
        GearPanel.Visibility = Shown(Tab.Gear);
        QuestPanel.Visibility = Shown(Tab.Quest);
        EndgamePanel.Visibility = Shown(Tab.Endgame);
        AtlasPanel.Visibility = Shown(Tab.Atlas);
        HelpPanel.Visibility = Shown(Tab.Help);
        StageList.Visibility = tab is Tab.Todo or Tab.Skill or Tab.Passive or Tab.Gear ? Visibility.Visible : Visibility.Collapsed;

        var next = Array.FindIndex(Tabs, item => item.Tab == tab) + 1;
        NextTabButton.Visibility = next < Tabs.Length && tab != Tab.Alt ? Visibility.Visible : Visibility.Collapsed;
        NextTabButton.Content = next < Tabs.Length ? $"다음: {Tabs[next].Name}" : null;
        if (tab == Tab.Alt)
        {
            altReturn = null;
        }

        FitWidth();
        ShowBars();

        Visibility Shown(Tab panel) => tab == panel ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Tab TabOf(BuildSection section) => section switch
    {
        BuildSection.Start => Tab.Start,
        BuildSection.Skill => Tab.Skill,
        BuildSection.Passive => Tab.Passive,
        BuildSection.Gear => Tab.Gear,
        BuildSection.Quest => Tab.Quest,
        BuildSection.Endgame => Tab.Endgame,
        _ => Tab.Todo,
    };

    private void OpenTab(Tab next)
    {
        if (build is { } shown && tab != next && (tab == Tab.Alt || next == Tab.Alt))
        {
            // 요약은 언제나 내 레벨의 구간이고, 요약과 원래 탭은 같은 체크를 쓴다. 오갈 때 구간과 체크를 맞춘다.
            stageIndex = shown.StageIndexFor(character!.Level);
            altReturn = tab == Tab.Alt ? Scroll.VerticalOffset : null;
            tab = next;
            ShowStage(shown);
            ShowQuests(shown);
        }

        tab = next;
        ShowTab();
        SaveCharacters();
        Scroll.ScrollToTop();
    }

    private void ShowStage(Build shown)
    {
        var now = shown.StageIndexFor(character!.Level);
        // 구간이 많으면 칸이 좁아서 "지금" 표시가 잘린다. 그때는 "레벨"을 뺀다.
        var narrow = shown.Stages.Count > 8;
        StageList.ItemsSource = shown.Stages
            .Select((stage, index) => new StageChoice(index, narrow ? Levels(stage)["레벨 ".Length..] : Levels(stage), index == now ? " 지금" : string.Empty, stage.Name, index == stageIndex))
            .ToList();

        var selected = shown.Stages[stageIndex];
        var when = stageIndex == now ? "지금" : Levels(selected);
        StageTitle.Text = stageIndex == now ? "지금 할 일" : $"{Levels(selected)}에 할 일";
        SkillTitle.Text = $"{when} 쓸 스킬과 보조 젬";
        PassiveTitle.Text = $"{when} 찍을 패시브";
        GearTitle.Text = $"{when} 볼 장비와 옵션";

        TodoList.ItemsSource = selected.Todos
            .Select((todo, index) => new TodoRow(todo, shown.TodoKey(selected, todo), index == 0, MarkOf(BuildSection.Todo, todo.What, selected.From))
            {
                Done = character.Done.Contains(shown.TodoKey(selected, todo)),
            })
            .ToList();
        FightList.ItemsSource = selected.Fight.Select(step => Note(BuildSection.Todo, BuildChanges.FightName(step), step, selected.From)).ToList();
        SkillList.ItemsSource = selected.Skills.Select(skill => new SkillRow(
            skill,
            skill.Supports.Select(name => new SupportChip(name, shown.SupportKey(skill, name), Catalog.SupportLevelOf(name)) { Done = character.Done.Contains(shown.SupportKey(skill, name)) }).ToList(),
            MarkOf(BuildSection.Skill, skill.Ko, selected.From))).ToList();
        var dropped = DropsOf(new StageBrief(shown, stageIndex));
        DroppedTitle.Text = $"이제 빼는 스킬 {dropped.Count}개";
        DroppedList.ItemsSource = dropped;
        DroppedGuess.Visibility = VisibleIf(dropped.Any(row => row.Guess));
        DroppedSection.Visibility = VisibleIf(dropped.Count > 0);
        GearList.ItemsSource = selected.Gear.Select(gear => new GearRow(gear, MarkOf(BuildSection.Gear, gear.Slot, selected.From))).ToList();
        ShowPassives(shown, selected);
        ShowProgress();
        if (tab == Tab.Alt)
        {
            ShowAlt(shown);
        }
    }

    private static string Levels(BuildStage stage) => stage.To >= 100 ? $"레벨 {stage.From}부터" : $"레벨 {stage.From}~{stage.To}";

    private void ShowProgress()
    {
        var rows = TodoList.ItemsSource?.Cast<TodoRow>().ToList() ?? [];
        ProgressText.Text = $"{rows.Count}개 중 {rows.Count(row => row.Done)}개 완료";
    }

    // ───────────────────────── 접었다 펴기 ─────────────────────────

    /// <summary>화면에 처음부터 있는 구역. 막별 보상처럼 목록으로 만드는 구역은 FoldRow가 맡는다.</summary>
    private static IEnumerable<Expander> Sections(DependencyObject parent) =>
        LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()
            .SelectMany(child => child is Expander { Tag: string } section ? Sections(child).Prepend(section) : Sections(child));

    private void OnSectionToggled(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Expander { Tag: string key } section)
        {
            Fold(key, !section.IsExpanded);
        }
    }

    private void Fold(string key, bool fold)
    {
        if (fold ? folded.Add(key) : folded.Remove(key))
        {
            FoldedChanged?.Invoke([.. folded]);
        }
    }

    /// <summary>지금 탭의 구역을 모두 편다. 바뀐 곳으로 옮겨 갈 때 접혀서 안 보이는 일을 막는다.</summary>
    private void UnfoldTab()
    {
        Panel panel = tab switch
        {
            Tab.Start => StartPanel,
            Tab.Todo => TodoPanel,
            Tab.Skill => SkillPanel,
            Tab.Passive => PassivePanel,
            Tab.Gear => GearPanel,
            Tab.Quest => QuestPanel,
            Tab.Endgame => EndgamePanel,
            Tab.Atlas => AtlasPanel,
            _ => HelpPanel,
        };
        foreach (var section in Sections(panel))
        {
            section.IsExpanded = true;
        }

        foreach (var row in new[] { PassiveList, QuestList, AtlasPhaseList }.Where(panel.IsAncestorOf).SelectMany(list => list.ItemsSource.OfType<FoldRow>()))
        {
            row.Open = true;
        }
    }

    // ───────────────────────── 시작하기, 패시브, 퀘스트 ─────────────────────────

    private void ShowStart(Build shown)
    {
        var start = shown.Start;
        SummaryText.Text = shown.Summary;
        ProList.ItemsSource = shown.Pros;
        ConList.ItemsSource = shown.Cons;
        RequirementText.Text = start.Requirement;
        RequirementDetail.Text = start.Detail;
        var mark = MarkOf(BuildSection.Start, "시작 조건");
        RequirementChange.Content = mark;
        RequirementBefore.Text = mark?.Before ?? string.Empty;
        NeedList.ItemsSource = (start.Needs ?? [])
            .Select(need => new NoteRow(need.Name, need.Detail, null, MarkOf(BuildSection.Start, need.Name)) { Prices = PricesOf(need.Prices, need.Item) })
            .ToList();
        StartStepList.ItemsSource = start.Steps.Select(step => Note(BuildSection.Start, step.Name, step)).ToList();
        ShowAscendancyOrder(shown);
        TrialList.ItemsSource = Catalog.Trials.Select(trial => Note(BuildSection.Start, trial.Name, trial)).ToList();
        BudgetList.ItemsSource = start.Budget.Select(budget => Note(BuildSection.Start, BuildChanges.BudgetName(budget), budget)).ToList();
        BudgetNote.Text = start.BudgetNote;
        GearBasicList.ItemsSource = (Catalog.GearBasics ?? []).Select(basic => new NoteRow(basic.Name, basic.How, basic.When, null)).ToList();
        GearBasicSection.Visibility = Catalog.GearBasics is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        BasicList.ItemsSource = Catalog.Basics.Select(basic => new NoteRow(basic.Name, basic.How, basic.When, null)).ToList();
    }

    /// <summary>전직에서 찍을 순서. 레벨을 올리는 동안 다른 전직을 쓰면 그 순서부터 적고, 바꾸는 레벨과 원래 전직을 이어서 적는다.</summary>
    private void ShowAscendancyOrder(Build shown)
    {
        if (shown.Leveling is not { } leveling)
        {
            AscendancyHeading.Text = $"{shown.Ascendancy} 전직에서 찍을 순서";
            AscendancyList.ItemsSource = shown.AscendancySteps.Select(step => Row(step, string.Empty, BuildChanges.AscendancyName(step))).ToList();
            return;
        }

        var swapLevel = leveling.Until + 1;
        AscendancyHeading.Text = $"레벨 {leveling.Until}까지 {leveling.Ascendancy}, 레벨 {swapLevel}부터 {shown.Ascendancy}에서 찍을 순서";
        AscendancyList.ItemsSource = leveling.Steps.Select(step => Row(step, $"{leveling.Ascendancy} · ", BuildChanges.LevelingName(step)))
            .Append(new NoteRow(BuildChanges.SwapName, leveling.Swap, $"레벨 {swapLevel}", MarkOf(BuildSection.Start, BuildChanges.SwapName)))
            .Concat(shown.AscendancySteps.Select(step => Row(step, $"{shown.Ascendancy} · ", BuildChanges.AscendancyName(step))))
            .ToList();

        NoteRow Row(BuildAscendancyStep step, string owner, string key) =>
            new(step.Ko, step.Why, $"{owner}{step.TrialName} · {step.En}", MarkOf(BuildSection.Start, key));
    }

    /// <summary>전직 트리. 이 구간까지 찍은 것, 이번에 찍을 것, 나중에 찍을 것을 나눠 보여 준다.</summary>
    private void ShowAscendancy(Build shown, BuildStage selected)
    {
        var (ascendancy, steps) = shown.AscendancyIn(selected);
        var tree = PassiveTree.Ascendancy(ascendancy);
        var rows = steps
            .Where(step => step.Nodes is { Count: > 0 } && step.StateIn(selected) != AscendancyState.Gone)
            .Select((step, index) => new AscendancyRow(step, index + 1, step.StateIn(selected), tree))
            .ToList();
        AscendancyPanel.Visibility = tree is null || rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (tree is null || rows.Count == 0)
        {
            return;
        }

        AscendancyTreeTitle.Text = $"{ascendancy} 전직 스킬";
        AscendancyPoints.Text = $"여기까지 {rows.Where(row => row.State is AscendancyState.Done or AscendancyState.Now).Sum(row => row.Nodes.Count)}포인트";
        var now = rows.Where(row => row.State == AscendancyState.Now).Select(row => $"'{row.Ko}'").ToList();
        AscendancyNow.Text = (shown.SwapIn(selected) is { } swap ? $"{swap} " : string.Empty)
            + (now.Count > 0 ? $"이번 구간에는 {string.Join(", ", now)} 차례예요. "
            : rows.All(row => row.State == AscendancyState.Later) ? $"아직 찍을 것이 없어요. 첫 전직은 레벨 {rows[0].From}쯤이에요. "
            : "이번 구간에는 새로 찍을 것이 없어요. ")
            + "전직 시험을 하나 깰 때마다 2포인트를 받고, 게임에서는 패시브 창 한가운데의 그림에서 찍어요.";
        AscendancyMap.ShowMarks(tree, ascendancy, rows.Select(row => new PassiveMark([.. row.Free, .. row.Nodes], $"{row.Number} {row.Ko}", row.State, $"{row.Number} {row.When}")).ToList());
        AscendancyStepList.ItemsSource = rows;
    }

    private void ShowPassives(Build shown, BuildStage selected)
    {
        ShowAscendancy(shown, selected);
        var taken = new TakenPassives();
        if (!selected.Passives.Any(group => group.Reset))
        {
            foreach (var group in shown.Stages.Take(stageIndex).SelectMany(stage => stage.Passives))
            {
                taken.Apply(group);
            }
        }

        PassiveMap.Show(shown.ClassName, taken, selected.Passives);
        AltMap.Show(shown.ClassName, taken, selected.Passives);
        Legend.Show(taken, selected.Passives);
        currentTaken = taken;
        ShowMapWindow();
        var number = 0;
        PassiveList.ItemsSource = selected.Passives
            .Select(group => new PassiveGroupRow(
                group,
                group.Notables.Select((notable, index) => new NotableRow(notable, shown.PassiveKey(selected, notable), ++number, index == 0, PassiveTreeView.BrushOf(group))
                {
                    Done = character!.Done.Contains(shown.PassiveKey(selected, notable)),
                }).ToList(),
                MarkOf(BuildSection.Passive, group.Name, selected.From),
                this,
                $"{character!.Id}/{selected.From}/passive/{group.Name}"))
            .ToList();
        PassiveEmpty.Visibility = selected.Passives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowQuests(Build shown)
    {
        var acts = Catalog.Quests.GroupBy(quest => quest.Act).OrderBy(act => act.Key).Select(act =>
        {
            var rows = act.Select((quest, index) => new QuestRow(
                quest, shown.QuestPicks.GetValueOrDefault(quest.Id), shown.QuestKey(quest), index == 0, MarkOf(BuildSection.Quest, BuildChanges.QuestName(quest)))
            {
                Done = character!.Done.Contains(shown.QuestKey(quest)),
            }).ToList();
            return new ActRow($"{act.Key}막", rows, this, $"{character!.Id}/quest/act{act.Key}");
        }).ToList();
        QuestList.ItemsSource = acts;
        ShowQuestProgress(shown);
    }

    private void ShowQuestProgress(Build shown) =>
        QuestProgress.Text = $"{Catalog.Quests.Count}개 중 {Catalog.Quests.Count(quest => character!.Done.Contains(shown.QuestKey(quest)))}개 받음";

    // ───────────────────────── 바뀐 곳 ─────────────────────────

    /// <summary>이 줄이 바뀌었으면 표시를, 아니면 null을 돌려준다.</summary>
    private ChangeMark? MarkOf(BuildSection section, string name, int? stage = null)
    {
        var change = changes.FirstOrDefault(item => item.Kind != BuildChangeKind.Removed && item.Section == section && item.Name == name
            && (stage is null ? item.Stages.Count == 0 : item.Stages.Contains(stage.Value)));
        return change is null ? null : new ChangeMark(change);
    }

    private NoteRow Note(BuildSection section, string key, BuildNote note, int? stage = null) =>
        new(note.Name, note.How, note.When, MarkOf(section, key, stage));

    private void ShowChanges(Build shown)
    {
        ChangeBox.Visibility = changes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (changes.Count == 0)
        {
            return;
        }

        var last = seen.LastSeen(shown);
        ChangeTitle.Text = $"가이드가 바뀌었어요. 바뀐 곳은 {changes.Count}곳이에요.";
        ChangeNote.Text = last is null ? string.Empty
            : last.Patch == Catalog.Patch.Version ? $"{last.CheckedOn:M월 d일} 가이드를 보신 뒤 {Catalog.CheckedOn:M월 d일}에 고쳤어요. 바뀐 곳에는 노란 표시가 있어요."
            : $"게임이 {last.Patch}에서 {Catalog.Patch.Version} 버전으로 바뀌어서 가이드도 고쳤어요. 바뀐 곳에는 노란 표시가 있어요.";
        ChangeList.ItemsSource = (allChanges ? changes : changes.Take(ShortChangeList))
            .Select(change => new ChangeRow(change, change.Stages.Select(from => shown.Stages.FirstOrDefault(stage => stage.From == from)).OfType<BuildStage>().ToList()))
            .ToList();
        MoreChangesButton.Content = allChanges ? "접기" : $"나머지 {changes.Count - ShortChangeList}곳도 보기";
        MoreChangesButton.Visibility = changes.Count > ShortChangeList ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnMoreChangesClick(object sender, RoutedEventArgs e)
    {
        allChanges = !allChanges;
        if (build is { } shown)
        {
            ShowChanges(shown);
        }
    }

    private void OnChangeClick(object sender, RoutedEventArgs e)
    {
        if (build is not { } shown || (sender as FrameworkElement)?.DataContext is not ChangeRow row)
        {
            return;
        }

        var stage = shown.Stages.ToList().FindIndex(item => row.Change.Stages.Contains(item.From));
        if (stage >= 0 && !row.Change.Stages.Contains(shown.Stages[stageIndex].From))
        {
            stageIndex = stage;
            ShowStage(shown);
        }

        tab = TabOf(row.Change.Section);
        UnfoldTab();
        ShowTab();
        // 바뀐 목록 아래, 고른 탭의 내용이 보이게 내린다.
        UpdateLayout();
        Scroll.ScrollToVerticalOffset(ChangeBox.TranslatePoint(new Point(0, ChangeBox.ActualHeight + 8), (UIElement)Scroll.Content).Y);
    }

    private void OnChangesSeenClick(object sender, RoutedEventArgs e)
    {
        if (build is { } shown)
        {
            seen.MarkSeen(Catalog, shown);
            changes = [];
            ShowBuild(shown);
        }
    }

    // ───────────────────────── 누르기 ─────────────────────────

    private void SaveCharacters() => CharactersChanged?.Invoke([.. characters], character?.Id);

    private void OnLevelChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // 창을 만드는 중에도 불린다.
        if (LevelText is not null)
        {
            LevelText.Text = NewLevel.ToString();
        }
    }

    /// <summary>새로 만들 캐릭터의 레벨.</summary>
    private int NewLevel => (int)Math.Round(LevelSlider.Value);

    private void OnLevelDownClick(object sender, RoutedEventArgs e) => ChangeLevel(-1);

    private void OnLevelUpClick(object sender, RoutedEventArgs e) => ChangeLevel(1);

    /// <summary>레벨을 바꾼다. 다음 구간으로 넘어가면 그 구간을 보여 준다.</summary>
    private void ChangeLevel(int by)
    {
        if (build is not { } shown || character is not { } current)
        {
            return;
        }

        var before = shown.StageIndexFor(current.Level);
        current.Level = Math.Clamp(current.Level + by, 1, 100);
        StepperText.Text = current.Level.ToString();
        ShowAtlasLevel();
        if (shown.StageIndexFor(current.Level) != before)
        {
            stageIndex = shown.StageIndexFor(current.Level);
            ShowStage(shown);
            if (tab == Tab.Alt)
            {
                Scroll.ScrollToTop();
            }
        }
        else if (tab == Tab.Alt)
        {
            ShowAlt(shown);
        }
    }

    private void OnBuildClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BuildChoice choice)
        {
            // 새 캐릭터는 시작 조건부터 보여 준다.
            character = BuildCharacters.Add(characters, choice.Id, NewLevel);
            character.Tab = Tab.Start.ToString();
            SaveCharacters();
            Render();
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        SaveCharacters();
        ShowPick();
    }

    // ───────────────────────── 캐릭터 목록 ─────────────────────────

    private IEnumerable<CharacterRow> CharacterRows => CharacterList.ItemsSource?.Cast<CharacterRow>() ?? [];

    private bool EditingCharacter => PickView.Visibility == Visibility.Visible && CharacterRows.Any(row => row.Editing);

    private Build? BuildOf(BuildCharacter item) => Catalog.Builds.FirstOrDefault(candidate => candidate.Id == item.BuildId);

    /// <summary>이름 바꾸기나 삭제 확인을 취소한다. 하던 것이 없으면 false.</summary>
    private bool CancelCharacterEdit()
    {
        if (!EditingCharacter)
        {
            return false;
        }

        foreach (var row in CharacterRows)
        {
            row.Mode = CharacterMode.Normal;
        }

        return true;
    }

    private void OnCharacterClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CharacterRow { Available: true } row)
        {
            character = row.Character;
            SaveCharacters();
            Render();
        }
    }

    private void OnRenameClick(object sender, RoutedEventArgs e) => StartEdit(sender, CharacterMode.Rename);

    private void OnDeleteClick(object sender, RoutedEventArgs e) => StartEdit(sender, CharacterMode.Delete);

    private void StartEdit(object sender, CharacterMode mode)
    {
        if ((sender as FrameworkElement)?.DataContext is CharacterRow row)
        {
            CancelCharacterEdit();
            row.NewName = row.Name;
            row.Mode = mode;
        }
    }

    private void OnEditCancelClick(object sender, RoutedEventArgs e) => CancelCharacterEdit();

    private void OnNameBoxShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true } box)
        {
            box.Focus();
            box.SelectAll();
        }
    }

    private void OnNameBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnRenameSaveClick(sender, e);
        }
    }

    private void OnRenameSaveClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CharacterRow row)
        {
            // 비워 두면 빌드 이름으로 돌아간다. 그대로 두었으면 이름을 짓지 않은 것으로 둔다.
            var name = row.NewName.Trim();
            if (name != row.Name)
            {
                row.Character.Name = name.Length == 0 ? null : name;
                SaveCharacters();
            }

            ShowPick();
        }
    }

    private void OnDeleteConfirmClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CharacterRow row)
        {
            return;
        }

        characters.Remove(row.Character);
        if (character == row.Character)
        {
            character = null;
            build = null;
        }

        // 나중에 같은 빌드로 만든 캐릭터가 이 캐릭터의 접은 구역을 물려받지 않게 한다.
        if (folded.RemoveWhere(key => key.StartsWith(row.Character.Id + "/", StringComparison.Ordinal)) > 0)
        {
            FoldedChanged?.Invoke([.. folded]);
        }

        SaveCharacters();
        ShowPick();
    }

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TabChoice choice)
        {
            OpenTab(choice.Tab);
        }
    }

    private void OnNextTabClick(object sender, RoutedEventArgs e)
    {
        var next = Array.FindIndex(Tabs, item => item.Tab == tab) + 1;
        if (next < Tabs.Length)
        {
            OpenTab(Tabs[next].Tab);
        }
    }

    private void OnStageClick(object sender, RoutedEventArgs e)
    {
        if (build is { } shown && (sender as FrameworkElement)?.DataContext is StageChoice choice)
        {
            stageIndex = choice.Index;
            ShowStage(shown);
        }
    }

    private void OnTodoClick(object sender, RoutedEventArgs e)
    {
        SaveCheck(sender);
        ShowProgress();
    }

    private void OnQuestClick(object sender, RoutedEventArgs e)
    {
        SaveCheck(sender);
        if (build is { } shown)
        {
            ShowQuestProgress(shown);
        }

        foreach (var act in QuestList.ItemsSource.Cast<ActRow>())
        {
            act.Refresh();
        }
    }

    private void OnSupportClick(object sender, RoutedEventArgs e)
    {
        SaveCheck(sender);
        foreach (var row in SkillList.ItemsSource.Cast<SkillRow>())
        {
            row.RefreshProgress();
        }
    }

    private void OnCheckClick(object sender, RoutedEventArgs e) => SaveCheck(sender);

    private void SaveCheck(object sender)
    {
        if ((sender as FrameworkElement)?.DataContext is not CheckRow row || character is null)
        {
            return;
        }

        if (row.Done)
        {
            character.Done.Add(row.Key);
        }
        else
        {
            character.Done.Remove(row.Key);
        }

        SaveCharacters();
    }

    private void OnNotableClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NotableRow row)
        {
            MapSection.IsExpanded = true;
            UpdateLayout();
            PassiveMap.ShowNode(row.Node);
            PassiveMap.BringIntoView();
        }
    }

    private void OnMapFocusClick(object sender, RoutedEventArgs e) => PassiveMap.ShowFocus();

    private void OnMapWholeClick(object sender, RoutedEventArgs e) => PassiveMap.ShowWhole();

    private void OnMapZoomInClick(object sender, RoutedEventArgs e) => PassiveMap.Zoom(1.4);

    private void OnMapZoomOutClick(object sender, RoutedEventArgs e) => PassiveMap.Zoom(1 / 1.4);

    private void OnPriceClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: IPricedRow { Prices: { Count: > 0 } prices } row } button)
        {
            return;
        }

        if (prices.Count == 1)
        {
            RequestPrice(prices[0], row.PriceStage);
            return;
        }

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("PriceMenu"),
            ItemsSource = prices.Select(price => new PriceChoice(price)).ToList(),
            PlacementTarget = button,
            Placement = PlacementMode.Bottom,
        };
        menu.AddHandler(MenuItem.ClickEvent, new RoutedEventHandler((_, args) =>
        {
            if (args.OriginalSource is MenuItem { DataContext: PriceChoice choice })
            {
                RequestPrice(choice.Price, row.PriceStage);
            }
        }));
        menu.IsOpen = true;
    }

    /// <summary>보고 있는 구간과 내 레벨에 찰 수 있는 것만 찾게 한다.</summary>
    private void RequestPrice(BuildPrice price, BuildStage? stage)
    {
        if (build is { } shown && character is { } current)
        {
            // 준비물은 구간과 상관없이 시작하기 탭에 있어서 내 레벨만 본다.
            stage ??= shown.Stages[tab == Tab.Start ? shown.StageIndexFor(current.Level) : stageIndex];
            PriceRequested?.Invoke(price, price.MaxLevelFor(current.Level, stage));
        }
    }

    /// <summary>찾을 것의 목록. 목록이 없는 예전 가이드에서는 고유 아이템 하나만 찾는다.</summary>
    private static IReadOnlyList<BuildPrice> PricesOf(IReadOnlyList<BuildPrice>? prices, BuildItem? item) =>
        prices ?? (item is null ? [] : [new BuildPrice(item.Ko, item)]);

    private void OnGuideClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GuideRow row)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(row.Url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Write($"[빌드] 가이드를 열지 못함: {ex.Message}");
        }
    }

    // ───────────────────────── 게임 안의 빌드 플래너 ─────────────────────────

    private void OnPlannerClick(object sender, RoutedEventArgs e)
    {
        if (build is not { Planner: not null } shown)
        {
            return;
        }

        try
        {
            var gameFolder = PlannerFile.GameFolder;
            var gameFolderFound = Directory.Exists(gameFolder);
            var before = PlannerFile.StateOf(shown, gameFolder);
            var file = PlannerFile.Save(shown, gameFolder);
            Log.Write($"[빌드] 플래너 파일 저장: {file}");
            ShowPlanner(true,
                (before switch
                {
                    PlannerState.Saved => "이미 최신 플래너가 들어 있어요.",
                    PlannerState.Outdated => "플래너를 새 내용으로 바꿨어요.",
                    _ => "플래너를 게임에 넣었어요.",
                }) + $"\n게임에서 P를 눌러 패시브 창을 열고, 왼쪽 위의 파란 빌드 플래너 아이콘을 눌러 \"{shown.Name}\" 빌드를 고르세요. 목록에 없으면 게임을 껐다 켜세요."
                + (gameFolderFound ? string.Empty : "\n이 PC에서 게임의 설정 폴더를 찾지 못해 새로 만들었어요. 게임을 다시 켜도 목록에 없으면 게임이 다른 폴더를 쓰는 거예요."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"[빌드] 플래너 파일을 저장하지 못함: {ex.Message}");
            ShowPlanner(false, $"플래너 파일을 저장하지 못했어요. {ex.Message}");
        }
    }

    private void ShowPlanner(bool saved, string text)
    {
        PlannerText.Text = text;
        PlannerBox.Background = saved ? GoodBack : WarnBack;
        PlannerBox.BorderBrush = saved ? GoodLine : WarnLine;
        PlannerFolderButton.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
        PlannerBox.Visibility = Visibility.Visible;
        Scroll.ScrollToTop();
    }

    private void OnPlannerFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(PlannerFile.FolderIn(PlannerFile.GameFolder)) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Write($"[빌드] 플래너 폴더를 열지 못함: {ex.Message}");
        }
    }

    private void OnPlannerBoxCloseClick(object sender, RoutedEventArgs e) => PlannerBox.Visibility = Visibility.Collapsed;

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    // ───────────────────────── 화면에 묶는 줄 ─────────────────────────

    /// <summary>"시세 보기"가 붙는 줄.</summary>
    private interface IPricedRow
    {
        IReadOnlyList<BuildPrice> Prices { get; }

        /// <summary>착용 레벨을 맞출 구간. null이면 보고 있는 구간.</summary>
        BuildStage? PriceStage => null;
    }

    /// <summary>"시세 보기"를 눌렀을 때 뜨는 목록의 한 줄.</summary>
    private sealed class PriceChoice(BuildPrice price)
    {
        public BuildPrice Price { get; } = price;
        public string Label { get; } = price.Label;
        public string Detail { get; } = DetailOf(price);

        public static Visibility VisibilityOf(IReadOnlyList<BuildPrice> prices) => prices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        public static string TipOf(IReadOnlyList<BuildPrice> prices) => prices.Count switch
        {
            0 => string.Empty,
            1 => $"거래소에서 {prices[0].Label}의 시세를 찾아요. {DetailOf(prices[0])}",
            _ => $"거래소에서 시세를 찾아요. {string.Join(", ", prices.Select(item => item.Label))} 중에서 골라요.",
        };

        private static string DetailOf(BuildPrice price)
        {
            var stats = (price.Stats ?? []).Where(stat => !stat.Off).Select(stat => stat.Min is { } min ? $"{stat.Text} {min:0.##} 이상" : stat.Text).ToList();
            return stats.Count == 0 ? "이름으로 찾아요." : string.Join(" · ", stats);
        }
    }

    private sealed record BuildChoice(string Id, string Name, string Class, string Summary, string Owned)
    {
        /// <summary>누르는 상자 모양이 함께 쓰는 값. 새로 고르는 목록이라 미리 골라 둔 것이 없다.</summary>
        public bool Selected => false;

        public BuildChoice(Build build, bool owned)
            : this(build.Id, build.Name, $"{build.ClassName} · {build.Ascendancy} · 시작 조건: {build.Start.Requirement}", build.Summary,
                owned ? "이 빌드로 키우는 캐릭터가 이미 있어요. 누르면 하나 더 만들어요." : string.Empty)
        {
        }
    }

    private enum CharacterMode
    {
        Normal,
        Rename,
        Delete,
    }

    /// <summary>캐릭터 목록의 한 줄. 가이드가 없어진 빌드의 캐릭터도 기록은 남겨 둔다.</summary>
    private sealed class CharacterRow(BuildCharacter character, Build? build, bool available, bool selected) : INotifyPropertyChanged
    {
        private CharacterMode mode;

        public event PropertyChangedEventHandler? PropertyChanged;

        public BuildCharacter Character { get; } = character;
        public string Name { get; } = character.DisplayName(build?.Name ?? "지금 목록에 없는 빌드");
        public string NewName { get; set; } = string.Empty;
        public bool Selected { get; } = selected;
        public bool Available { get; } = available;
        public double Opacity { get; } = available ? 1 : 0.6;
        public string Level { get; } = $"레벨 {character.Level}";
        public string DeleteText { get; } = "삭제할까요? 체크한 내용도 지워져요.";

        public string Detail { get; } = build is null || !available
            ? "최신 가이드를 기다리는 중이에요. 기록은 그대로 있어요."
            : string.Join(" · ", new[]
            {
                string.IsNullOrWhiteSpace(character.Name) ? null : build.Name,
                build.ClassName,
                build.Ascendancy,
                build.Stages[build.StageIndexFor(character.Level)].Name,
            }.OfType<string>());

        public CharacterMode Mode
        {
            get => mode;
            set
            {
                mode = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            }
        }

        public bool Editing => mode != CharacterMode.Normal;
        public Visibility NormalVisibility => Shown(CharacterMode.Normal);
        public Visibility RenameVisibility => Shown(CharacterMode.Rename);
        public Visibility DeleteVisibility => Shown(CharacterMode.Delete);

        private Visibility Shown(CharacterMode shown) => mode == shown ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record StageChoice(int Index, string Levels, string Now, string Note, bool Selected);

    private sealed record TabChoice(Tab Tab, string Name, bool Selected, bool Changed)
    {
        public Visibility DotVisibility => Changed ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed class ChangeMark(BuildChange change)
    {
        public string Text { get; } = change.Kind == BuildChangeKind.Added ? "새로 추가" : "바뀜";

        public string Before { get; } = change.Kind == BuildChangeKind.Changed && change.Before != change.After ? $"전에는: {change.Before}" : string.Empty;
    }

    private sealed class ChangeRow(BuildChange change, IReadOnlyList<BuildStage> stages)
    {
        public BuildChange Change { get; } = change;

        public string Kind { get; } = change.Kind switch
        {
            BuildChangeKind.Added => "새로 추가",
            BuildChangeKind.Removed => "빠짐",
            _ => "바뀜",
        };

        public string Where { get; } = string.Join(" · ", stages.Select(Levels).Prepend(Tabs.First(item => item.Tab == TabOf(change.Section)).Name));

        public string Name { get; } = change.Name;

        public string BeforeText { get; } =
            change.Kind == BuildChangeKind.Added ? string.Empty
            : change.Before == change.After ? "잇는 길이 달라졌어요"
            : $"전: {change.Before}";

        public string AfterText { get; } = change.Kind == BuildChangeKind.Removed || change.Before == change.After ? string.Empty : $"지금: {change.After}";
    }

    private sealed record NoteRow(string Name, string How, string? When, ChangeMark? Change) : IPricedRow
    {
        public string Before => Change?.Before ?? string.Empty;
        public IReadOnlyList<BuildPrice> Prices { get; init; } = [];
        public Visibility PriceVisibility => PriceChoice.VisibilityOf(Prices);
        public string PriceTip => PriceChoice.TipOf(Prices);
    }

    /// <summary>체크할 수 있는 줄. Key로 저장한다.</summary>
    private abstract class CheckRow(string key, bool first, ChangeMark? change)
    {
        public string Key { get; } = key;
        public bool Done { get; set; }
        public Thickness Divider { get; } = new(0, first ? 0 : 1, 0, 0);
        public ChangeMark? Change { get; } = change;
        public string Before { get; } = change?.Before ?? string.Empty;
    }

    private sealed class TodoRow(BuildTodo todo, string key, bool first, ChangeMark? change) : CheckRow(key, first, change), IPricedRow
    {
        public string What { get; } = todo.What;
        public string Why { get; } = todo.Why;
        public IReadOnlyList<BuildPrice> Prices { get; } = PricesOf(todo.Prices, todo.Item);
        public Visibility PriceVisibility => PriceChoice.VisibilityOf(Prices);
        public string PriceTip => PriceChoice.TipOf(Prices);
    }

    /// <summary>보조 젬 이름표. "빠른 공격 II (4)"처럼 필요한 미가공 보조 젬 레벨을 붙인다. 누르면 장착했다고 체크한다.</summary>
    private sealed class SupportChip(string name, string key, int? level) : CheckRow(key, false, null)
    {
        public string Name { get; } = name;

        /// <summary>앞 구간에는 없던 젬이다. "부캐 키우기"에서만 표시한다.</summary>
        public bool IsNew { get; init; }

        public string Level { get; } = level switch
        {
            null => string.Empty,
            0 => " (혈통)",
            _ => $" ({level})",
        };

        public string Tip { get; } = "누르면 장착했다고 표시해요." + level switch
        {
            null => string.Empty,
            0 => "\n혈통 보조 젬이에요. 미가공 보조 젬으로는 새길 수 없고, 지도나 보스에게서 얻거나 거래소에서 사요.",
            _ => $"\n미가공 보조 젬 ({level}레벨) 이상으로 새겨요." + (DropsAt(level.Value) is { } area ? $" 레벨 {area}인 지역부터 떨어져요." : string.Empty),
        };

        /// <summary>그 레벨의 미가공 보조 젬이 떨어지기 시작하는 지역 레벨. 처음부터 떨어지는 1레벨과 모르는 레벨은 null.</summary>
        private static int? DropsAt(int level) => level switch
        {
            2 => 16,
            3 => 33,
            4 => 45,
            5 => 55,
            _ => null,
        };
    }

    private sealed class SkillRow(BuildSkill skill, IReadOnlyList<SupportChip> supports, ChangeMark? change) : INotifyPropertyChanged
    {
        public string Ko { get; } = skill.Ko;
        public string En { get; } = skill.En;
        public string Use { get; } = skill.Use;
        public IReadOnlyList<SupportChip> Supports { get; } = supports;

        /// <summary>"4개 중 2개 장착". 하나도 끼우지 않았으면 비워 둔다.</summary>
        public string Progress => Supports.Count(support => support.Done) is > 0 and var done ? $"{Supports.Count}개 중 {done}개 장착" : string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void RefreshProgress() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Progress)));

        public string SupportNote { get; } = skill.Supports.Count == 0 && !skill.FromItem ? "지금은 보조 젬 없이 써도 돼요." : string.Empty;
        public ChangeMark? Change { get; } = change;
        public string Before { get; } = change?.Before ?? string.Empty;

        public string Facts { get; } = string.Join(" · ", new[]
        {
            skill.FromItem ? "장비에 붙은 스킬" : null,
            skill.Learn is > 1 and var learn ? $"레벨 {learn}부터" : null,
            skill.WeaponSet is { } set ? $"무기 세트 {set}" : null,
        }.OfType<string>());
    }

    private sealed class NotableRow(BuildNotable notable, string key, int number, bool first, Brush brush) : CheckRow(key, first, null)
    {
        public int Node { get; } = notable.Node;
        public Brush Brush { get; } = brush;
        public string Number { get; } = $"{number}.";
        public string Ko { get; } = notable.Ko;
        public string En { get; } = notable.En;
        public string Why { get; } = notable.Why;
    }

    private sealed class AscendancyRow(BuildAscendancyStep step, int number, AscendancyState state, PassiveTree? tree)
    {
        public AscendancyState State { get; } = state;
        public int From { get; } = step.From;
        public IReadOnlyList<int> Nodes { get; } = step.Nodes ?? [];
        public IReadOnlyList<int> Free { get; } = step.Free ?? [];
        public string Number { get; } = $"{number}.";
        public string Ko { get; } = step.Ko;
        public string En { get; } = step.En;
        public string Why { get; } = step.Why;
        public Thickness Divider { get; } = new(0, number == 1 ? 0 : 1, 0, 0);
        public Brush Brush { get; } = PassiveTreeView.BrushOf(state);

        public string When { get; } = state switch
        {
            AscendancyState.Done => "앞에서 이미 찍었어요",
            AscendancyState.Now => $"이번 구간에 찍어요 ({step.TrialName})",
            AscendancyState.Refund => "이번 구간에 되돌려요",
            _ => $"레벨 {step.From}부터 찍어요 ({step.TrialName})",
        };

        /// <summary>지나가는 작은 칸까지 찍는 순서.</summary>
        public string Route { get; } = "찍는 순서: " + string.Join(" → ",
            (step.Free ?? []).Select(id => tree?.TextOf(id, string.Empty)?.Ko).OfType<string>().Select(name => $"{name}(전직하면 저절로 켜져요)")
                .Concat((step.Nodes ?? []).Select(id => tree?.TextOf(id, string.Empty)?.Ko).OfType<string>()));
    }

    /// <summary>목록으로 만드는 접히는 구역.</summary>
    private abstract class FoldRow(BuildWindow window, string foldKey) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public bool Open
        {
            get => !window.folded.Contains(foldKey);
            set
            {
                window.Fold(foldKey, !value);
                Changed(nameof(Open));
            }
        }

        protected void Changed(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    private sealed class PassiveGroupRow(
        BuildPassives group, IReadOnlyList<NotableRow> notables, ChangeMark? change, BuildWindow window, string foldKey) : FoldRow(window, foldKey)
    {
        public string Name { get; } = group.Name;
        public string Points { get; } = group.Refund is { Count: > 0 } refund && group.Route.Count == 0
            ? $"{refund.Count}칸"
            : $"{group.Route.Count}포인트";

        public Visibility ListVisibility { get; } = notables.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        public string Note { get; } = group.Note ?? string.Empty;
        public IReadOnlyList<NotableRow> Notables { get; } = notables;
        public ChangeMark? Change { get; } = change;
        public string Before { get; } = change?.Before ?? string.Empty;
    }

    private sealed class GearRow(BuildGear gear, ChangeMark? change) : IPricedRow
    {
        public string Slot { get; } = gear.Slot;
        public IReadOnlyList<string> Stats { get; } = gear.Stats;

        /// <summary>부캐 키우기 탭에서 앞 구간과 볼 옵션이 달라진 부위에 붙인다.</summary>
        public string ChangedText { get; init; } = string.Empty;

        public string Note { get; } = gear.Note ?? string.Empty;
        public IReadOnlyList<string> Tips { get; } = gear.Tips ?? [];
        public IReadOnlyList<BuildPrice> Prices { get; } = PricesOf(gear.Prices, gear.Item);
        public Visibility PriceVisibility => PriceChoice.VisibilityOf(Prices);
        public string PriceTip => PriceChoice.TipOf(Prices);
        public ChangeMark? Change { get; } = change;
        public string Before { get; } = change?.Before ?? string.Empty;
    }

    private sealed class QuestRow(CampaignQuest quest, string? pick, string key, bool first, ChangeMark? change) : CheckRow(key, first, change)
    {
        public string Todo { get; } = quest.Todo;
        public string Area { get; } = $"{quest.Area} · 지역 레벨 {quest.AreaLevel}";
        public string Reward { get; } = quest.Reward;
        public string Choices { get; } = string.Join("\n", (quest.Choices ?? []).Select(choice => $"· {choice}"));
        public string Pick { get; } = pick is null ? string.Empty : $"추천: {pick}";
        public string Tip { get; } = quest.Tip ?? string.Empty;
    }

    private sealed class ActRow(string name, IReadOnlyList<QuestRow> quests, BuildWindow window, string foldKey) : FoldRow(window, foldKey)
    {
        public string Name { get; } = name;
        public IReadOnlyList<QuestRow> Quests { get; } = quests;
        public string Progress => $"{Quests.Count}개 중 {Quests.Count(quest => quest.Done)}개";

        public void Refresh() => Changed(nameof(Progress));
    }

    private sealed class GuideRow(BuildGuide guide)
    {
        public string Title { get; } = guide.Title;
        public string Url { get; } = guide.Url;
        public string Detail { get; } = string.Join(", ", new[] { guide.Author, guide.Site, guide.Language, guide.Levels, $"{guide.Updated:M월 d일} 갱신" }.Where(part => !string.IsNullOrEmpty(part)));
    }
}
