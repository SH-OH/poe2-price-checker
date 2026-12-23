using System.Net;
using System.Security.Cryptography;
using System.Text;
using Poe2PriceChecker.Core.Update;

namespace Poe2PriceChecker.Core.Tests;

public class UpdateCheckerTests
{
    private static string Release(string tag, bool draft = false, bool prerelease = false, string asset = "Poe2PriceChecker-win-x64-v1.6.0.zip", string? digest = null, long size = 3) => $$"""
        {"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},
         "html_url":"https://github.com/SH-OH/poe2-price-checker/releases/tag/{{tag}}","body":"### 바뀐 점\n- 새 기능",
         "assets":[{"name":"notes.txt","browser_download_url":"https://github.com/x/notes.txt","size":1},
                   {"name":"{{asset}}","browser_download_url":"https://github.com/SH-OH/poe2-price-checker/releases/download/{{tag}}/{{asset}}","size":{{size}}{{(digest is null ? "" : $",\"digest\":\"sha256:{digest}\"")}}}]}
        """;

    [Fact]
    public void ParsesLatestReleaseAndPicksTheZip()
    {
        var info = UpdateChecker.ParseRelease(Release("v1.6.0", digest: "ABCDEF"));
        Assert.NotNull(info);
        Assert.Equal(new Version(1, 6, 0), info.Version);
        Assert.Equal("Poe2PriceChecker-win-x64-v1.6.0.zip", info.AssetName);
        Assert.Equal("abcdef", info.Sha256);
        Assert.Contains("새 기능", info.Notes);
    }

    [Fact]
    public void IgnoresDraftsPrereleasesAndReleasesWithoutZip()
    {
        Assert.Null(UpdateChecker.ParseRelease(Release("v1.6.0", draft: true)));
        Assert.Null(UpdateChecker.ParseRelease(Release("v1.6.0", prerelease: true)));
        Assert.Null(UpdateChecker.ParseRelease(Release("v1.6.0", asset: "other.zip")));
        Assert.Null(UpdateChecker.ParseRelease(Release("latest")));
        Assert.Null(UpdateChecker.ParseRelease("not json"));
    }

    [Theory]
    [InlineData("v1.5.1", 1, 5, 1)]
    [InlineData("1.6", 1, 6, 0)]
    [InlineData("v2.0.0-beta", 2, 0, 0)]
    public void ReadsVersionTags(string tag, int major, int minor, int build)
    {
        Assert.True(UpdateChecker.TryParseVersion(tag, out var version));
        Assert.Equal(new Version(major, minor, build), version);
    }

    [Fact]
    public async Task ReportsOnlyNewerVersions()
    {
        var handler = new FakeHandler().On(HttpMethod.Get, "/releases/latest", Release("v1.6.0"));
        var checker = new UpdateChecker(new HttpClient(handler));
        Assert.NotNull(await checker.CheckAsync(new Version(1, 5, 1)));
        Assert.Null(await checker.CheckAsync(new Version(1, 6, 0)));
        Assert.Null(await checker.CheckAsync(new Version(1, 7)));
    }

    [Fact]
    public async Task NoUpdateWhenGitHubFails()
    {
        var handler = new FakeHandler().On(HttpMethod.Get, "/releases/latest", "{}", HttpStatusCode.NotFound);
        Assert.Null(await new UpdateChecker(new HttpClient(handler)).CheckAsync(new Version(1, 0, 0)));
    }

    [Fact]
    public void VerifyChecksSizeAndHash()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes("abc"));
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes("abc")));
            var good = UpdateChecker.ParseRelease(Release("v1.6.0", digest: hash, size: 3))!;
            UpdateChecker.Verify(good, path);
            Assert.Throws<InvalidDataException>(() => UpdateChecker.Verify(good with { Size = 4 }, path));
            Assert.Throws<InvalidDataException>(() => UpdateChecker.Verify(good with { Sha256 = new string('0', 64) }, path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
