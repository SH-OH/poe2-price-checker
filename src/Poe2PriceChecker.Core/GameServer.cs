using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace Poe2PriceChecker.Core;

/// <summary>시세를 조회할 게임 서버.</summary>
public enum GameServer
{
    /// <summary>카카오게임즈 서버 (한국어 클라이언트, poe.kakaogames.com).</summary>
    Kakao,

    /// <summary>GGG 해외 서버 (영어 클라이언트, www.pathofexile.com).</summary>
    International,
}

/// <summary>게임 클라이언트 언어. 아이템을 복사했을 때 나오는 텍스트의 언어다.</summary>
public enum GameLanguage
{
    Korean,
    English,
}

/// <summary>서버별 거래소 주소와 언어.</summary>
public sealed record ServerInfo(GameServer Server, string Host, GameLanguage Language, string MarketName)
{
    public static ServerInfo Kakao { get; } =
        new(GameServer.Kakao, "poe.kakaogames.com", GameLanguage.Korean, "카카오 거래소");

    public static ServerInfo International { get; } =
        new(GameServer.International, "www.pathofexile.com", GameLanguage.English, "해외 거래소");

    public static ServerInfo For(GameServer server) => server == GameServer.Kakao ? Kakao : International;

    /// <summary>
    /// 거래소 검색 창 제목 아래에 적는 말. 카카오 거래소에도 해외 판매자의 매물이 함께 나오는 것은 직접 확인했다(2026-12-26).
    /// 해외 거래소는 확인하지 못해 적지 않는다.
    /// </summary>
    public string MarketText => $"{MarketName}에서 검색" + (Server == GameServer.Kakao ? " · 한국·해외 매물 모두 표시" : string.Empty);

    /// <summary>거래소 API 기본 주소. 예: https://poe.kakaogames.com/api/trade2/</summary>
    public Uri ApiBase => new($"https://{Host}/api/trade2/");

    /// <summary>
    /// poe.ninja 시세가 이 서버의 값인지. 카카오 서버에서는 거래소에 묻기 전의 참고 시세로만 보여 주고,
    /// 거래소에서 찾은 매물로 예상 시세를 낼 때는 섞지 않는다.
    /// </summary>
    public bool HasPoeNinja => Server == GameServer.International;

    /// <summary>윈도우가 브라우저로 넘겨 주는 주소의 길이 한도(2083자)보다 조금 짧게 잡은 값.</summary>
    internal const int MaxPageLength = 2000;

    /// <summary>
    /// 아이템 거래소 페이지. 검색 요청 본문을 주소에 그대로 담아(?q=) 페이지가 열리면서 같은 조건과 정렬로 바로 찾게 한다.
    /// 조건이 많아 주소가 너무 길면 거래소의 검색 번호로 연다. 번호는 조건을 압축한 것이라 정렬은 담기지 않는다.
    /// </summary>
    public Uri SearchPage(string league, JsonObject search)
    {
        var page = $"https://{Host}/trade2/search/poe2/{Uri.EscapeDataString(league)}";
        var direct = new Uri($"{page}?q={Uri.EscapeDataString(search.ToJsonString()).Replace("%3A", ":").Replace("%2C", ",")}");
        return direct.AbsoluteUri.Length <= MaxPageLength ? direct : new Uri($"{page}/{SearchId(search["query"]!)}");
    }

    /// <summary>거래소가 검색마다 붙이는 번호. 조건(query)을 gzip으로 압축해 base64url로 적은 것이다(2026-12-28 확인).</summary>
    private static string SearchId(JsonNode query)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize))
        {
            gzip.Write(Encoding.UTF8.GetBytes(query.ToJsonString()));
        }

        return Convert.ToBase64String(packed.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public Uri ExchangePage(string league, string queryId) =>
        new($"https://{Host}/trade2/exchange/poe2/{Uri.EscapeDataString(league)}/{queryId}");
}
