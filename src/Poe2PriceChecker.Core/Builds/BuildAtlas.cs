namespace Poe2PriceChecker.Core.Builds;

/// <summary>
/// 아틀라스 트리에서 찍을 큰 칸 하나. Route는 여기까지 가면서 찍는 작은 칸을 포함한 노드 번호이고 마지막이 Node다.
/// Pick은 여러 효과 가운데 하나를 고르는 칸에서 추천하는 것이다.
/// </summary>
public sealed record AtlasStep(int Node, string Why, IReadOnlyList<int> Route, string? Pick = null, string? PickWhy = null);

/// <summary>이어서 찍을 칸을 묶은 구간. "초반"처럼 짧은 이름을 쓴다.</summary>
public sealed record AtlasPhase(string Name, string When, string Note, IReadOnlyList<AtlasStep> Steps)
{
    public int Points => Steps.Sum(step => step.Route.Count);
}

/// <summary>아틀라스 트리 하나. 그림은 PassiveTree.Atlas(Name)이고, Points는 다 찍는 데 드는 포인트다.</summary>
public sealed record AtlasTree(
    string Id, string Name, string Summary, int Points, IReadOnlyList<AtlasPhase> Phases, IReadOnlyList<string> Cautions)
{
    public IEnumerable<AtlasStep> Steps => Phases.SelectMany(phase => phase.Steps);

    /// <summary>찍었다고 체크한 것을 저장할 때 쓰는 이름. 빌드와 상관없이 같다.</summary>
    public string Key(AtlasStep step) => $"{BuildAtlas.KeyPrefix}{Id}/{step.Node}";
}

/// <summary>포인트를 쓰지 않는 칸. Place(한국어 지도 이름)에 처음 들어가면 켜진다.</summary>
public sealed record AtlasFreeNode(int Node, string Place);

/// <summary>엔드게임의 아틀라스 패시브 안내. 모든 빌드가 같이 쓴다.</summary>
public sealed record BuildAtlas(
    IReadOnlyList<BuildNote> Points,
    IReadOnlyList<AtlasTree> Trees,
    IReadOnlyList<AtlasFreeNode> Free,
    IReadOnlyList<BuildNote> Masters,
    string MastersNote,
    IReadOnlyList<BuildGuide> Guides,
    string? SourceNote = null)
{
    public const string KeyPrefix = "atlas/";

    /// <summary>아틀라스가 열리는 때(6막을 끝낸 뒤)의 레벨.</summary>
    public const int OpensAt = 65;
}

/// <summary>트리 하나를 어디까지 찍었는지. done은 캐릭터가 체크한 것 전부다.</summary>
public sealed class AtlasProgress
{
    public AtlasProgress(AtlasTree tree, IReadOnlySet<string> done)
    {
        Done = tree.Steps.Where(step => done.Contains(tree.Key(step))).ToHashSet();
        Taken = Done.SelectMany(step => step.Route).ToHashSet();
        Next = tree.Steps.FirstOrDefault(step => !Done.Contains(step));
        Phase = tree.Phases.FirstOrDefault(phase => phase.Steps.Any(step => !Done.Contains(step)));
    }

    public IReadOnlySet<AtlasStep> Done { get; }

    /// <summary>찍은 칸. 지나온 작은 칸도 들어 있어서, 수가 곧 쓴 포인트다.</summary>
    public IReadOnlySet<int> Taken { get; }

    /// <summary>다음에 찍을 칸. 다 찍었으면 null.</summary>
    public AtlasStep? Next { get; }

    /// <summary>지금 찍고 있는 구간. 다 찍었으면 null.</summary>
    public AtlasPhase? Phase { get; }
}
