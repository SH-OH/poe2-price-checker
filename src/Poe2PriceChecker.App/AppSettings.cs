using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Poe2PriceChecker.Core;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.App;

/// <summary>사용자 설정. %APPDATA%\Poe2PriceChecker\settings.json 에 저장한다.</summary>
public sealed class AppSettings
{
    public GameServer Server { get; set; } = GameServer.Kakao;
    public string? League { get; set; }

    /// <summary>시세 확인 단축키.</summary>
    public string Hotkey { get; set; } = "F2";

    /// <summary>화폐 시세표 단축키.</summary>
    public string TableHotkey { get; set; } = "F3";

    /// <summary>빌드 찾기 단축키.</summary>
    public string BuildHotkey { get; set; } = "F4";

    /// <summary>거래소 검색 단축키.</summary>
    public string SearchHotkey { get; set; } = "F5";

    /// <summary>비싼 아이템 목록 단축키.</summary>
    public string ValuableHotkey { get; set; } = "F6";

    /// <summary>보상 고르기 단축키.</summary>
    public string RewardHotkey { get; set; } = "F7";

    /// <summary>보상 목록을 스스로 찾지 못할 때 직접 고른 자리. 게임 화면에 대한 비율이라 해상도가 바뀌어도 맞는다.</summary>
    public RewardArea? RewardArea { get; set; }

    /// <summary>
    /// 단축키 설정을 마지막으로 고친 판. 2: 기본값이 Alt+Z에서 F2로 바뀐 뒤.
    /// 예전 설정 파일에는 이 값이 없어서 0으로 읽히고, 처음 읽을 때 한 번 고친다.
    /// </summary>
    public int HotkeyVersion { get; set; }

    public const int CurrentHotkeyVersion = 2;
    public string ListingStatus { get; set; } = Core.Pricing.ListingStatus.Securable;

    /// <summary>찾을 옵션 수치. 내 아이템 수치의 몇 % 이상인 매물을 찾을지.</summary>
    public int StatMinPercent { get; set; } = 100;

    /// <summary>시세 창의 "검색 조건"에서 마지막에 고른 체크.</summary>
    public FilterMemory PriceChecks { get; set; } = new();

    /// <summary>
    /// 찾을 옵션 수치를 마지막으로 고친 판. 1: 기본값이 90에서 100으로 바뀐 뒤(v1.40.1).
    /// 예전 설정 파일에는 이 값이 없어서 0으로 읽히고, 처음 읽을 때 한 번 고친다.
    /// </summary>
    public int StatPercentVersion { get; set; }

    public const int CurrentStatPercentVersion = 1;
    public bool OnlyWhenGameFocused { get; set; } = true;

    /// <summary>
    /// 복사할 때 Alt도 누를지(Ctrl+Alt+C). 1.0부터 게임은 Alt를 누르면 아이템 정보를 화면에 고정하고(조사),
    /// 그러면 복사가 안 될 때가 있어서 기본은 끈다. Ctrl+C만으로 수치 범위가 안 나올 때를 위해 남겨 둔다.
    /// 예전 설정 AdvancedCopy(기본 켬)는 일부러 읽지 않는다. 읽으면 쓰던 사람에게 문제가 그대로 남는다.
    /// </summary>
    public bool CopyWithAlt { get; set; }

    /// <summary>
    /// 카카오 거래소에 로그인해서, 로그인 없이는 거절당하는 옵션이 많은 검색을 내 계정으로 보낼지. 계정과 엮이는 기능이라 기본은 꺼 둔다.
    /// </summary>
    public bool UseTradeLogin { get; set; }

    /// <summary>시세 창 위치. Inventory: 인벤토리(오른쪽 패널) 왼쪽의 정해진 자리. Cursor: 마우스 옆.</summary>
    public PopupPosition PopupPosition { get; set; } = PopupPosition.Inventory;

    /// <summary>거래소에 보내는 User-Agent에 넣을 연락처(선택). GGG 정책이 연락처를 권한다.</summary>
    public string? Contact { get; set; }

    /// <summary>화폐 시세표의 마지막 정렬 열과 방향. 처음에는 엑잘티드 가격이 높은 것부터.</summary>
    public string CurrencyTableSort { get; set; } = "Exalted";

    public bool CurrencyTableDescending { get; set; } = true;

    /// <summary>창마다 마지막으로 닫은 자리와 크기.</summary>
    public Dictionary<string, WindowPlace> WindowPlaces { get; set; } = [];

    /// <summary>빌드 찾기에서 키우는 캐릭터들.</summary>
    public List<BuildCharacter> BuildCharacters { get; set; } = [];

    /// <summary>빌드 찾기에서 마지막으로 본 캐릭터.</summary>
    public string? BuildCharacterId { get; set; }

    /// <summary>v1.11.0까지 모든 빌드가 함께 쓰던 값. 처음 읽을 때 BuildCharacters로 옮기고 지운다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BuildId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BuildLevel { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? BuildDone { get; set; }

    /// <summary>빌드 찾기에서 접어 둔 구역.</summary>
    public List<string> BuildFolded { get; set; } = [];

    /// <summary>빌드 찾기의 "부캐 키우기" 탭을 어떻게 보는지.</summary>
    public BuildAltView BuildAlt { get; set; } = new();

    /// <summary>켤 때 GitHub 릴리즈에서 새 버전을 확인할지.</summary>
    public bool CheckForUpdates { get; set; } = true;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    public PriceCheckOptions ToOptions() => new(League ?? "Standard", ListingStatus, Math.Clamp(StatMinPercent, 1, 100));
}

/// <summary>게임 화면에서 보상 목록이 있는 자리. 0부터 1까지의 비율이다.</summary>
public sealed record RewardArea(double Left, double Top, double Right, double Bottom);

public enum PopupPosition
{
    Inventory,
    Cursor,
}

internal static class AppPaths
{
    public static string SettingsDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Poe2PriceChecker");

    public static string DataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Poe2PriceChecker");

    public static string SettingsFile => Path.Combine(SettingsDirectory, "settings.json");
    public static string CacheDirectory => Path.Combine(DataDirectory, "cache");
    public static string SearchHistoryFile => Path.Combine(DataDirectory, "recent-searches.json");

    /// <summary>거래소 검색에서 즐겨찾기한 매물.</summary>
    public static string FavoritesFile => Path.Combine(DataDirectory, "favorites.json");

    /// <summary>거래소 검색에서 받은 매물을 남기는 곳.</summary>
    public static string SavedResultsDirectory(GameServer server) => Path.Combine(DataDirectory, "saved-searches", server.ToString().ToLowerInvariant());

    /// <summary>거래소에 언제 요청했는지 남기는 곳. 거래소는 여섯 시간 동안 보낸 것을 센다.</summary>
    public static string RequestCountFile(GameServer server) => Path.Combine(DataDirectory, $"requests-{server.ToString().ToLowerInvariant()}.json");

    public static string LogFile => Path.Combine(DataDirectory, "log.txt");
}

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), JsonOptions) ?? new AppSettings();
                if (Migrate(loaded))
                {
                    Save(loaded);
                }

                return loaded;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Write($"설정 파일을 읽지 못해 기본값을 씁니다: {ex.Message}");
        }

        return new AppSettings { StatPercentVersion = AppSettings.CurrentStatPercentVersion };
    }

    /// <summary>
    /// 예전 설정을 고친다. 바꾼 것이 있으면 true.
    /// v0.4.0: 이동 키(W, A, S, D)를 쓰는 단축키(예전 기본값 Ctrl+D 등)는 Alt+Z로 바꾼다.
    /// v1.2.0: F3은 화폐 시세표 단축키가 되었으므로, 시세 확인 단축키가 F3이면 Alt+Z로 바꾼다.
    /// v1.5.0: 기본값이 F2가 되고 Alt+Z는 없앴다. 예전 설정의 Alt+Z는 한 번만 F2로 바꾼다.
    /// 그 밖에 쓸 수 없는 단축키(이동 키 등)도 F2로 바꾼다.
    /// v1.8.0: 화폐 시세표와 빌드 찾기 단축키도 고를 수 있다. 시세 확인에 F3이나 F4를 쓰고 있었다면
    /// 그대로 두고, 나중에 생긴 쪽을 비어 있는 키로 옮긴다.
    /// v1.12.0: 빌드 찾기의 레벨과 체크를 캐릭터마다 따로 둔다.
    /// v1.40.1: 찾을 옵션 수치의 기본값이 100%가 되었다. 예전 기본값 90은 한 번만 100으로 바꾸고, 직접 적은 다른 값은 그대로 둔다.
    /// </summary>
    public static bool Migrate(AppSettings settings)
    {
        var changed = MigratePriceHotkey(settings) | MigrateCharacters(settings) | MigrateStatPercent(settings);
        var used = new HashSet<Native.Hotkey> { Native.Hotkey.TryParse(settings.Hotkey, out var price) ? price : Native.Hotkey.Default };
        var table = Usable(settings.TableHotkey, Native.Hotkey.CurrencyTable, used);
        var builds = Usable(settings.BuildHotkey, Native.Hotkey.Builds, used);
        var search = Usable(settings.SearchHotkey, Native.Hotkey.Search, used);
        var valuables = Usable(settings.ValuableHotkey, Native.Hotkey.Valuables, used);
        var rewards = Usable(settings.RewardHotkey, Native.Hotkey.Rewards, used);
        if (table.ToString() != settings.TableHotkey || builds.ToString() != settings.BuildHotkey || search.ToString() != settings.SearchHotkey
            || valuables.ToString() != settings.ValuableHotkey || rewards.ToString() != settings.RewardHotkey)
        {
            Log.Write($"[설정] 겹치거나 쓸 수 없는 단축키를 고쳤습니다: 화폐 시세표 {settings.TableHotkey} -> {table}, 빌드 찾기 {settings.BuildHotkey} -> {builds}, 거래소 검색 {settings.SearchHotkey} -> {search}, 비싼 아이템 {settings.ValuableHotkey} -> {valuables}, 보상 고르기 {settings.RewardHotkey} -> {rewards}");
            settings.TableHotkey = table.ToString();
            settings.BuildHotkey = builds.ToString();
            settings.SearchHotkey = search.ToString();
            settings.ValuableHotkey = valuables.ToString();
            settings.RewardHotkey = rewards.ToString();
            changed = true;
        }

        return changed;
    }

    private static bool MigrateStatPercent(AppSettings settings)
    {
        if (settings.StatPercentVersion >= AppSettings.CurrentStatPercentVersion)
        {
            return false;
        }

        settings.StatPercentVersion = AppSettings.CurrentStatPercentVersion;
        if (settings.StatMinPercent == 90)
        {
            settings.StatMinPercent = 100;
            Log.Write("[설정] 찾을 옵션 수치를 예전 기본값 90%에서 새 기본값 100%로 바꿨습니다.");
        }

        return true;
    }

    private static bool MigrateCharacters(AppSettings settings)
    {
        if (settings.BuildId is null && settings.BuildLevel is null && settings.BuildDone is null)
        {
            return false;
        }

        if (settings.BuildCharacters.Count == 0)
        {
            settings.BuildCharacters = Core.Builds.BuildCharacters.FromShared(settings.BuildId, settings.BuildLevel ?? 1, settings.BuildDone ?? []);
            settings.BuildCharacterId = settings.BuildId;
            Log.Write($"[설정] 빌드 찾기 기록을 캐릭터 {settings.BuildCharacters.Count}개로 나눴습니다.");
        }

        settings.BuildId = null;
        settings.BuildLevel = null;
        settings.BuildDone = null;
        return true;
    }

    /// <summary>저장된 키를 쓸 수 있으면 그대로, 아니면 기본값, 그것도 쓰고 있으면 비어 있는 F키를 고른다.</summary>
    private static Native.Hotkey Usable(string? saved, Native.Hotkey fallback, HashSet<Native.Hotkey> used)
    {
        // F1(성능 표시)과 F8(스크린샷)은 게임이 쓰므로 자동으로 고르지 않는다.
        System.Windows.Input.Key[] spare =
        [
            System.Windows.Input.Key.F4, System.Windows.Input.Key.F5, System.Windows.Input.Key.F6, System.Windows.Input.Key.F7,
            System.Windows.Input.Key.F9, System.Windows.Input.Key.F10, System.Windows.Input.Key.F11,
        ];
        var candidates = spare.Select(key => new Native.Hotkey(System.Windows.Input.ModifierKeys.None, key)).Prepend(fallback);
        if (Native.Hotkey.TryParse(saved, out var parsed) && parsed.Problem() is null)
        {
            candidates = candidates.Prepend(parsed);
        }

        var chosen = candidates.First(candidate => !used.Contains(candidate));
        used.Add(chosen);
        return chosen;
    }

    private static bool MigratePriceHotkey(AppSettings settings)
    {
        string reason;
        var oldVersion = settings.HotkeyVersion < AppSettings.CurrentHotkeyVersion;
        settings.HotkeyVersion = AppSettings.CurrentHotkeyVersion;
        if (!Native.Hotkey.TryParse(settings.Hotkey, out var hotkey))
        {
            reason = "읽을 수 없어서";
        }
        else if (hotkey.UsesMovementKey)
        {
            reason = "이동 키(W, A, S, D)와 겹쳐서";
        }
        else if (oldVersion && hotkey == new Native.Hotkey(System.Windows.Input.ModifierKeys.Alt, System.Windows.Input.Key.Z))
        {
            reason = "기본 단축키가 F2로 바뀌어서";
        }
        else if (hotkey.Problem() is { } problem)
        {
            reason = $"쓸 수 없는 키라서({problem})";
        }
        else
        {
            return oldVersion;
        }

        var previous = settings.Hotkey;
        settings.Hotkey = Native.Hotkey.Default.ToString();
        Log.Write($"[설정] 단축키 {previous}는 {reason} {settings.Hotkey}로 바꿨습니다.");
        return true;
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(AppPaths.SettingsDirectory);
        File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
    }
}

/// <summary>문제가 생겼을 때 확인할 수 있게 간단한 기록을 남긴다.</summary>
internal static class Log
{
    private static readonly Lock Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                if (File.Exists(AppPaths.LogFile) && new FileInfo(AppPaths.LogFile).Length > 1_000_000)
                {
                    File.Delete(AppPaths.LogFile);
                }

                File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch (IOException)
        {
            // 기록 실패는 무시한다.
        }
    }
}
