using System.Text.Json;

namespace Poe2PriceChecker.Core.Ninja;

/// <summary>
/// 고유 아이템의 한글 이름을 영어 이름으로 바꾼다. 카카오 거래소에는 한글 이름만, 시세표에는 영어 이름만 있다.
/// 목록은 tools/make_unique_names.py로 만든다. 목록에 없으면 시세표를 못 볼 뿐 거래소 검색은 그대로 된다.
/// </summary>
public static class UniqueNames
{
    private static readonly Lazy<Dictionary<string, string>> Names = new(Load);

    /// <summary>영어 이름. 목록에 없으면(이미 영어거나 새 아이템이면) 받은 이름 그대로.</summary>
    public static string English(string name) => Names.Value.GetValueOrDefault(name, name);

    private static Dictionary<string, string> Load()
    {
        using var stream = typeof(UniqueNames).Assembly.GetManifestResourceStream("Poe2PriceChecker.unique-names.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }
}
