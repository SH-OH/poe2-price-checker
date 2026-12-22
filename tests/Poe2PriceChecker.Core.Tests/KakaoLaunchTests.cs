using Poe2PriceChecker.Core.Launch;

namespace Poe2PriceChecker.Core.Tests;

public sealed class KakaoLaunchTests
{
    [Theory]
    [InlineData("https://pathofexile2.kakaogames.com/main", KakaoPage.Home)]
    [InlineData("https://pathofexile2.kakaogames.com/main#autoStart", KakaoPage.Home)]
    [InlineData("https://member.kakaogames.com/login?continue=x", KakaoPage.Login)]
    [InlineData("https://accounts.kakao.com/login/?continue=y", KakaoPage.Login)]
    [InlineData("https://pathofexile2.kakaogames.com/login", KakaoPage.Login)]
    [InlineData("https://member.kakaogames.com/login?code=abc", KakaoPage.Launcher)]
    [InlineData("https://kauth.kakao.com/oauth/authorize?client_id=1", KakaoPage.Launcher)]
    [InlineData("https://security-center.kakaogames.com/device", KakaoPage.Security)]
    [InlineData("https://pubsvc.kakaogames.com/launcher", KakaoPage.Launcher)]
    [InlineData("https://pathofexile.kakaogames.com/inspection", KakaoPage.Inspection)]
    [InlineData("https://service.kakaogames.com/inspection?game=all", KakaoPage.Inspection)]
    [InlineData("https://web-data-cdn.kakaogames.com/tube/live/agreement/1", KakaoPage.Other)]
    public void ClassifiesKakaoPages(string url, KakaoPage expected) =>
        Assert.Equal(expected, KakaoLaunchPages.Classify(new Uri(url)));

    [Theory]
    [InlineData("KakaogamesStarter://launch?x=1", true)]
    [InlineData("daumgamestarter://run", true)]
    [InlineData("mailto:a@b.c", false)]
    [InlineData("ms-settings:", false)]
    [InlineData("nocolon", false)]
    public void OnlyStarterSchemesLeaveTheBrowser(string uri, bool expected) =>
        Assert.Equal(expected, KakaoLaunchPages.IsStarterUri(uri));

    [Theory]
    [InlineData("PathOfExile_KG", true)]
    [InlineData("PathOfExile_x64_KG", true)]
    [InlineData("PathOfExileSteam", true)]
    [InlineData("explorer", false)]
    public void RecognizesGameProcesses(string name, bool expected) =>
        Assert.Equal(expected, KakaoLaunchPages.IsGameProcess(name));

    [Theory]
    [InlineData("KakaogamesStarter", true)]
    [InlineData("DaumGameStarter", true)]
    [InlineData("PathOfExile_KG", false)]
    [InlineData("SteamStarter", false)]
    public void RecognizesStarterProcesses(string name, bool expected) =>
        Assert.Equal(expected, Core.Launch.KakaoLaunchPages.IsStarterProcess(name));

    [Fact]
    public void DescribesStarterUriWithoutValues()
    {
        var text = Core.Launch.KakaoLaunchPages.DescribeStarterUri("kakaogamesstarter://launch?game=poe2&token=SECRET123");

        Assert.Equal("kakaogamesstarter:// 52자, 항목 game(4자), token(9자)", text);
        Assert.DoesNotContain("SECRET", text);
    }

    [Fact]
    public void AutoLoginScriptOnlyPressesButtons()
    {
        var script = Core.Launch.KakaoLaunchPages.AutoLoginScript;

        Assert.Contains("로그인 하시겠습니까", script);
        Assert.Contains(".list_easy li:first-child", script);
        Assert.Contains("/completed.html", script);
        Assert.Contains(".btn-start-game", script);
        Assert.DoesNotContain("password", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".value", script, StringComparison.Ordinal);
    }

    [Fact]
    public void SecurityScriptStopsAtUserInput()
    {
        var script = Core.Launch.KakaoLaunchPages.SecurityScript;

        Assert.Contains("PC정보수집안내_확인_버튼", script);
        Assert.True(script.IndexOf("'user'", StringComparison.Ordinal) < script.IndexOf("click()", StringComparison.Ordinal));
        Assert.DoesNotContain(".value", Core.Launch.KakaoLaunchPages.ButtonsScript, StringComparison.Ordinal);
    }

    [Fact]
    public void StarterUriAcceptsAllKnownSchemes()
    {
        Assert.True(KakaoLaunchPages.IsStarterUri("KakaogamesStarter://run"));
        Assert.True(KakaoLaunchPages.IsStarterUri("kakaogamestarter://run"));
        Assert.True(KakaoLaunchPages.IsStarterUri("daumgamestarter://run"));
        Assert.False(KakaoLaunchPages.IsStarterUri("https://pubsvc.kakaogames.com/"));
    }

    [Fact]
    public void ConsoleEventHidesTokensAndQueries()
    {
        var json = """{"entry":{"level":"error","source":"other","text":"Not allowed to launch 'kakaogamesstarter://x?token=abc' because a user gesture is required. id ABCDEFGHIJKLMNOPQRSTUVWXYZ0123"}}""";
        var line = KakaoLaunchPages.DescribeConsoleEvent(json, "entry");
        Assert.NotNull(line);
        Assert.StartsWith("error: Not allowed to launch", line);
        Assert.DoesNotContain("token=abc", line);
        Assert.DoesNotContain("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123", line);
        Assert.Contains("user gesture", line);
    }

    [Fact]
    public void ConsoleEventSkipsInfoEntriesAndReadsConsoleAndExceptions()
    {
        Assert.Null(KakaoLaunchPages.DescribeConsoleEvent("""{"entry":{"level":"info","text":"hi"}}""", "entry"));
        Assert.Equal("log: start 2", KakaoLaunchPages.DescribeConsoleEvent("""{"type":"log","args":[{"type":"string","value":"start"},{"type":"number","value":2}]}""", "console"));
        Assert.Equal("exception: TypeError: x is undefined", KakaoLaunchPages.DescribeConsoleEvent("""{"exceptionDetails":{"text":"Uncaught","exception":{"description":"TypeError: x is undefined"}}}""", "exception"));
        Assert.Null(KakaoLaunchPages.DescribeConsoleEvent("not json", "entry"));
    }

    [Fact]
    public void StartSignalBuildsTheSameStarterUriAsTheHomePage()
    {
        var json = """{"kind":"kg-start","gameCode":"poe2","envType":"Live","launcher":"PathOfExile_KG.exe","token":"ab+c/d=","mid":"123","aid":"a b"}""";
        var signal = KakaoLaunchPages.ParseStartSignal(json);
        Assert.NotNull(signal);
        Assert.Equal("KakaogamesStarter://poe2%7CLive%7CPathOfExile_KG.exe%7Cab+c/d=%7C123%7Ca%20b", KakaoLaunchPages.BuildStarterUri(signal));
        Assert.True(KakaoLaunchPages.IsStarterUri(KakaoLaunchPages.BuildStarterUri(signal)));
        Assert.DoesNotContain("ab+c", KakaoLaunchPages.DescribeStartSignal(signal));
    }

    [Fact]
    public void StartSignalIgnoresOtherMessages()
    {
        Assert.Null(KakaoLaunchPages.ParseStartSignal("""{"kind":"other"}"""));
        Assert.Null(KakaoLaunchPages.ParseStartSignal("""{"kind":"kg-start","gameCode":"poe2","token":""}"""));
        Assert.Null(KakaoLaunchPages.ParseStartSignal("\"kg-start\""));
        Assert.Null(KakaoLaunchPages.ParseStartSignal("oops"));
    }

    [Fact]
    public void EncodeUriMatchesJavaScript()
    {
        Assert.Equal("a%7Cb%20%ED%95%9C;,/?:@&=+$-_.!~*'()#", KakaoLaunchPages.EncodeUri("a|b 한;,/?:@&=+$-_.!~*'()#"));
        Assert.True(KakaoLaunchPages.IsNoisyConsoleLine("warning: Tracking Prevention blocked access to storage for <URL>."));
        Assert.False(KakaoLaunchPages.IsNoisyConsoleLine("error: Not allowed to launch"));
    }
}
