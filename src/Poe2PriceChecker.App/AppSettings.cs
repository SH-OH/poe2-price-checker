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
    public string Hotkey { get; set; } = "Ctrl+D";
    public string ListingStatus { get; set; } = Core.Pricing.ListingStatus.Securable;
    public int StatMinPercent { get; set; } = 90;
    public bool OnlyWhenGameFocused { get; set; } = true;

    /// <summary>희귀·마법 아이템도 바로 검색할지. 끄면 조건을 먼저 보여 주고 Enter로 검색한다.</summary>
    public bool AutoSearchRareAndMagic { get; set; }

    /// <summary>시세 창 위치. Inventory: 인벤토리(오른쪽 패널) 왼쪽 가장자리에 붙인다. Cursor: 마우스 옆.</summary>
    public PopupPosition PopupPosition { get; set; } = PopupPosition.Inventory;

    /// <summary>거래소에 보내는 User-Agent에 넣을 연락처(선택). GGG 정책이 연락처를 권한다.</summary>
    public string? Contact { get; set; }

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
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), JsonOptions) ?? new AppSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Write($"설정 파일을 읽지 못해 기본값을 씁니다: {ex.Message}");
        }

        return new AppSettings();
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
