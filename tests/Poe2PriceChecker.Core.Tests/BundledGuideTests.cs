using Poe2PriceChecker.Core.Builds;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>data/builds.json의 내용을 확인한다.</summary>
public sealed class BundledGuideTests
{
    [Fact]
    public void BundledListHasEveryBuildWithACurrentGuide()
    {
        var catalog = BuildCatalogClient.Bundled();
        Assert.True(catalog.Revision >= BuildCatalog.FirstRevision);

        Assert.Equal(["ice-shot-deadeye", "minion-infernalist", "spear-tactician", "minion-spirit-walker", "raging-spirit-infernalist", "doedre-blood-mage", "slam-titan"], catalog.CurrentBuilds.Select(build => build.Id));
        Assert.All(catalog.Builds, build =>
        {
            Assert.Equal(100, build.Stages[^1].To);
            Assert.All(build.Stages, stage => Assert.NotEmpty(stage.Todos));
            // 체크 기록이 섞이지 않도록 할 일 이름은 서로 달라야 한다.
            var keys = build.Stages.SelectMany(stage => stage.Todos.Select(todo => build.TodoKey(stage, todo))).ToList();
            Assert.Equal(keys.Count, keys.Distinct().Count());
        });
    }

    [Fact]
    public void BundledGuidesCoverEverythingABeginnerNeeds()
    {
        var catalog = BuildCatalogClient.Bundled();

        Assert.Equal([1, 2, 3, 4, 5, 6], catalog.Quests.Select(quest => quest.Act).Distinct());
        Assert.Equal(catalog.Quests.Count, catalog.Quests.Select(quest => quest.Id).Distinct().Count());
        Assert.NotEmpty(catalog.Basics);
        Assert.NotEmpty(catalog.Endgame);
        // 무기 세트 포인트는 캠페인에서 모두 24점이다.
        Assert.Equal(24, 2 * catalog.Quests.Count(quest => quest.Reward == "무기 세트 패시브 포인트 +2"));
        Assert.All(catalog.Builds, build =>
        {
            Assert.NotEmpty(build.Start.Requirement);
            Assert.NotEmpty(build.Start.Steps);
            Assert.Equal([1, 2, 3, 4], build.AscendancySteps.Select(step => step.Trial).Distinct());
            Assert.All(build.QuestPicks.Keys, id => Assert.Contains(catalog.Quests, quest => quest.Id == id));
            // 하나를 골라야 하는 보상에는 추천이 있어야 한다.
            Assert.All(catalog.Quests.Where(quest => quest.Choices is not null), quest => Assert.Contains(quest.Id, build.QuestPicks.Keys));
            Assert.All(build.Stages, stage =>
            {
                Assert.NotEmpty(stage.Fight);
                Assert.NotEmpty(stage.Skills);
                Assert.All(stage.Gear, gear => Assert.NotEmpty(gear.Stats));
                Assert.Contains(stage.Gear, gear => gear.Slot.Contains("장화"));
                Assert.All(stage.Gear.Where(gear => gear.Slot.Contains("장화")), gear => Assert.Contains("이동 속도가 없는 장화", gear.Note));
                Assert.All(stage.Gear, gear => Assert.True(gear.Note is not null || gear.Tips is { Count: > 0 }, $"{build.Id} {stage.From} {gear.Slot}: 설명이 없음"));
                Assert.Contains(stage.Gear, gear => gear.Slot.Contains("플라스크"));
                Assert.Contains(stage.Gear, gear => gear.Slot.Contains("호신부"));
                Assert.Contains(stage.Gear, gear => gear.Slot.Contains("목걸이"));
            });
            // 바뀐 곳을 찾으려면 줄마다 이름이 달라야 한다.
            var keys = BuildChanges.EntriesOf(catalog, build).Select(entry => entry.Key).ToList();
            Assert.Equal(keys.Count, keys.Distinct().Count());
        });
    }

    [Fact]
    public void PassiveTextMatchesGuideNames()
    {
        var tree = PassiveTree.Bundled;
        Assert.All(BuildCatalogClient.Bundled().Builds, build =>
            Assert.All(build.Stages.SelectMany(stage => stage.Passives).SelectMany(group => group.Notables), notable =>
                Assert.Equal((notable.Ko, notable.En), (tree.TextOf(notable.Node, build.ClassName)!.Ko, tree.TextOf(notable.Node, build.ClassName)!.En))));
    }

    [Fact]
    public void BundledPassiveRoutesCanBeTakenOneByOne()
    {
        var tree = PassiveTree.Bundled;
        var neighbours = tree.Edges
            .SelectMany(edge => new[] { edge, (From: edge.To, To: edge.From) })
            .ToLookup(edge => tree.Nodes[edge.From].Id, edge => tree.Nodes[edge.To].Id);

        Assert.All(BuildCatalogClient.Bundled().Builds, build =>
        {
            var start = tree.StartOf(build.ClassName);
            Assert.NotNull(start);
            var taken = new TakenPassives();
            foreach (var stage in build.Stages)
            {
                foreach (var group in stage.Passives)
                {
                    // 찍지 않은 칸을 되돌리라고 하지 않고, 되돌린 뒤에도 남은 칸이 시작점과 이어져 있다.
                    Assert.All(group.Refund ?? [], node => Assert.Contains(node, taken.All));
                    var own = new HashSet<int>(taken.ActiveIn(group.WeaponSet)) { start.Value };
                    if (group.Reset)
                    {
                        own = [start.Value];
                    }

                    own.ExceptWith(group.Refund ?? []);
                    foreach (var node in group.Route)
                    {
                        Assert.Contains(neighbours[node], own.Contains);
                        Assert.True(own.Add(node));
                        Assert.NotEqual(PassiveKind.ClassStart, tree.Find(node)!.Value.Kind);
                    }

                    Assert.All(group.Notables, notable => Assert.Contains(notable.Node, own));
                    taken.Apply(group);
                    foreach (var set in new int?[] { null, 1, 2 })
                    {
                        AssertConnected(taken.ActiveIn(set), start.Value, neighbours, $"{build.Id} {stage.From} {group.Name} {set}");
                    }
                }

                // 레벨로 받는 포인트에 퀘스트 24점을 더한 것보다 많이 찍으라고 하지 않는다. 60레벨대 캠페인 구간만 다음 구간으로 조금 넘긴다.
                var points = taken.Shared.Count + new[] { 1, 2 }.Max(set => taken.ActiveIn(set).Count - taken.Shared.Count);
                Assert.True(points <= stage.To - 1 + 24 + (stage.To == 64 ? 2 : 0), $"{build.Id} {stage.From}: {points}");
            }
        });
    }

    private static void AssertConnected(IReadOnlySet<int> nodes, int start, ILookup<int, int> neighbours, string where)
    {
        var seen = new HashSet<int> { start };
        var queue = new Queue<int>([start]);
        while (queue.TryDequeue(out var node))
        {
            foreach (var next in neighbours[node].Where(next => nodes.Contains(next) && seen.Add(next)))
            {
                queue.Enqueue(next);
            }
        }

        Assert.True(nodes.All(seen.Contains), $"{where}: {string.Join(',', nodes.Where(node => !seen.Contains(node)))}");
    }

    [Fact]
    public void EverySkillInTheDeadeyeGuideFollowsItsLevelTabs()
    {
        var build = BuildCatalogClient.Bundled().Builds.Single(build => build.Id == "ice-shot-deadeye");

        Assert.Equal([1, 15, 22, 31, 42, 60, 65, 80], build.Stages.Select(stage => stage.From));
        Assert.All(build.Stages.Where(stage => stage.From >= 31), stage =>
            Assert.All(stage.Skills, skill => Assert.NotEmpty(skill.Supports)));
    }

    [Fact]
    public void GuideCanBeCheckedLaterThanTheRestOfTheList()
    {
        var catalog = BuildCatalogClient.Bundled();
        Assert.All(catalog.Builds, build => Assert.True((build.CheckedOn ?? catalog.CheckedOn) >= catalog.CheckedOn));

        var titan = catalog.Builds.Single(build => build.Id == "slam-titan");
        Assert.Equal(("1.0.1", new DateOnly(2026, 12, 28)), (titan.Patch, titan.CheckedOn));
        Assert.Null(catalog.Builds.Single(build => build.Id == "ice-shot-deadeye").Patch);
    }

    [Theory]
    [InlineData("spear-tactician", new[] { 1, 16, 33, 45, 54, 65, 80 })]
    [InlineData("minion-infernalist", new[] { 1, 16, 33, 45, 54, 61, 65, 74, 81, 87 })]
    [InlineData("minion-spirit-walker", new[] { 1, 16, 22, 33, 45, 54, 65, 81, 92, 95 })]
    [InlineData("raging-spirit-infernalist", new[] { 1, 14, 29, 40, 51, 62, 70, 79, 90 })]
    [InlineData("doedre-blood-mage", new[] { 1, 14, 29, 40, 51, 65, 75, 84, 91, 96 })]
    [InlineData("slam-titan", new[] { 1, 14, 22, 31, 45, 56, 67, 75, 85, 91 })]
    public void GuidesFollowTheLevelTabsOfTheirSource(string id, int[] levels)
    {
        var build = BuildCatalogClient.Bundled().Builds.Single(build => build.Id == id);

        Assert.Equal(levels, build.Stages.Select(stage => stage.From));
        Assert.NotEmpty(build.Guides);
        Assert.All(build.Stages, stage => Assert.NotEmpty(stage.Passives));
    }

    [Fact]
    public void AscendancyStepsCanBeTakenOneByOne()
    {
        Assert.All(BuildCatalogClient.Bundled().Builds, build =>
        {
            if (build.Leveling is not { } leveling)
            {
                AssertAscendancy(build, build.Ascendancy, build.AscendancySteps, build.Stages);
                return;
            }

            // 전직은 구간이 바뀔 때만 바꾼다. 한 구간에서 두 전직을 쓰지 않고, 두 전직 모두 쓰는 구간이 있다.
            Assert.NotEqual(build.Ascendancy, leveling.Ascendancy);
            Assert.All(build.Stages, stage => Assert.False(stage.From <= leveling.Until && stage.To > leveling.Until, $"{build.Id} {stage.From}~{stage.To}: 구간 중간에 전직을 바꿈"));
            var before = build.Stages.Where(stage => stage.To <= leveling.Until).ToList();
            var after = build.Stages.Except(before).ToList();
            Assert.NotEmpty(before);
            Assert.NotEmpty(after);
            Assert.All(before, stage => Assert.Equal((leveling.Ascendancy, leveling.Steps), build.AscendancyIn(stage)));
            Assert.All(after, stage => Assert.Equal((build.Ascendancy, build.AscendancySteps), build.AscendancyIn(stage)));
            Assert.Equal([after[0]], build.Stages.Where(stage => build.SwapIn(stage) is not null));
            AssertAscendancy(build, leveling.Ascendancy, leveling.Steps, before);
            AssertAscendancy(build, build.Ascendancy, build.AscendancySteps, after);
        });
    }

    /// <summary>stages는 이 전직을 쓰는 구간이다.</summary>
    private static void AssertAscendancy(Build build, string ascendancy, IReadOnlyList<BuildAscendancyStep> steps, IReadOnlyList<BuildStage> stages)
    {
        var tree = PassiveTree.Ascendancy(ascendancy);
        Assert.NotNull(tree);
        Assert.NotEmpty(steps);
        var links = tree.Edges
            .SelectMany(edge => new[] { edge, (From: edge.To, To: edge.From) })
            .ToLookup(edge => tree.Nodes[edge.From].Id, edge => tree.Nodes[edge.To].Id);
        foreach (var stage in stages)
        {
            var taken = new HashSet<int> { tree.StartOf(ascendancy)!.Value };
            var free = steps.SelectMany(step => step.Free ?? []).ToList();
            foreach (var node in free)
            {
                Assert.Contains(links[node], taken.Contains);
                Assert.True(taken.Add(node));
            }

            foreach (var step in steps.Where(step => step.StateIn(stage) is AscendancyState.Done or AscendancyState.Now))
            {
                Assert.All(step.Nodes!, node =>
                {
                    Assert.Contains(links[node], taken.Contains);
                    Assert.True(taken.Add(node));
                });
            }

            Assert.InRange(taken.Count - 1 - free.Count, 0, 8);
        }

        Assert.All(steps, step =>
        {
            var text = tree.TextOf(step.Nodes![^1], ascendancy);
            Assert.Equal((step.Ko, step.En), (text?.Ko, text?.En));
            Assert.NotEmpty(text!.Stats);
            // 찍는 구간이 있어야 화면에서 "이번 구간" 차례가 온다.
            Assert.True(stages.Any(stage => step.StateIn(stage) == AscendancyState.Now), $"{build.Id} {ascendancy} {step.Ko}: 찍는 구간이 없음");
        });
    }

    [Fact]
    public void PlannerShowsTheSamePassivesAsTheGuideAtEveryLevel()
    {
        var tree = PassiveTree.Bundled;
        Assert.All(BuildCatalogClient.Bundled().Builds, build =>
        {
            var planner = build.Planner!.Value;
            var passives = planner.GetProperty("passives").EnumerateArray()
                .Where(node => !node.GetProperty("id").GetString()!.StartsWith("Ascendancy", StringComparison.Ordinal)).ToList();
            var taken = new TakenPassives();
            foreach (var stage in build.Stages)
            {
                foreach (var passive in stage.Passives)
                {
                    taken.Apply(passive);
                }

                var shown = passives.Count(node => node.GetProperty("level_interval")[0].GetInt32() <= stage.To && node.GetProperty("level_interval")[1].GetInt32() >= stage.To);
                Assert.Equal(taken.ActiveIn(1).Count + taken.ActiveIn(2).Count - taken.Shared.Count, shown);
            }

            foreach (var part in new[] { "skills", "inventory_slots" })
            {
                Assert.All(planner.GetProperty(part).EnumerateArray(), item =>
                {
                    var range = item.GetProperty("level_interval");
                    Assert.InRange(range[0].GetInt32(), 1, range[1].GetInt32());
                    Assert.InRange(range[1].GetInt32(), 1, 100);
                    Assert.DoesNotMatch("[<>{}]", item.GetProperty("additional_text").GetString()!);
                });
            }
        });
    }

    [Fact]
    public void AtlasRoutesCanBeTakenOneByOneAndFillEveryTree()
    {
        var atlas = BuildCatalogClient.Bundled().Atlas!;

        Assert.Equal(["기본", "환영", "탐험", "심연", "균열", "사원", "의식"], atlas.Trees.Select(tree => tree.Name));
        var free = atlas.Free.Select(node => node.Node).ToHashSet();
        Assert.All(atlas.Trees, tree =>
        {
            var map = PassiveTree.Atlas(tree.Name)!;
            var links = map.Edges
                .SelectMany(edge => new[] { edge, (From: edge.To, To: edge.From) })
                .ToLookup(edge => map.Nodes[edge.From].Id, edge => map.Nodes[edge.To].Id);
            var start = map.StartOf(tree.Name)!.Value;
            var taken = new HashSet<int> { start };
            foreach (var node in tree.Steps.SelectMany(step => step.Route))
            {
                Assert.True(links[node].Any(taken.Contains), $"{tree.Name} {node}");
                Assert.True(taken.Add(node), $"{tree.Name} {node}");
            }

            Assert.Equal(tree.Points, taken.Count - 1);
            Assert.DoesNotContain(map.Nodes, node => !taken.Contains(node.Id) && !free.Contains(node.Id));
            Assert.All(tree.Steps, step =>
            {
                Assert.Equal(step.Node, step.Route[^1]);
                Assert.NotEmpty(step.Why);
                Assert.NotEmpty(map.TextOf(step.Node, tree.Name)!.Stats);
                Assert.Equal(step.Pick is null, step.PickWhy is null);
            });
            Assert.All(tree.Phases, phase => Assert.NotEmpty(phase.Steps));
        });
    }

    [Fact]
    public void AtlasProgressCountsTheSmallNodesOnTheWay()
    {
        var tree = BuildCatalogClient.Bundled().Atlas!.Trees[0];
        var steps = tree.Steps.ToList();

        var fresh = new AtlasProgress(tree, new HashSet<string>());
        Assert.Equal((steps[0], tree.Phases[0], 0), (fresh.Next, fresh.Phase, fresh.Taken.Count));

        var some = new AtlasProgress(tree, tree.Phases[0].Steps.Select(tree.Key).ToHashSet());
        Assert.Equal((tree.Phases[1].Steps[0], tree.Phases[1], tree.Phases[0].Points), (some.Next, some.Phase, some.Taken.Count));

        var all = new AtlasProgress(tree, steps.Select(tree.Key).ToHashSet());
        Assert.Null(all.Next);
        Assert.Null(all.Phase);
        Assert.Equal(tree.Points, all.Taken.Count);
    }

    [Fact]
    public void EveryGearLineCanBePriced()
    {
        Assert.All(BuildCatalogClient.Bundled().Builds, build =>
        {
            Assert.All(build.Stages.SelectMany(stage => stage.Gear.Select(gear => (stage, gear))), line =>
            {
                Assert.True(line.gear.Prices is { Count: > 0 }, $"{build.Id} {line.stage.From} {line.gear.Slot}");
                Assert.Equal(line.gear.Prices!.Count, line.gear.Prices.Select(price => price.Label).Distinct().Count());
            });
            var prices = build.Stages.SelectMany(stage => stage.Gear.SelectMany(gear => gear.Prices!).Concat(stage.Todos.SelectMany(todo => todo.Prices ?? [])));
            Assert.All(prices, price =>
            {
                Assert.True(price.Item is not null || price.Category is not null, price.Label);
                Assert.All(price.Stats ?? [], stat => Assert.All(stat.Ids, id => Assert.Matches(@"^(explicit|pseudo|implicit)\.", id)));
            });
        });
    }

    [Fact]
    public void EverySupportGemShowsTheLevelItNeeds()
    {
        var catalog = BuildCatalogClient.Bundled();
        // 메타 젬 안에 넣는 스킬 젬이라 보조 젬 레벨이 없다.
        string[] skillGems = ["원소 약화", "살아있는 폭탄", "시체 폭발", "신성 모독", "전기불꽃", "절망", "전염", "얼음 화살", "시간의 사슬"];

        var used = catalog.Builds.SelectMany(build => build.Stages).SelectMany(stage => stage.Skills).SelectMany(skill => skill.Supports).Distinct().ToList();
        Assert.Equal(skillGems.Order(StringComparer.Ordinal), used.Where(name => catalog.SupportLevelOf(name) is null).Order(StringComparer.Ordinal));
        Assert.All(used.Except(skillGems), name => Assert.InRange(catalog.SupportLevelOf(name)!.Value, 0, 5));
        Assert.Equal((1, 2, 5, 0), (catalog.SupportLevelOf("원소 병기 I"), catalog.SupportLevelOf("원소 병기 II"), catalog.SupportLevelOf("충전된 징표"), catalog.SupportLevelOf("테크로드의 복수")));
    }

    /// <summary>장착했다는 체크는 다음 구간에도 이어지고, 다른 스킬이나 다른 빌드의 같은 보조 젬과는 섞이지 않아야 한다.</summary>
    [Fact]
    public void SupportChecksFollowTheSkillAcrossStages()
    {
        var builds = BuildCatalogClient.Bundled().Builds;
        Assert.All(builds, build => Assert.All(build.Stages, stage =>
        {
            var keys = stage.Skills.SelectMany(skill => skill.Supports.Select(support => build.SupportKey(skill, support))).ToList();
            Assert.Equal(keys.Count, keys.Distinct().Count());
        }));

        var deadeye = builds.Single(build => build.Id == "ice-shot-deadeye");
        var keptGems = deadeye.Stages.Skip(1).Zip(deadeye.Stages, (now, before) => KeysOf(now).Intersect(KeysOf(before)).Count());
        Assert.Contains(keptGems, count => count > 0);

        IEnumerable<string> KeysOf(BuildStage stage) => stage.Skills.SelectMany(skill => skill.Supports.Select(support => deadeye.SupportKey(skill, support)));
    }
}
