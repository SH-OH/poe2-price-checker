namespace Poe2PriceChecker.Core.Trade;

/// <summary>
/// 거래소 기준 데이터(옵션, 아이템, 화폐 목록)를 받아 디스크에 저장해 두고 다시 쓴다.
/// 하루가 지나면 새로 받고, 받기에 실패하면 저장해 둔 것을 쓴다.
/// </summary>
public sealed class TradeDataStore(TradeApiClient api, string cacheRoot, TimeProvider? clock = null)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);
    private static readonly string[] Kinds = ["stats", "items", "static"];

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim gate = new(1, 1);
    private TradeCatalog? catalog;

    private string Directory => Path.Combine(cacheRoot, api.Server.Server.ToString().ToLowerInvariant());

    public async Task<TradeCatalog> GetCatalogAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (catalog is not null && !forceRefresh)
            {
                return catalog;
            }

            System.IO.Directory.CreateDirectory(Directory);
            var texts = new Dictionary<string, string>();
            foreach (var kind in Kinds)
            {
                texts[kind] = await LoadAsync(kind, forceRefresh, cancellationToken);
            }

            catalog = TradeCatalog.Load(texts["stats"], texts["items"], texts["static"]);
            return catalog;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string> LoadAsync(string kind, bool forceRefresh, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Directory, $"{kind}.json");
        var exists = File.Exists(path);
        var fresh = exists && clock.GetUtcNow() - File.GetLastWriteTimeUtc(path) < MaxAge;
        if (fresh && !forceRefresh)
        {
            return await File.ReadAllTextAsync(path, cancellationToken);
        }

        try
        {
            var json = await api.GetDataJsonAsync(kind, cancellationToken);
            await File.WriteAllTextAsync(path, json, cancellationToken);
            return json;
        }
        catch (TradeApiException) when (exists)
        {
            return await File.ReadAllTextAsync(path, cancellationToken);
        }
    }
}
