using System.Text.Json;
using System.Text.Json.Nodes;

namespace Poe2PriceChecker.Core.Search;

/// <summary>매물에 적힌 가격.</summary>
public sealed record ListedPrice(double Amount, string CurrencyId, string CurrencyName)
{
    public static ListedPrice Of(MarketListing listing) => new(listing.Amount, listing.CurrencyId, listing.CurrencyName);
}

/// <summary>즐겨찾기한 매물 하나. 아이템 정보를 통째로 갖고 있어서 팔린 뒤에도 볼 수 있다.</summary>
/// <param name="League">매물은 리그마다 따로라서 그 리그를 볼 때만 보여 준다.</param>
/// <param name="Listing">마지막으로 확인했을 때의 매물. 내려갔으면 내려가기 전의 것이다.</param>
/// <param name="AddedPrice">즐겨찾기했을 때의 가격. 그 뒤로 바뀌었는지 알려 주려고 둔다.</param>
public sealed record FavoriteListing(GameServer Server, string League, DateTimeOffset AddedAt, MarketListing Listing, ListedPrice AddedPrice)
{
    /// <summary>거래소에 아직 있는지 마지막으로 확인한 때. 확인한 적이 없으면 null.</summary>
    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>마지막으로 확인했을 때 거래소에 없었다. 팔렸거나 판매자가 내린 것이고, 둘 중 어느 쪽인지는 알 수 없다.</summary>
    public bool IsGone { get; init; }

    public string Id => Listing.Id!;
    public bool PriceChanged => AddedPrice.Amount != Listing.Amount || AddedPrice.CurrencyId != Listing.CurrencyId;
}

/// <summary>거래소 검색에서 즐겨찾기한 매물 목록. 프로그램을 껐다 켜도 남도록 파일에 저장한다.</summary>
public sealed class FavoriteListings(string path, Action<string>? log = null, TimeProvider? clock = null)
{
    /// <summary>서버와 리그마다 이만큼 담는다. 저절로 지우면 아끼던 것이 사라지므로, 넘으면 더 담지 않는다.</summary>
    public const int Max = 50;

    private readonly Action<string> log = log ?? (_ => { });
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private List<FavoriteListing>? entries;

    /// <summary>즐겨찾기할 수 있는 매물인지. 묶음 판매와 게임 안 화폐 거래소의 평균은 매물 번호가 없어서 다시 찾을 수 없다.</summary>
    public static bool CanAdd(MarketListing listing) => !string.IsNullOrEmpty(listing.Id);

    /// <summary>이 서버와 리그에서 즐겨찾기한 것. 최근에 담은 것이 앞이다.</summary>
    public IReadOnlyList<FavoriteListing> For(GameServer server, string league) =>
        [.. Entries.Where(entry => entry.Server == server && entry.League == league).OrderByDescending(entry => entry.AddedAt)];

    public bool Has(GameServer server, string league, string? id) => id is not null && Entries.Any(entry => Is(entry, server, league, id));

    /// <summary>매물을 담는다. 이미 있으면 그대로 둔다. 자리가 없으면 담지 않고 false.</summary>
    public bool Add(GameServer server, string league, MarketListing listing) =>
        CanAdd(listing) && Add(new FavoriteListing(server, league, clock.GetUtcNow(), listing, ListedPrice.Of(listing)));

    /// <summary>뺐던 것을 담았던 때와 가격 그대로 다시 넣을 때도 쓴다.</summary>
    public bool Add(FavoriteListing favorite)
    {
        if (Has(favorite.Server, favorite.League, favorite.Id))
        {
            return true;
        }

        if (For(favorite.Server, favorite.League).Count >= Max)
        {
            return false;
        }

        Entries.Add(favorite);
        Save();
        return true;
    }

    public void Remove(GameServer server, string league, string id)
    {
        if (Entries.RemoveAll(entry => Is(entry, server, league, id)) > 0)
        {
            Save();
        }
    }

    /// <summary>거래소에서 확인한 것을 적는다. 확인하는 동안 뺀 것은 다시 넣지 않는다.</summary>
    /// <param name="checkedListings">매물 번호와 지금 매물. 거래소에 없으면 null이다.</param>
    public void Update(GameServer server, string league, IReadOnlyDictionary<string, MarketListing?> checkedListings)
    {
        var now = clock.GetUtcNow();
        for (var i = 0; i < Entries.Count; i++)
        {
            var entry = Entries[i];
            if (entry.Server == server && entry.League == league && checkedListings.TryGetValue(entry.Id, out var current))
            {
                Entries[i] = entry with
                {
                    CheckedAt = now,
                    IsGone = current is null,
                    // 합계 옵션은 그것을 조건으로 찾았을 때만 거래소가 알려 주므로, 받아 둔 것을 이어 쓴다.
                    Listing = current is null ? entry.Listing : current with { Totals = entry.Listing.Totals },
                };
            }
        }

        Save();
    }

    private static bool Is(FavoriteListing entry, GameServer server, string league, string id) =>
        entry.Server == server && entry.League == league && entry.Id == id;

    private List<FavoriteListing> Entries => entries ??= Load();

    private List<FavoriteListing> Load()
    {
        var loaded = new List<FavoriteListing>();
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
            log($"[즐겨찾기] 읽지 못해 빈 목록으로 시작합니다: {ex.Message}");
            KeepBroken();
        }

        return loaded;
    }

    /// <summary>다른 버전이 저장해서 읽을 수 없는 줄은 그 줄만 버린다.</summary>
    private FavoriteListing? Read(JsonNode? node)
    {
        try
        {
            if (node.Deserialize<FavoriteListing>(SavedResults.Options) is { League: not null, AddedPrice.CurrencyId: not null, Listing: { CurrencyId: not null, Mods: not null, Totals: not null, States: not null, Skills: not null } listing } entry
                && CanAdd(listing))
            {
                return entry;
            }

            log("[즐겨찾기] 내용이 빠진 줄을 버렸습니다.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            log($"[즐겨찾기] 읽지 못한 줄을 버렸습니다: {ex.Message}");
        }

        return null;
    }

    /// <summary>즐겨찾기는 다시 받을 수 없으므로, 깨진 파일도 덮어쓰지 않고 옆에 남겨 둔다.</summary>
    private void KeepBroken()
    {
        try
        {
            File.Copy(path, path + ".broken", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[즐겨찾기] 읽지 못한 파일을 남겨 두지 못했습니다: {ex.Message}");
        }
    }

    private void Save()
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            // 쓰는 도중에 꺼져도 예전 목록이 남게 다른 파일에 쓴 뒤 바꾼다.
            var writing = path + ".new";
            File.WriteAllText(writing, JsonSerializer.Serialize(Entries, SavedResults.Options));
            File.Move(writing, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[즐겨찾기] 저장하지 못했습니다: {ex.Message}");
        }
    }
}
