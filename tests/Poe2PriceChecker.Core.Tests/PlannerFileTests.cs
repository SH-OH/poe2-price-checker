using System.Text.Json;
using Poe2PriceChecker.Core.Builds;

namespace Poe2PriceChecker.Core.Tests;

public sealed class PlannerFileTests : IDisposable
{
    private readonly string gameFolder = Path.Combine(Path.GetTempPath(), "poe2pc-planner-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(gameFolder))
        {
            Directory.Delete(gameFolder, recursive: true);
        }
    }

    private static Build Build(string? planner, string id = "ice-shot") => new(
        id, "가", "가", "레인저", "데드아이", "요약", [], [], new BuildStart("없음", "", [], [], ""), [], new Dictionary<string, string>(), [], [], [],
        Planner: planner is null ? null : JsonSerializer.Deserialize<JsonElement>(planner));

    [Fact]
    public void SavesTheFileWhereTheGameLooks()
    {
        var build = Build("""{"name":"얼음 화살"}""");
        Assert.Equal(PlannerState.NotSaved, PlannerFile.StateOf(build, gameFolder));

        var file = PlannerFile.Save(build, gameFolder);

        Assert.Equal(Path.Combine(gameFolder, "BuildPlanner", "poe2pc-ice-shot.build"), file);
        // 맨 앞에 BOM이 없는 UTF-8이어야 한다.
        Assert.Equal((byte)'{', File.ReadAllBytes(file)[0]);
        Assert.Equal("얼음 화살", JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("name").GetString());
        Assert.Equal(PlannerState.Saved, PlannerFile.StateOf(build, gameFolder));
        Assert.Equal([file], Directory.GetFiles(PlannerFile.FolderIn(gameFolder)));
    }

    [Fact]
    public void ReplacesOnlyItsOwnFileWhenTheGuideChanges()
    {
        PlannerFile.Save(Build("""{"name":"전"}"""), gameFolder);
        var other = Path.Combine(PlannerFile.FolderIn(gameFolder), "mine.build");
        File.WriteAllText(other, "내 파일");
        var changed = Build("""{"name":"새"}""");
        Assert.Equal(PlannerState.Outdated, PlannerFile.StateOf(changed, gameFolder));

        PlannerFile.Save(changed, gameFolder);

        Assert.Equal(PlannerState.Saved, PlannerFile.StateOf(changed, gameFolder));
        Assert.Equal("내 파일", File.ReadAllText(other));
    }

    [Fact]
    public void BuildWithoutPlannerHasNothingToSave()
    {
        var build = Build(null);
        Assert.Equal(PlannerState.Unavailable, PlannerFile.StateOf(build, gameFolder));
        Assert.Throws<InvalidOperationException>(() => PlannerFile.Save(build, gameFolder));
        Assert.False(Directory.Exists(gameFolder));
    }

    [Fact]
    public void IdCannotLeaveTheFolder() =>
        Assert.Equal(PlannerFile.FolderIn(gameFolder), Path.GetDirectoryName(PlannerFile.PathFor(Build("{}", "../../a\\b"), gameFolder)));
}
