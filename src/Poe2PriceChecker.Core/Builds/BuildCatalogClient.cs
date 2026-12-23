using System.Text;

namespace Poe2PriceChecker.Core.Builds;

/// <summary>
/// 빌드 목록을 읽는다. 저장소의 data/builds.json을 받아 두고 쓰며, 받지 못하면 저장해 둔 목록이나
/// 프로그램에 들어 있는 목록을 쓴다. 그래서 새 패치 뒤에 프로그램을 새로 받지 않아도 목록이 바뀐다.
/// </summary>
public sealed class BuildCatalogClient : IDisposable
{
    public const string SourceUrl = "https://raw.githubusercontent.com/SH-OH/poe2-price-checker/main/data/builds.json";

    /// <summary>창을 다시 열어도 이 시간 안에는 다시 받지 않는다.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(1);

    private readonly HttpClient http;
    private readonly string file;
    private readonly TimeProvider clock;
    private readonly Action<string> log;
    private DateTimeOffset lastDownload = DateTimeOffset.MinValue;

    public BuildCatalogClient(string userAgent, string cacheRoot, HttpMessageHandler? handler = null, TimeProvider? clock = null, Action<string>? log = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.log = log ?? (_ => { });
        file = FileIn(cacheRoot);
        http = new HttpClient(handler ?? new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 2_000_000,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        Current = Newest(Bundled(), LoadSaved(file, this.log));
    }

    /// <summary>지금 쓰는 목록.</summary>
    public BuildCatalog Current { get; private set; }

    /// <summary>프로그램에 들어 있는 목록.</summary>
    public static BuildCatalog Bundled() => BuildCatalog.Parse(BundledJson());

    /// <summary>
    /// 프로그램에 든 가이드를 이 컴퓨터에 남긴다. 공개 릴리즈에는 가이드가 없어서, 그것으로 업데이트한 뒤에도 보려면 필요하다.
    /// 저장된 목록이 더 새것이면 그대로 둔다.
    /// </summary>
    public static void KeepBundled(string cacheRoot, Action<string>? log = null) => Keep(BundledJson(), cacheRoot, log ?? (_ => { }));

    internal static void Keep(string json, string cacheRoot, Action<string> log)
    {
        var bundled = BuildCatalog.Parse(json);
        var file = FileIn(cacheRoot);
        if (bundled.Builds.Count == 0 || LoadSaved(file, log)?.Revision > bundled.Revision)
        {
            return;
        }

        Save(file, json, log);
    }

    private static string FileIn(string cacheRoot) => Path.Combine(cacheRoot, "builds.json");

    private static string BundledJson()
    {
        using var stream = typeof(BuildCatalogClient).Assembly.GetManifestResourceStream("Poe2PriceChecker.builds.json")
            ?? throw new InvalidOperationException("프로그램에 빌드 목록이 없습니다.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>새 목록을 받는다. 확인했으면 true, 받지 못했으면 false이고 쓰던 목록을 그대로 쓴다.</summary>
    public async Task<bool> RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!force && clock.GetUtcNow() - lastDownload < RefreshAfter)
        {
            return true;
        }

        try
        {
            var json = await http.GetStringAsync(SourceUrl, cancellationToken);
            var downloaded = BuildCatalog.Parse(json);
            lastDownload = clock.GetUtcNow();
            if (downloaded.Revision > Current.Revision)
            {
                Current = downloaded;
                Save(file, json, log);
            }

            log($"[빌드] 목록 확인: {Current.Revision}판, 패치 {Current.Patch.Version}, 확인한 날 {Current.CheckedOn:yyyy-MM-dd}");
            return true;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // 올려 둔 목록이 없으면 프로그램에 들어 있는 목록이 최신이다. 실패로 알리지 않는다.
            lastDownload = clock.GetUtcNow();
            log($"[빌드] 인터넷에 올라온 목록이 없어 프로그램에 든 {Current.Revision}판을 씁니다.");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            log($"[빌드] 새 목록을 받지 못해 {Current.Revision}판을 그대로 씁니다: {ex.Message}");
            return false;
        }
    }

    private static BuildCatalog Newest(BuildCatalog bundled, BuildCatalog? saved) =>
        saved is not null && saved.Revision > bundled.Revision ? saved : bundled;

    private static BuildCatalog? LoadSaved(string file, Action<string> log)
    {
        try
        {
            return File.Exists(file) ? BuildCatalog.Parse(File.ReadAllText(file)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log($"[빌드] 저장된 목록을 읽지 못함: {ex.Message}");
            return null;
        }
    }

    private static void Save(string file, string json, Action<string> log)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"[빌드] 목록을 저장하지 못함: {ex.Message}");
        }
    }

    public void Dispose() => http.Dispose();
}
