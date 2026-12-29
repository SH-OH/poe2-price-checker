using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Search;

/// <summary>거래소 검색에서 찾았던 것 하나. 조건을 모두 갖고 있어서 그대로 다시 찾을 수 있다.</summary>
/// <param name="At">매물을 받은 때. 받아 둔 매물을 다시 본 것이면 처음 받은 때다.</param>
/// <param name="Server">아이템 이름의 언어가 서버마다 달라서, 찾은 서버에서만 다시 쓴다.</param>
public sealed record RecentSearch(GameServer Server, DateTimeOffset At, ItemSearchQuery Query)
{
    /// <summary>보는 방법(정렬, 사는 방법)만 다르고 찾는 것은 같은지. 이런 검색은 목록에 한 줄만 남긴다.</summary>
    internal bool IsSameSearch(RecentSearch other) =>
        Server == other.Server && ItemSearchService.IsSame(Plain(Query), Plain(other.Query));

    private static ItemSearchQuery Plain(ItemSearchQuery query) => query with
    {
        Method = BuyMethod.All,
        Sort = SearchSort.PriceAscending,
        StatSorts = [],
        SortsFrontOnly = false,
    };
}

/// <summary>거래소 검색의 최근 검색 목록. 프로그램을 껐다 켜도 남도록 파일에 저장한다.</summary>
public sealed class SearchHistory(string path, Action<string>? log = null)
{
    /// <summary>서버마다 이만큼 남긴다.</summary>
    public const int Max = 10;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // 계산해서 얻는 값(예: SearchTarget.HasMods)은 저장하지 않는다.
        IgnoreReadOnlyProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(), new FilterConverter() },
    };

    private readonly Action<string> log = log ?? (_ => { });
    private List<RecentSearch>? entries;

    /// <summary>이 서버에서 찾았던 것. 최근 것이 앞이다.</summary>
    public IReadOnlyList<RecentSearch> For(GameServer server) => [.. Entries.Where(entry => entry.Server == server)];

    /// <summary>방금 찾은 것을 맨 앞에 넣는다. 같은 검색이 이미 있으면 그것을 대신한다.</summary>
    public void Add(RecentSearch search)
    {
        Entries.RemoveAll(search.IsSameSearch);
        Entries.Insert(0, search);
        foreach (var old in For(search.Server).Skip(Max))
        {
            Entries.Remove(old);
        }

        Save();
    }

    private List<RecentSearch> Entries => entries ??= Load();

    private List<RecentSearch> Load()
    {
        var loaded = new List<RecentSearch>();
        try
        {
            if (File.Exists(path))
            {
                foreach (var node in JsonNode.Parse(File.ReadAllText(path)) as JsonArray ?? [])
                {
                    if (Read(node) is { } entry)
                    {
                        loaded.Add(entry);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"[최근 검색] 읽지 못해 빈 목록으로 시작합니다: {ex.Message}");
        }

        return loaded;
    }

    /// <summary>다른 버전이 저장해서 읽을 수 없는 줄은 그 줄만 버린다.</summary>
    private RecentSearch? Read(JsonNode? node)
    {
        try
        {
            if (node.Deserialize<RecentSearch>(Options) is { Query: { Target.Value: not null, StatGroups: not null, StatSorts: not null, Filters: not null } query } entry
                && query.StatGroups.All(group => group.Stats is { } stats && stats.All(stat => stat is { StatId: not null, SameIds: not null }))
                && query.StatSorts.All(sort => sort.Stat is null or { Id: not null, SameIds: not null }))
            {
                // 없어진 필터는 빼고 나머지 조건으로 찾는다.
                return entry with
                {
                    Query = query with
                    {
                        Filters = [.. query.Filters.Where(value => value.Filter is not null)],
                        StatSorts = [.. query.StatSorts.Where(sort => sort is { Stat: not null } or { Filter: not null })],
                    },
                };
            }

            log("[최근 검색] 내용이 빠진 줄을 버렸습니다.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            log($"[최근 검색] 읽지 못한 줄을 버렸습니다: {ex.Message}");
        }

        return null;
    }

    private void Save()
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(Entries, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[최근 검색] 저장하지 못했습니다: {ex.Message}");
        }
    }

    /// <summary>필터는 설명까지 통째로 저장하지 않고 id만 적는다.</summary>
    private sealed class FilterConverter : JsonConverter<TradeFilter>
    {
        public override TradeFilter? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var id = reader.GetString();
            return TradeFilters.All.FirstOrDefault(filter => filter.Id == id);
        }

        public override void Write(Utf8JsonWriter writer, TradeFilter value, JsonSerializerOptions options) => writer.WriteStringValue(value.Id);
    }
}
