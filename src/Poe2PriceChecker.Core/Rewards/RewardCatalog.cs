using System.Text.Json;
using System.Text.Json.Serialization;

namespace Poe2PriceChecker.Core.Rewards;

/// <summary>보상의 종류. 값을 매기는 방법이 다르다.</summary>
public enum RewardKind
{
    /// <summary>화폐, 룬처럼 화폐 거래소에서 파는 것. 시세표에 값이 있다.</summary>
    Exchange,

    /// <summary>"고유 반지"처럼 부위만 정해지고 무엇이 나올지 모르는 고유 아이템.</summary>
    Unique,

    /// <summary>스킬 젬. 시세표에 값이 없다.</summary>
    Skill,

    /// <summary>그 밖에 시세표에 값이 없는 것.</summary>
    Other,
}

/// <summary>베리시움 유적에서 고를 수 있는 보상 하나.</summary>
/// <param name="Ko">한국어 클라이언트의 이름.</param>
/// <param name="En">영어 클라이언트의 이름.</param>
/// <param name="Counts">나올 수 있는 개수. 화면에서 잘못 읽은 숫자를 바로잡는 데 쓴다.</param>
/// <param name="Id">거래소 화폐 id. <see cref="RewardKind.Exchange"/>일 때만 있다.</param>
/// <param name="Slots">나올 수 있는 고유 아이템의 부위. <see cref="RewardKind.Unique"/>일 때만 있고, 부위를 모르면 비어 있다.</param>
public sealed record Reward(
    string Ko,
    string En,
    RewardKind Kind,
    IReadOnlyList<int> Counts,
    string? Id = null,
    IReadOnlyList<string>? Slots = null)
{
    public string NameFor(GameLanguage language) => language == GameLanguage.Korean ? Ko : En;
}

/// <summary>한 부위에서 나올 수 있는 고유 아이템. Group은 거래소의 큰 분류(accessory, armour, weapon)다.</summary>
public sealed record UniquePool(string Group, IReadOnlyList<string> Names);

/// <summary>
/// 베리시움 유적의 "룬형태 조합" 보상 목록 (data/remnant-rewards.json). 가격은 없고 이름과 개수만 있다.
/// tools/make_remnant_rewards.py 로 다시 만든다.
/// </summary>
public sealed record RewardCatalog(DateOnly CheckedOn, IReadOnlyList<Reward> Rewards, IReadOnlyDictionary<string, UniquePool> Uniques)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly Lazy<RewardCatalog> Shared = new(Load);

    /// <summary>프로그램에 들어 있는 목록.</summary>
    public static RewardCatalog Bundled => Shared.Value;

    private static RewardCatalog Load()
    {
        using var stream = typeof(RewardCatalog).Assembly.GetManifestResourceStream("Poe2PriceChecker.remnant-rewards.json")
            ?? throw new InvalidOperationException("프로그램에 유적 보상 목록이 없습니다.");
        return JsonSerializer.Deserialize<RewardCatalog>(stream, JsonOptions)
            ?? throw new InvalidDataException("유적 보상 목록이 비어 있습니다.");
    }
}
