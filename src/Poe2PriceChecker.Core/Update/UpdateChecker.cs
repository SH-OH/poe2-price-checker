using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Poe2PriceChecker.Core.Update;

/// <summary>GitHub 릴리즈에 올라온 새 버전.</summary>
/// <param name="Version">예: 1.6.0</param>
/// <param name="Tag">예: v1.6.0</param>
/// <param name="Notes">릴리즈 노트(마크다운).</param>
/// <param name="PageUrl">릴리즈 페이지 주소.</param>
/// <param name="AssetName">실행 파일 zip 이름.</param>
/// <param name="DownloadUrl">zip 내려받기 주소.</param>
/// <param name="Size">zip 크기(바이트).</param>
/// <param name="Sha256">GitHub이 알려 준 zip의 SHA-256(소문자 16진수). 없으면 null.</param>
public sealed record UpdateInfo(Version Version, string Tag, string Notes, string PageUrl, string AssetName, string DownloadUrl, long Size, string? Sha256);

/// <summary>
/// 공개 저장소의 최신 GitHub 릴리즈를 읽어 새 버전이 있는지 본다. 로그인 없이 GitHub REST API만 쓴다.
/// 릴리즈는 Actions가 만들고(build.yml release 작업), 실행 파일 zip 이름은 Poe2PriceChecker-win-x64-v버전.zip이다.
/// </summary>
public sealed class UpdateChecker(HttpClient http, string repository = UpdateChecker.DefaultRepository)
{
    public const string DefaultRepository = "SH-OH/poe2-price-checker";

    private const string AssetPrefix = "Poe2PriceChecker-win-x64-";

    /// <summary>현재 버전보다 새 릴리즈가 있으면 돌려주고, 없거나 읽을 수 없으면 null.</summary>
    public async Task<UpdateInfo?> CheckAsync(Version current, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var latest = ParseRelease(json);
        return latest is not null && latest.Version > Normalize(current) ? latest : null;
    }

    /// <summary>GitHub 릴리즈 JSON에서 버전과 실행 파일 zip을 읽는다. 초안·시험판이거나 zip이 없으면 null.</summary>
    public static UpdateInfo? ParseRelease(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Bool(root, "draft") || Bool(root, "prerelease")
                || Str(root, "tag_name") is not { } tag
                || !TryParseVersion(tag, out var version)
                || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                var name = Str(asset, "name");
                var url = Str(asset, "browser_download_url");
                if (name is null || url is null
                    || !name.StartsWith(AssetPrefix, StringComparison.OrdinalIgnoreCase)
                    || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    || !url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var size = asset.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetInt64(out var bytes) ? bytes : 0;
                var digest = Str(asset, "digest");
                var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                    ? digest["sha256:".Length..].ToLowerInvariant()
                    : null;
                return new UpdateInfo(version, tag, Str(root, "body") ?? string.Empty, Str(root, "html_url") ?? string.Empty, name, url, size, sha);
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"v1.6.0", "1.6.0" 같은 태그를 버전으로 읽는다.</summary>
    public static bool TryParseVersion(string tag, out Version version)
    {
        var text = tag.Trim().TrimStart('v', 'V');
        var plus = text.IndexOfAny(['+', '-']);
        if (plus >= 0)
        {
            text = text[..plus];
        }

        if (Version.TryParse(text, out var parsed))
        {
            version = Normalize(parsed);
            return true;
        }

        version = new Version(0, 0, 0);
        return false;
    }

    /// <summary>
    /// zip을 내려받아 path에 저장한다. 크기와(GitHub이 알려 줬다면) SHA-256이 맞지 않으면 파일을 지우고 예외를 던진다.
    /// </summary>
    public async Task DownloadAsync(UpdateInfo update, string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? update.Size;
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = File.Create(path))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    done += read;
                    if (total > 0)
                    {
                        progress?.Report((double)done / total);
                    }
                }
            }

            Verify(update, path);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    /// <summary>내려받은 파일의 크기와 SHA-256을 확인한다.</summary>
    public static void Verify(UpdateInfo update, string path)
    {
        var length = new FileInfo(path).Length;
        if (update.Size > 0 && length != update.Size)
        {
            throw new InvalidDataException($"내려받은 파일 크기가 맞지 않습니다({length} / {update.Size}바이트).");
        }

        if (update.Sha256 is { } expected)
        {
            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (actual != expected)
            {
                throw new InvalidDataException("내려받은 파일이 GitHub에 올라간 파일과 다릅니다(SHA-256 불일치).");
            }
        }
    }

    private static Version Normalize(Version version) =>
        new(version.Major, Math.Max(version.Minor, 0), Math.Max(version.Build, 0));

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
