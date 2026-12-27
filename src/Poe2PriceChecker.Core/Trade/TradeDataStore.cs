using System.Text.Json;

namespace Poe2PriceChecker.Core.Trade;

/// <summary>
/// 거래소 기준 데이터(옵션, 아이템, 화폐 목록)를 받아 디스크에 저장해 두고 다시 쓴다.
/// 하루가 지났으면 저장해 둔 것을 바로 쓰면서 뒤에서 새로 받는다. 받기에 실패하면 쓰던 것을 그대로 쓴다.
/// </summary>
public sealed class TradeDataStore(TradeApiClient api, string cacheRoot, TimeProvider? clock = null, Action<string>? log = null)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);
    private static readonly string[] Kinds = ["stats", "items", "static"];

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Action<string> log = log ?? (_ => { });
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile TradeCatalog? catalog;

    private string Directory => Path.Combine(cacheRoot, api.Server.Server.ToString().ToLowerInvariant());

    /// <summary>뒤에서 새로 받는 일. 오래된 데이터로 시작했을 때만 있고, 실패해도 예외를 던지지 않는다.</summary>
    public Task? Refreshing { get; private set; }

    public async Task<TradeCatalog> GetCatalogAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (catalog is { } ready && !forceRefresh)
        {
            return ready;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (catalog is { } loaded && !forceRefresh)
            {
                return loaded;
            }

            if (!forceRefresh && await LoadSavedAsync(cancellationToken) is { } saved)
            {
                catalog = saved;
                if (Kinds.Any(kind => clock.GetUtcNow() - File.GetLastWriteTimeUtc(PathOf(kind)) >= MaxAge))
                {
                    Refreshing = RefreshBehindAsync();
                }

                return saved;
            }

            try
            {
                return catalog = await DownloadAsync(cancellationToken);
            }
            catch (TradeApiException)
            {
                if ((catalog ?? await LoadSavedAsync(cancellationToken)) is { } known)
                {
                    return catalog = known;
                }

                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private string PathOf(string kind) => Path.Combine(Directory, $"{kind}.json");

    /// <summary>저장해 둔 데이터. 빠졌거나 깨진 파일이 있으면 null이고, 그때는 새로 받아야 한다.</summary>
    private async Task<TradeCatalog?> LoadSavedAsync(CancellationToken cancellationToken)
    {
        if (!Kinds.All(kind => File.Exists(PathOf(kind))))
        {
            return null;
        }

        try
        {
            var texts = await Task.WhenAll(Kinds.Select(kind => File.ReadAllTextAsync(PathOf(kind), cancellationToken)));
            return await ParseAsync(texts);
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log($"[거래소 데이터] 저장된 파일을 읽지 못해 새로 받습니다: {ex.Message}");
            return null;
        }
    }

    /// <summary>세 가지를 모두 받아 읽을 수 있는지 확인한 뒤에 저장한다. 중간에 실패하면 저장해 둔 것은 그대로다.</summary>
    private async Task<TradeCatalog> DownloadAsync(CancellationToken cancellationToken)
    {
        var texts = new string[Kinds.Length];
        for (var i = 0; i < Kinds.Length; i++)
        {
            texts[i] = await api.GetDataJsonAsync(Kinds[i], cancellationToken);
        }

        var downloaded = await ParseAsync(texts);
        System.IO.Directory.CreateDirectory(Directory);
        for (var i = 0; i < Kinds.Length; i++)
        {
            await File.WriteAllTextAsync(PathOf(Kinds[i]), texts[i], cancellationToken);
        }

        return downloaded;
    }

    private async Task RefreshBehindAsync()
    {
        try
        {
            catalog = await DownloadAsync(CancellationToken.None);
            log("[거래소 데이터] 하루가 지나 새로 받음");
        }
        catch (Exception ex)
        {
            // 설정을 바꿔 연결이 닫힌 경우도 여기로 온다. 쓰던 데이터를 그대로 쓰고, 다음에 켤 때 다시 받는다.
            log($"[거래소 데이터] 새로 받지 못해 저장된 것을 씁니다: {ex.Message}");
        }
    }

    /// <summary>파일이 커서(1.9MB) 화면이 멈추지 않게 다른 스레드에서 읽는다.</summary>
    private static Task<TradeCatalog> ParseAsync(string[] texts) => Task.Run(() => TradeCatalog.Load(texts[0], texts[1], texts[2]));
}
