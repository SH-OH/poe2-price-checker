using System.Text.Json;

namespace Poe2PriceChecker.Core.Builds;

public enum PassiveKind
{
    Small,
    Notable,
    Keystone,
    JewelSocket,
    ClassStart,
}

public readonly record struct PassiveNode(int Id, double X, double Y, PassiveKind Kind);

/// <summary>칸의 한국어 이름, 영어 이름, 효과.</summary>
public sealed record PassiveText(string Ko, string En, IReadOnlyList<string> Stats);

/// <summary>
/// 패시브 트리의 칸 위치와 이음줄(data/passive-tree.json). GGG가 공개한 1.0.0 트리에서 전직 트리를 뺀 것이다.
/// 파일의 nodes는 [번호, x, y, 종류], edges는 nodes 안의 순서 두 개다.
/// 전직 트리(data/ascendancy-tree.json)와 아틀라스 트리(data/atlas-tree.json)는 하나씩 따로 있다. 거기서는 직업 이름 자리에 트리 이름을 쓴다.
/// </summary>
public sealed class PassiveTree
{
    private static readonly Lazy<PassiveTree> Shared = new(Load);
    private static readonly Lazy<Dictionary<string, PassiveTree>> Ascendancies = new(() => LoadSmall("ascendancy-tree.json", "ascendancies"));
    private static readonly Lazy<Dictionary<string, PassiveTree>> Atlases = new(() => LoadSmall("atlas-tree.json", "trees"));

    private readonly Dictionary<int, int> positions;
    private readonly Dictionary<string, int> starts;
    private readonly Lazy<Texts> texts;

    /// <summary>모든 직업이 같이 쓰는 글과, 직업마다 이름이나 효과가 다른 칸의 글.</summary>
    private sealed record Texts(Dictionary<int, PassiveText> Common, Dictionary<string, Dictionary<int, PassiveText>> ByClass);

    private PassiveTree(string version, Dictionary<string, int> starts, IReadOnlyList<PassiveNode> nodes, IReadOnlyList<(int From, int To)> edges, Func<Texts> loadTexts)
    {
        texts = new Lazy<Texts>(loadTexts);
        Version = version;
        this.starts = starts;
        Nodes = nodes;
        Edges = edges;
        positions = nodes.Select((node, index) => (node.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
    }

    /// <summary>프로그램에 들어 있는 트리.</summary>
    public static PassiveTree Bundled => Shared.Value;

    /// <summary>전직 트리. name은 게임의 한국어 전직 이름. 이 프로그램이 모르는 전직이면 null.</summary>
    public static PassiveTree? Ascendancy(string name) => Ascendancies.Value.GetValueOrDefault(name);

    /// <summary>아틀라스 트리. name은 "기본", "환영"처럼 화면에 적는 이름. 이 프로그램이 모르는 트리면 null.</summary>
    public static PassiveTree? Atlas(string name) => Atlases.Value.GetValueOrDefault(name);

    public string Version { get; }
    public IReadOnlyList<PassiveNode> Nodes { get; }

    /// <summary>이어진 두 칸. Nodes 안의 순서로 적는다.</summary>
    public IReadOnlyList<(int From, int To)> Edges { get; }

    /// <summary>노드 번호로 칸을 찾는다. 새 패치에서 생긴 칸처럼 이 트리에 없으면 null.</summary>
    public PassiveNode? Find(int id) => positions.TryGetValue(id, out var index) ? Nodes[index] : null;

    /// <summary>직업의 시작 칸. className은 게임의 한국어 직업 이름.</summary>
    public int? StartOf(string className) => starts.TryGetValue(EnglishClass(className), out var id) ? id : null;

    /// <summary>칸의 이름과 효과. 직업마다 다른 칸은 그 직업의 것을 돌려준다. 직업 시작 칸처럼 글이 없으면 null.</summary>
    public PassiveText? TextOf(int id, string className) =>
        texts.Value.ByClass.GetValueOrDefault(EnglishClass(className))?.GetValueOrDefault(id)
        ?? texts.Value.Common.GetValueOrDefault(id);

    private static string EnglishClass(string className) =>
        className switch
        {
            "레인저" => "Ranger",
            "위치" => "Witch",
            "머서너리" => "Mercenary",
            "워리어" => "Warrior",
            "소서리스" => "Sorceress",
            "몽크" => "Monk",
            "헌트리스" => "Huntress",
            "드루이드" => "Druid",
            _ => className,
        };

    /// <summary>data/passive-text.json: stats는 효과 문구 모음, 칸은 [한국어 이름, 영어 이름, 효과 번호들]이다.</summary>
    private static Texts LoadTexts()
    {
        using var stream = typeof(PassiveTree).Assembly.GetManifestResourceStream("Poe2PriceChecker.passive-text.json")
            ?? throw new InvalidOperationException("프로그램에 패시브 설명이 없습니다.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        var stats = root.GetProperty("stats").EnumerateArray().Select(stat => stat.GetString() ?? string.Empty).ToArray();
        return new Texts(
            Read(root.GetProperty("nodes")),
            root.GetProperty("classes").EnumerateObject().ToDictionary(entry => entry.Name, entry => Read(entry.Value)));

        Dictionary<int, PassiveText> Read(JsonElement nodes) => nodes.EnumerateObject().ToDictionary(
            node => int.Parse(node.Name, System.Globalization.CultureInfo.InvariantCulture),
            node => new PassiveText(
                node.Value[0].GetString() ?? string.Empty,
                node.Value[1].GetString() ?? string.Empty,
                node.Value[2].EnumerateArray().Select(index => stats[index.GetInt32()]).ToList()));
    }

    private static PassiveTree Load()
    {
        using var stream = typeof(PassiveTree).Assembly.GetManifestResourceStream("Poe2PriceChecker.passive-tree.json")
            ?? throw new InvalidOperationException("프로그램에 패시브 트리가 없습니다.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        return new PassiveTree(
            root.GetProperty("version").GetString() ?? string.Empty,
            root.GetProperty("starts").EnumerateObject().ToDictionary(start => start.Name, start => start.Value.GetInt32()),
            root.GetProperty("nodes").EnumerateArray()
                .Select(node => new PassiveNode(node[0].GetInt32(), node[1].GetDouble(), node[2].GetDouble(), (PassiveKind)node[3].GetInt32()))
                .ToList(),
            root.GetProperty("edges").EnumerateArray().Select(edge => (edge[0].GetInt32(), edge[1].GetInt32())).ToList(),
            LoadTexts);
    }

    /// <summary>글까지 함께 든 작은 트리 파일. group은 트리 목록의 이름이다. nodes는 [번호, x, y, 종류, 한국어 이름, 영어 이름, 효과들]이다.</summary>
    private static Dictionary<string, PassiveTree> LoadSmall(string file, string group)
    {
        using var stream = typeof(PassiveTree).Assembly.GetManifestResourceStream($"Poe2PriceChecker.{file}")
            ?? throw new InvalidOperationException($"프로그램에 {file}이 없습니다.");
        using var document = JsonDocument.Parse(stream);
        var version = document.RootElement.GetProperty("version").GetString() ?? string.Empty;
        var trees = new Dictionary<string, PassiveTree>(StringComparer.Ordinal);
        foreach (var entry in document.RootElement.GetProperty(group).EnumerateArray())
        {
            var name = entry.GetProperty("ko").GetString() ?? string.Empty;
            var nodes = new List<PassiveNode>();
            var common = new Dictionary<int, PassiveText>();
            foreach (var node in entry.GetProperty("nodes").EnumerateArray())
            {
                var id = node[0].GetInt32();
                nodes.Add(new PassiveNode(id, node[1].GetDouble(), node[2].GetDouble(), (PassiveKind)node[3].GetInt32()));
                common[id] = new PassiveText(
                    node[4].GetString() ?? string.Empty,
                    node[5].GetString() ?? string.Empty,
                    node[6].EnumerateArray().Select(stat => stat.GetString() ?? string.Empty).ToList());
            }

            trees[name] = new PassiveTree(
                version,
                new Dictionary<string, int> { [name] = entry.GetProperty("start").GetInt32() },
                nodes,
                entry.GetProperty("edges").EnumerateArray().Select(edge => (edge[0].GetInt32(), edge[1].GetInt32())).ToList(),
                () => new Texts(common, []));
        }

        return trees;
    }
}
