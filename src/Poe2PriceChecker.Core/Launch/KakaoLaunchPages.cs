namespace Poe2PriceChecker.Core.Launch;

/// <summary>게임 실행 창에 지금 떠 있는 카카오게임즈 페이지의 종류.</summary>
public enum KakaoPage
{
    /// <summary>POE2 공식 홈페이지. GAME START를 누르는 곳.</summary>
    Home,

    /// <summary>카카오게임즈·카카오 로그인 화면. 사용자가 직접 로그인해야 한다.</summary>
    Login,

    /// <summary>카카오게임즈 보안 센터(지정 PC, 추가 인증, 스타터 설치 안내). 사용자에게 보여 준다.</summary>
    Security,

    /// <summary>점검 안내.</summary>
    Inspection,

    /// <summary>게임 실행을 준비하는 카카오게임즈 서비스 페이지. 사용자가 할 일은 없다.</summary>
    Launcher,

    /// <summary>그 밖의 페이지 (약관 동의 등). 사용자에게 보여 준다.</summary>
    Other,
}

/// <summary>
/// 카카오 POE2 게임 실행에 쓰는 주소와 규칙.
/// 공식 홈페이지의 GAME START(<c>.btn_start</c>)는 <c>window.kgPoe.launch('poe2')</c>를 부르고, 로그인이 되어 있으면
/// 카카오게임즈 스타터(<c>KakaogamesStarter:</c> 또는 예전 <c>daumgamestarter:</c> 주소)를 열어 게임을 켠다.
/// 2026-11 기준 홈페이지 구조를 바탕으로 했다(공개 런처 POE2-unofficial-launcher의 조사 기록 참고).
/// </summary>
public static class KakaoLaunchPages
{
    /// <summary>POE2 카카오게임즈 공식 홈페이지.</summary>
    public const string HomeUrl = "https://pathofexile2.kakaogames.com/main";

    /// <summary>해외 서버 공식 홈페이지 (Steam이 없을 때 연다).</summary>
    public const string InternationalHomeUrl = "https://pathofexile2.com/";

    /// <summary>Steam의 Path of Exile 2 실행 주소.</summary>
    public const string SteamRunUrl = "steam://rungameid/2694490";

    /// <summary>게임을 켜는 카카오게임즈 스타터 주소 형식. 이 주소만 프로그램 밖으로 넘긴다.</summary>
    // kakaogamestarter(s 없음)는 공개 런처의 진단 기록에 나오는 이름이라 함께 받는다.
    public static readonly string[] StarterSchemes = ["kakaogamesstarter", "kakaogamestarter", "daumgamestarter"];

    /// <summary>
    /// GAME START를 누르는 스크립트. 첫 방문 안내창이 떠 있으면 닫고, 사이트의 실행 함수를 부르거나 버튼을 누른다.
    /// 돌려주는 값: "launch"(실행 함수 호출), "click"(버튼 누름), "none"(아직 못 찾음).
    /// </summary>
    public const string StartScript = """
        (function () {
          try {
            var close = document.querySelector('#layerIntro.on .btn_close');
            if (close) { close.click(); }
          } catch (e) { }
          if (window.kgPoe && typeof window.kgPoe.launch === 'function') {
            window.kgPoe.launch('poe2');
            return 'launch';
          }
          var start = document.querySelector('.btn_start');
          if (start) { start.click(); return 'click'; }
          return 'none';
        })();
        """;

    /// <summary>
    /// 이미 로그인되어 있을 때 사용자가 누르던 버튼을 대신 누르는 스크립트. 아이디나 비밀번호는 다루지 않는다.
    /// - 게임 시작 창의 "로그인 하시겠습니까?" 확인 → "confirm"
    /// - 카카오게임즈 회원 로그인의 "카카오 로그인" 버튼 → "kakao-login"
    /// - 카카오 간편 로그인의 저장된 첫 계정 → "account"
    /// - 보안 확인 뒤 완료 화면(securitycenter/completed.html)의 게임 시작 버튼 → "game-start"
    /// 누를 것이 아직 안 보이면 "wait", 이 페이지에서 누를 것이 없으면 "none".
    /// 페이지 구조(선택자, 문구)는 공개 런처 POE2-unofficial-launcher의 조사 기록에서 확인한 사실을 바탕으로 새로 작성했다.
    /// </summary>
    public const string AutoLoginScript = """
        (function () {
          var host = location.hostname, path = location.pathname;
          function press(el) { if (!el) { return false; } el.click(); return true; }
          if (host === 'pubsvc.kakaogames.com' && path.indexOf('/completed.html') >= 0) {
            var starts = ['.btn-start-game', 'span.btn_g', '.popup__link--confirm'];
            for (var s = 0; s < starts.length; s++) {
              if (press(document.querySelector(starts[s]))) { return 'game-start'; }
            }
            return 'wait';
          }
          if (host === 'pubsvc.kakaogames.com') {
            var text = document.body ? document.body.innerText : '';
            if (text.indexOf('로그인이 필요한 서비스') >= 0 || text.indexOf('로그인 하시겠습니까') >= 0) {
              return press(document.querySelector('.popup__link--confirm')) ? 'confirm' : 'wait';
            }
            // 게임 시작 창은 확인 창이 늦게 그려질 수 있다. 로그인되어 있으면 곧 다른 페이지로 넘어간다.
            return path.indexOf('/gamestart/') >= 0 ? 'wait' : 'none';
          }
          if (host === 'member.kakaogames.com' && path.indexOf('/login') >= 0) {
            var button = document.querySelector('button.btn-common.btn-type--icon.btn-type__emph3');
            if (!button) {
              var all = document.querySelectorAll('button');
              for (var i = 0; i < all.length; i++) {
                var label = (all[i].textContent || '').replace(/\s+/g, ' ');
                if (label.indexOf('카카오 로그인') >= 0 || all[i].querySelector('.icon-kakaocapri')) { button = all[i]; break; }
              }
            }
            return press(button) ? 'kakao-login' : 'wait';
          }
          if (host === 'accounts.kakao.com' && path.indexOf('/login/simple') >= 0) {
            return press(document.querySelector(".list_easy li:first-child a[role='button']")) ? 'account' : 'wait';
          }
          return 'none';
        })();
        """;

    /// <summary>
    /// 카카오게임즈 보안 센터에서 사용자가 누르던 확인 버튼을 대신 누르는 스크립트.
    /// "PC 정보 수집 안내"의 확인 버튼 → "pc-info", 그 밖의 확인 창 → "confirm".
    /// 인증번호 입력이나 본인 확인처럼 직접 해야 하는 입력 칸이 보이면 "user"(누르지 않는다), 아직 없으면 "wait".
    /// </summary>
    public const string SecurityScript = """
        (function () {
          function visible(el) { return !!el && el.offsetParent !== null; }
          var inputs = document.querySelectorAll('input[type="text"], input[type="tel"], input[type="number"], input[type="password"]');
          for (var i = 0; i < inputs.length; i++) { if (visible(inputs[i])) { return 'user'; } }
          var pcInfo = document.querySelector('[ganame="PC정보수집안내_확인_버튼"]') || document.querySelector('.btn-confirm');
          if (visible(pcInfo)) { pcInfo.click(); return 'pc-info'; }
          var confirm = document.querySelector('.popup__link--confirm');
          if (visible(confirm)) { confirm.click(); return 'confirm'; }
          return 'wait';
        })();
        """;

    /// <summary>기록용: 화면에 보이는 버튼 글자만 모은다(입력값이나 본문은 읽지 않는다).</summary>
    public const string ButtonsScript = """
        (function () {
          var names = [];
          var all = document.querySelectorAll('button, a[role="button"], .btn-confirm, .popup__link--confirm');
          for (var i = 0; i < all.length && names.length < 12; i++) {
            if (all[i].offsetParent === null) { continue; }
            var label = (all[i].textContent || '').replace(/\s+/g, ' ').trim();
            if (label) { names.push(label.substring(0, 20)); }
          }
          return names.join(' | ');
        })();
        """;

    public static KakaoPage Classify(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath.TrimEnd('/').ToLowerInvariant();

        if ((host == "pathofexile.kakaogames.com" && path == "/inspection")
            || (host == "service.kakaogames.com" && path == "/inspection"))
        {
            return KakaoPage.Inspection;
        }

        // 로그인 화면. 카카오게임즈 회원 사이트의 /login 은 code가 붙으면 로그인 뒤 자동으로 넘어가는 중간 단계다.
        var hasCode = uri.Query.Contains("code=", StringComparison.OrdinalIgnoreCase);
        if (host == "accounts.kakao.com"
            || (host.EndsWith(".kakaogames.com", StringComparison.Ordinal) && path.Contains("/login", StringComparison.Ordinal) && !hasCode))
        {
            return KakaoPage.Login;
        }

        // 로그인되어 있으면 저절로 넘어가는 중간 단계 (카카오 인증, 회원 사이트의 다른 화면).
        if (host is "kauth.kakao.com" or "member.kakaogames.com")
        {
            return KakaoPage.Launcher;
        }

        if (host == "security-center.kakaogames.com")
        {
            return KakaoPage.Security;
        }

        if (host == "pubsvc.kakaogames.com")
        {
            return KakaoPage.Launcher;
        }

        if (host == "pathofexile2.kakaogames.com")
        {
            return KakaoPage.Home;
        }

        return KakaoPage.Other;
    }

    /// <summary>카카오게임즈 스타터를 여는 주소인지.</summary>
    public static bool IsStarterUri(string uri)
    {
        var colon = uri.IndexOf(':');
        return colon > 0 && StarterSchemes.Contains(uri[..colon].ToLowerInvariant());
    }

    /// <summary>
    /// 기록용으로 스타터 주소의 모양만 적는다. 로그인 값이 들어 있으므로 값은 적지 않고 이름과 길이만 남긴다.
    /// 예: "kakaogamesstarter:// 433자, 항목 gameCode, token(120자)".
    /// </summary>
    public static string DescribeStarterUri(string uri)
    {
        var colon = uri.IndexOf(':');
        var scheme = colon > 0 ? uri[..colon] : "?";
        var rest = colon > 0 ? uri[(colon + 1)..] : uri;
        var question = rest.IndexOf('?');
        var query = question >= 0 ? rest[(question + 1)..] : string.Empty;
        var parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Select(pair => pair.Length == 2 ? $"{pair[0]}({pair[1].Length}자)" : pair[0]);
        var slashes = rest.StartsWith("//", StringComparison.Ordinal) ? "//" : string.Empty;
        return $"{scheme}:{slashes} {uri.Length}자, 항목 {(query.Length == 0 ? "없음" : string.Join(", ", parts))}";
    }

    /// <summary>
    /// 게임 시작 창(pubsvc.kakaogames.com/gamestart)에 미리 심는 스크립트. 2026-12-23에 읽은 사이트 코드 기준:
    /// 게임 시작 창은 실행 토큰을 받으면 MessagePort로 홈페이지에 <c>{from:"GAME_START_POPUP", result:{status:"OK", ...}}</c>를
    /// 보내고 바로 창을 닫는다. 홈페이지는 그 값으로 <c>KakaogamesStarter://게임|환경|런처|토큰|mid|aid</c>를 연다.
    /// 프로그램 안에서는 이 신호가 홈페이지에 닿지 않거나 실행이 막혀서, 같은 값을 프로그램에도 넘기게 한다.
    /// </summary>
    public const string StartBridgeScript = """
        (() => {
          if (location.hostname !== 'pubsvc.kakaogames.com' || !window.chrome || !window.chrome.webview) return;
          const send = MessagePort.prototype.postMessage;
          MessagePort.prototype.postMessage = function (data, ...rest) {
            try {
              if (data && data.from === 'GAME_START_POPUP' && data.result && data.result.status === 'OK') {
                const r = data.result;
                window.chrome.webview.postMessage({ kind: 'kg-start', gameCode: String(r.gameCode ?? ''), envType: String(r.envType ?? ''),
                  launcher: String(r.launcher ?? ''), token: String(r.token ?? ''), mid: String(r.mid ?? ''), aid: String(r.aid ?? '') });
              }
            } catch (e) { }
            return send.call(this, data, ...rest);
          };
        })();
        """;

    /// <summary>게임 시작 창이 넘긴 값.</summary>
    public sealed record StartSignal(string GameCode, string EnvType, string Launcher, string Token, string Mid, string Aid);

    /// <summary><see cref="StartBridgeScript"/>가 보낸 JSON을 읽는다. 다른 메시지거나 값이 모자라면 null.</summary>
    public static StartSignal? ParseStartSignal(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("kind", out var kind) || kind.GetString() != "kg-start")
            {
                return null;
            }

            string Get(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
            var signal = new StartSignal(Get("gameCode"), Get("envType"), Get("launcher"), Get("token"), Get("mid"), Get("aid"));
            return signal.GameCode.Length == 0 || signal.Token.Length == 0 ? null : signal;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>홈페이지와 똑같이 스타터 주소를 만든다: encodeURI("KakaogamesStarter://" + 값들.join("|")).</summary>
    public static string BuildStarterUri(StartSignal signal) =>
        EncodeUri("KakaogamesStarter://" + string.Join("|", signal.GameCode, signal.EnvType, signal.Launcher, signal.Token, signal.Mid, signal.Aid));

    /// <summary>기록용: 토큰 등은 길이만 남긴다.</summary>
    public static string DescribeStartSignal(StartSignal signal) =>
        $"게임 {signal.GameCode}, 환경 {signal.EnvType}, 런처 {signal.Launcher.Length}자, 토큰 {signal.Token.Length}자, mid {signal.Mid.Length}자, aid {signal.Aid.Length}자";

    /// <summary>자바스크립트 encodeURI와 같은 규칙으로 바꾼다(UTF-8, 예약 문자와 영숫자 -_.!~*'() 는 그대로).</summary>
    public static string EncodeUri(string value)
    {
        const string keep = ";,/?:@&=+$-_.!~*'()#";
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || keep.Contains(c)))
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2"));
            }
        }

        return builder.ToString();
    }

    /// <summary>기록할 필요 없는 페이지 메시지(브라우저 추적 방지 경고, 슬라이드 경고, 사이트 로고 문구).</summary>
    public static bool IsNoisyConsoleLine(string line) =>
        line.Contains("Tracking Prevention", StringComparison.OrdinalIgnoreCase)
        || line.Contains("Swiper", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("log: %c", StringComparison.Ordinal);

    private static readonly System.Text.RegularExpressions.Regex QueryPattern = new(@"\?\S+", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex TokenPattern = new(@"[A-Za-z0-9_\-.%+/=]{24,}", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// 페이지 안 메시지(개발자 도구 Log.entryAdded, Runtime.consoleAPICalled, Runtime.exceptionThrown)를 기록용 한 줄로 만든다.
    /// 로그인 값이 섞일 수 있으므로 주소의 ? 뒤와 24자 넘는 토큰은 가리고 200자까지만 남긴다. 남길 것이 없으면 null.
    /// </summary>
    public static string? DescribeConsoleEvent(string json, string kind)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? level;
            string? text;
            switch (kind)
            {
                case "entry":
                    var entry = root.GetProperty("entry");
                    level = Str(entry, "level");
                    if (level is not ("error" or "warning"))
                    {
                        return null;
                    }

                    text = Str(entry, "text");
                    break;
                case "console":
                    level = Str(root, "type");
                    if (level is "debug")
                    {
                        return null;
                    }

                    var values = root.TryGetProperty("args", out var args) && args.ValueKind == System.Text.Json.JsonValueKind.Array
                        ? args.EnumerateArray().Select(arg => Str(arg, "value") ?? Str(arg, "description") ?? Str(arg, "type") ?? "?")
                        : [];
                    text = string.Join(" ", values);
                    break;
                case "exception":
                    level = "exception";
                    var details = root.GetProperty("exceptionDetails");
                    text = details.TryGetProperty("exception", out var exception) ? Str(exception, "description") : null;
                    text ??= Str(details, "text");
                    break;
                default:
                    return null;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            text = text.ReplaceLineEndings(" ");
            text = QueryPattern.Replace(text, "?…");
            text = TokenPattern.Replace(text, match => $"…({match.Length}자)");
            if (text.Length > 200)
            {
                text = text[..200] + "…";
            }

            return $"{level}: {text}";
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }

        static string? Str(System.Text.Json.JsonElement element, string name) =>
            element.ValueKind == System.Text.Json.JsonValueKind.Object && element.TryGetProperty(name, out var value)
                ? value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.ToString()
                : null;
    }

    /// <summary>카카오게임즈 스타터 프로세스 이름인지. 예: KakaogamesStarter, DaumGameStarter.</summary>
    public static bool IsStarterProcess(string processName) =>
        processName.Contains("Starter", StringComparison.OrdinalIgnoreCase)
        && (processName.StartsWith("Kakao", StringComparison.OrdinalIgnoreCase) || processName.StartsWith("Daum", StringComparison.OrdinalIgnoreCase));

    /// <summary>실행 중인 프로세스 이름이 POE2(또는 POE) 게임인지. 카카오 클라이언트는 PathOfExile_KG, PathOfExile_x64_KG.</summary>
    public static bool IsGameProcess(string processName) =>
        processName.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase);
}
