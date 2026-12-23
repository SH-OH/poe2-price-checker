using System.Text;

namespace Poe2PriceChecker.Core.Builds;

/// <summary>게임의 빌드 플래너 폴더에 있는 파일이 이 빌드의 지금 내용과 같은지.</summary>
public enum PlannerState
{
    /// <summary>이 빌드에는 플래너 파일이 없다.</summary>
    Unavailable,
    NotSaved,
    Outdated,
    Saved,
}

/// <summary>
/// 빌드를 POE2 게임 안의 빌드 플래너 파일(.build)로 저장한다. 게임은 이 폴더를 지켜보다가 새 파일을 목록에 넣는다.
/// 형식과 폴더는 GGG 문서를 따른다: https://www.pathofexile.com/developer/docs/game
/// </summary>
public static class PlannerFile
{
    /// <summary>"내 문서"가 OneDrive로 옮겨져 있어도 맞는 위치를 준다.</summary>
    public static string GameFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile 2");

    public static string FolderIn(string gameFolder) => Path.Combine(gameFolder, "BuildPlanner");

    /// <summary>빌드 id가 파일 이름이 되므로 이름에 못 쓰는 글자는 뺀다.</summary>
    public static string PathFor(Build build, string gameFolder) =>
        Path.Combine(FolderIn(gameFolder), $"poe2pc-{string.Concat(build.Id.Where(letter => char.IsAsciiLetterOrDigit(letter) || letter == '-'))}.build");

    public static PlannerState StateOf(Build build, string gameFolder)
    {
        if (build.Planner is not { } planner)
        {
            return PlannerState.Unavailable;
        }

        var file = PathFor(build, gameFolder);
        return !File.Exists(file) ? PlannerState.NotSaved
            : File.ReadAllText(file) == planner.GetRawText() ? PlannerState.Saved
            : PlannerState.Outdated;
    }

    /// <summary>게임 폴더에 저장하고 파일 위치를 돌려준다. 같은 빌드의 전 파일은 바꾼다. 다른 파일은 건드리지 않는다.</summary>
    public static string Save(Build build, string gameFolder)
    {
        var planner = build.Planner ?? throw new InvalidOperationException($"빌드 '{build.Id}'에 플래너 파일이 없습니다.");
        var file = PathFor(build, gameFolder);
        Directory.CreateDirectory(FolderIn(gameFolder));
        // 게임이 반쯤 쓴 파일을 읽지 않도록 다 쓴 뒤에 이름을 바꾼다.
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, planner.GetRawText(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temporary, file, overwrite: true);
        return file;
    }
}
