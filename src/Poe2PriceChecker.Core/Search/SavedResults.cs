using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Poe2PriceChecker.Core.Search;

/// <summary>
/// 거래소 검색에서 받은 매물을 파일에 남긴다. 프로그램을 껐다 켜도 거래소에 다시 묻지 않고 보여 주려는 것이다.
/// 검색 하나가 파일 하나라서, 매물을 더 받을 때도 그 파일만 고쳐 쓴다.
/// </summary>
/// <param name="folder">서버마다 다른 폴더를 쓴다. 서버가 다르면 같은 조건이어도 매물의 언어가 다르다.</param>
public sealed class SavedResults(string folder, Action<string>? log = null)
{
    /// <summary>이만큼 남긴다. 넘으면 본 지 가장 오래된 것부터 지운다.</summary>
    public const int Max = 50;

    /// <summary>매물에 담는 내용의 뜻이 바뀌면 올린다. 예전 판의 파일은 읽지 않고 새로 찾는다.</summary>
    private const int Version = 1;

    /// <summary>매물을 파일에 적는 방법. 즐겨찾기도 같이 쓴다.</summary>
    internal static readonly JsonSerializerOptions Options = new()
    {
        // 계산해서 얻는 값(예: MarketListing.UnitPrice)은 저장하지 않는다.
        IgnoreReadOnlyProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Action<string> log = log ?? (_ => { });

    /// <summary>찾은 매물이 없으면 남길 것이 없으므로, 예전에 남긴 것도 지우고 다음에 새로 찾게 한다.</summary>
    internal void Save(string key, ItemSearchResult result)
    {
        try
        {
            if (result.All.Count == 0)
            {
                File.Delete(PathOf(key));
                return;
            }

            Directory.CreateDirectory(folder);
            var saved = new Saved(Version, key, result.FoundAt, result.All, [.. result.PendingIds])
            {
                Total = result.Total,
                HasEveryId = result.HasEveryId,
                SortedHere = result.SortedHere,
                QueryId = result.QueryId,
                SearchPage = result.SearchPage,
                ExchangePage = result.ExchangePage,
            };
            File.WriteAllText(PathOf(key), JsonSerializer.Serialize(saved, Options));
            foreach (var old in new DirectoryInfo(folder).GetFiles("*.json").OrderByDescending(file => file.LastWriteTimeUtc).Skip(Max))
            {
                old.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[거래소 검색] 매물을 저장하지 못했습니다: {ex.Message}");
        }
    }

    /// <summary>남겨 둔 매물. 없거나 읽을 수 없으면 null이고, 그때는 새로 찾으면 된다.</summary>
    internal ItemSearchResult? Load(string key, ItemSearchQuery query)
    {
        var path = PathOf(key);
        try
        {
            if (!File.Exists(path)
                || JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Options) is not { Version: Version, Listings: not null, PendingIds: not null } saved
                || saved.Key != key)
            {
                return null;
            }

            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            var result = new ItemSearchResult(query, saved.FoundAt)
            {
                Total = saved.Total,
                HasEveryId = saved.HasEveryId,
                SortedHere = saved.SortedHere,
                QueryId = saved.QueryId ?? string.Empty,
                SearchPage = saved.SearchPage,
                ExchangePage = saved.ExchangePage,
            };
            foreach (var id in saved.PendingIds)
            {
                result.PendingIds.Enqueue(id);
            }

            result.Show(saved.Listings);
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            log($"[거래소 검색] 저장한 매물을 읽지 못해 새로 찾습니다: {ex.Message}");
            return null;
        }
    }

    /// <summary>검색 조건은 길고 파일 이름에 쓸 수 없는 글자가 있어서 줄여 쓴다.</summary>
    private string PathOf(string key) => Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + ".json");

    private sealed record Saved(int Version, string Key, DateTimeOffset FoundAt, IReadOnlyList<MarketListing> Listings, IReadOnlyList<string> PendingIds)
    {
        public int Total { get; init; }
        public bool HasEveryId { get; init; }
        public bool SortedHere { get; init; }
        public string? QueryId { get; init; }
        public Uri? SearchPage { get; init; }
        public Uri? ExchangePage { get; init; }
    }
}
