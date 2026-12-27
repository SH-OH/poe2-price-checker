using System.Text;

namespace Poe2PriceChecker.Core.Valuables;

/// <summary>
/// 비싼 아이템 목록을 읽는다. 빌드 목록처럼 저장소의 data/valuable-items.json을 받아 두고 쓰며, 받지 못하면 저장해 둔 목록이나
/// 프로그램에 들어 있는 목록을 쓴다. 그래서 패치로 비싼 아이템이 바뀌어도 프로그램을 새로 받지 않아도 된다.
/// </summary>
public sealed class ValuableCatalogClient : IDisposable
{
    public const string SourceUrl = "https://raw.githubusercontent.com/SH-OH/poe2-price-checker/main/data/valuable-items.json";

    public static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(1);

    private readonly HttpClient http;
    private readonly string file;
    private readonly TimeProvider clock;
    private readonly Action<string> log;
    private DateTimeOffset lastDownload = DateTimeOffset.MinValue;

    public ValuableCatalogClient(string userAgent, string cacheRoot, HttpMessageHandler? handler = null, TimeProvider? clock = null, Action<string>? log = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.log = log ?? (_ => { });
        file = Path.Combine(cacheRoot, "valuable-items.json");
        http = new HttpClient(handler ?? new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 500_000,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        Current = Bundled();
        if (LoadSaved() is { } saved && saved.Revision > Current.Revision)
        {
            Current = saved;
        }
    }

    /// <summary>지금 쓰는 목록.</summary>
    public ValuableCatalog Current { get; private set; }

    /// <summary>프로그램에 들어 있는 목록.</summary>
    public static ValuableCatalog Bundled()
    {
        using var stream = typeof(ValuableCatalogClient).Assembly.GetManifestResourceStream("Poe2PriceChecker.valuable-items.json")
            ?? throw new InvalidOperationException("프로그램에 비싼 아이템 목록이 없습니다.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return ValuableCatalog.Parse(reader.ReadToEnd());
    }

    /// <summary>새 목록이 있으면 받는다. 받지 못하면 쓰던 목록을 그대로 쓴다.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (clock.GetUtcNow() - lastDownload < RefreshAfter)
        {
            return;
        }

        try
        {
            var json = await http.GetStringAsync(SourceUrl, cancellationToken);
            var downloaded = ValuableCatalog.Parse(json);
            lastDownload = clock.GetUtcNow();
            if (downloaded.Revision > Current.Revision)
            {
                Current = downloaded;
                Save(json);
            }

            log($"[비싼 아이템] 목록 확인: {Current.Revision}판, 조사한 날 {Current.CheckedOn:yyyy-MM-dd}");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            log($"[비싼 아이템] 새 목록을 받지 못해 {Current.Revision}판을 그대로 씁니다: {ex.Message}");
        }
    }

    private ValuableCatalog? LoadSaved()
    {
        try
        {
            return File.Exists(file) ? ValuableCatalog.Parse(File.ReadAllText(file)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log($"[비싼 아이템] 저장된 목록을 읽지 못함: {ex.Message}");
            return null;
        }
    }

    private void Save(string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[비싼 아이템] 목록을 저장하지 못함: {ex.Message}");
        }
    }

    public void Dispose() => http.Dispose();
}
