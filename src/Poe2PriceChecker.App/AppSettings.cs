using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Poe2PriceChecker.Core;
using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.App;

/// <summary>사용자 설정. %APPDATA%\Poe2PriceChecker\settings.json 에 저장한다.</summary>
public sealed class AppSettings
{
    public GameServer Server { get; set; } = GameServer.Kakao;
    public string? League { get; set; }
    public string Hotkey { get; set; } = "F2";

    /// <summary>
    /// 단축키 설정을 마지막으로 고친 판. 2: 기본값이 Alt+Z에서 F2로 바뀐 뒤.
    /// 예전 설정 파일에는 이 값이 없어서 0으로 읽히고, 처음 읽을 때 한 번 고친다.
    /// </summary>
    public int HotkeyVersion { get; set; }

    public const int CurrentHotkeyVersion = 2;
    public string ListingStatus { get; set; } = Core.Pricing.ListingStatus.Securable;
    public int StatMinPercent { get; set; } = 90;
    public bool OnlyWhenGameFocused { get; set; } = true;

    /// <summary>
    /// 고급 복사(Ctrl+Alt+C)로 읽을지. 켜면 옵션마다 나올 수 있는 최소~최대 수치를 보여 준다.
    /// 끄면 예전처럼 Ctrl+C로 복사한다.
    /// </summary>
    public bool AdvancedCopy { get; set; } = true;

    /// <summary>희귀·마법 아이템도 바로 검색할지. 끄면 조건을 먼저 보여 주고 Enter로 검색한다.</summary>
    public bool AutoSearchRareAndMagic { get; set; }

    /// <summary>시세 창 위치. Inventory: 인벤토리(오른쪽 패널) 왼쪽 가장자리에 붙인다. Cursor: 마우스 옆.</summary>
    public PopupPosition PopupPosition { get; set; } = PopupPosition.Inventory;

    /// <summary>거래소에 보내는 User-Agent에 넣을 연락처(선택). GGG 정책이 연락처를 권한다.</summary>
    public string? Contact { get; set; }

    /// <summary>화폐 시세표의 마지막 정렬 열과 방향. 처음에는 엑잘티드 가격이 높은 것부터.</summary>
    public string CurrencyTableSort { get; set; } = "Exalted";

    public bool CurrencyTableDescending { get; set; } = true;

    /// <summary>카카오 서버 설정에서 화폐 시세표가 카카오 시세(true)를 보여 줄지, 해외 시세(false)를 보여 줄지.</summary>
    public bool CurrencyTableKakao { get; set; } = true;

    /// <summary>켤 때 GitHub 릴리즈에서 새 버전을 확인할지.</summary>
    public bool CheckForUpdates { get; set; } = true;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    public PriceCheckOptions ToOptions() => new(League ?? "Standard", ListingStatus, Math.Clamp(StatMinPercent, 1, 100));
}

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

        return new AppSettings();
    }

    /// <summary>
    /// 예전 설정을 고친다. 바꾼 것이 있으면 true.
    /// v0.4.0: 이동 키(W, A, S, D)를 쓰는 단축키(예전 기본값 Ctrl+D 등)는 Alt+Z로 바꾼다.
    /// v1.2.0: F3은 화폐 시세표 단축키가 되었으므로, 시세 확인 단축키가 F3이면 Alt+Z로 바꾼다.
    /// v1.5.0: 기본값이 F2가 되고 Alt+Z는 없앴다. 예전 설정의 Alt+Z는 한 번만 F2로 바꾼다.
    /// 그 밖에 쓸 수 없는 단축키(이동 키, F3 등)도 F2로 바꾼다.
    /// </summary>
    public static bool Migrate(AppSettings settings)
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
        else if (hotkey == Native.Hotkey.CurrencyTable)
        {
            reason = "화폐 시세표 단축키(F3)와 겹쳐서";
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
