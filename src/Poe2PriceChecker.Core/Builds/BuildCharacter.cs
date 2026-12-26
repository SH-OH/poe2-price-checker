using System.Text.Json.Serialization;

namespace Poe2PriceChecker.Core.Builds;

/// <summary>빌드 찾기에서 따라 키우는 캐릭터 하나. 레벨, 마지막으로 본 탭, 체크한 것을 캐릭터마다 따로 둔다.</summary>
public sealed class BuildCharacter
{
    /// <summary>그 빌드의 첫 캐릭터는 빌드 id와 같고, 그다음부터는 뒤에 "-2", "-3"이 붙는다.</summary>
    public string Id { get; set; } = string.Empty;

    public string BuildId { get; set; } = string.Empty;

    /// <summary>사용자가 지은 이름. 없으면 빌드 이름으로 보여 준다.</summary>
    public string? Name { get; set; }

    public int Level { get; set; } = 1;

    /// <summary>마지막으로 본 탭. 아직 없으면 null.</summary>
    public string? Tab { get; set; }

    /// <summary>아틀라스 탭에서 마지막으로 본 트리의 id. 아직 없으면 null.</summary>
    public string? AtlasTree { get; set; }

    /// <summary>체크한 할 일, 패시브, 퀘스트, 아틀라스.</summary>
    public HashSet<string> Done { get; set; } = [];

    [JsonIgnore]
    public bool HasAtlas => Done.Any(IsAtlas);

    /// <summary>다른 캐릭터의 아틀라스 체크를 그대로 가져온다. 이 캐릭터에 있던 아틀라스 체크는 지운다.</summary>
    public void CopyAtlasFrom(BuildCharacter other)
    {
        var copied = other.Done.Where(IsAtlas).ToList();
        Done.RemoveWhere(IsAtlas);
        Done.UnionWith(copied);
    }

    private static bool IsAtlas(string key) => key.StartsWith(BuildAtlas.KeyPrefix, StringComparison.Ordinal);

    /// <summary>화면에 보여 줄 이름. 같은 빌드로 둘 이상 키우면 번호로 구분한다.</summary>
    public string DisplayName(string buildName) =>
        !string.IsNullOrWhiteSpace(Name) ? Name
        : Id.Length > BuildId.Length + 1 ? $"{buildName} {Id[(BuildId.Length + 1)..]}"
        : buildName;
}

public static class BuildCharacters
{
    /// <summary>캐릭터를 새로 만들어 목록 끝에 넣는다.</summary>
    public static BuildCharacter Add(List<BuildCharacter> characters, string buildId, int level)
    {
        var id = buildId;
        for (var number = 2; characters.Any(character => character.Id == id); number++)
        {
            id = $"{buildId}-{number}";
        }

        var added = new BuildCharacter { Id = id, BuildId = buildId, Level = Math.Clamp(level, 1, 100) };
        characters.Add(added);
        return added;
    }

    /// <summary>
    /// v1.11.0까지의 저장 내용(고른 빌드 하나, 모든 빌드가 함께 쓰던 레벨, 한데 모은 체크)을 빌드마다 캐릭터 하나로 나눈다.
    /// 고른 빌드가 아니면 레벨을 알 수 없으므로, 체크한 것이 있는 가장 높은 구간의 시작 레벨로 둔다.
    /// </summary>
    public static List<BuildCharacter> FromShared(string? buildId, int level, IEnumerable<string> done)
    {
        var checks = done.Where(key => key.IndexOf('/') > 0).ToLookup(key => key[..key.IndexOf('/')], StringComparer.Ordinal);
        var ids = checks.Select(group => group.Key);
        if (!string.IsNullOrEmpty(buildId))
        {
            ids = ids.Prepend(buildId);
        }

        var characters = new List<BuildCharacter>();
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            var reached = checks[id].Select(key => int.TryParse(key.Split('/')[1], out var from) ? from : 1).DefaultIfEmpty(1).Max();
            Add(characters, id, id == buildId ? level : reached).Done.UnionWith(checks[id]);
        }

        return characters;
    }
}
