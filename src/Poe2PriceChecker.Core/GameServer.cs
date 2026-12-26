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
public sealed record ServerInfo(GameServer Server, string Host, GameLanguage Language, string DisplayName)
{
    public static ServerInfo Kakao { get; } =
        new(GameServer.Kakao, "poe.kakaogames.com", GameLanguage.Korean, "카카오 서버 (poe.kakaogames.com)");

    public static ServerInfo International { get; } =
        new(GameServer.International, "www.pathofexile.com", GameLanguage.English, "해외 서버 (pathofexile.com)");

    public static ServerInfo For(GameServer server) => server == GameServer.Kakao ? Kakao : International;

    /// <summary>거래소 API 기본 주소. 예: https://poe.kakaogames.com/api/trade2/</summary>
    public Uri ApiBase => new($"https://{Host}/api/trade2/");

    /// <summary>
    /// poe.ninja 시세가 이 서버의 값인지. 카카오 서버에서는 거래소에 묻기 전의 참고 시세로만 보여 주고,
    /// 거래소에서 찾은 매물로 예상 시세를 낼 때는 섞지 않는다.
    /// </summary>
    public bool HasPoeNinja => Server == GameServer.International;

    public Uri SearchPage(string league, string queryId) =>
        new($"https://{Host}/trade2/search/poe2/{Uri.EscapeDataString(league)}/{queryId}");

    public Uri ExchangePage(string league, string queryId) =>
        new($"https://{Host}/trade2/exchange/poe2/{Uri.EscapeDataString(league)}/{queryId}");
}
