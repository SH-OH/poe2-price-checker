using System.Text;
using System.Text.Json;

namespace Poe2PriceChecker.Core.Search;

/// <summary>매물이 어느 부위의 장비인지 알아낸다.</summary>
/// <remarks>
/// 거래소의 매물 자료에는 부위 id가 없고 글자(반지, Ring)만 있다. 언어와 상관없이 알 수 있는 것은 그림 주소뿐이다.
/// 주소 가운데 한 칸이 [25,14,{"f":"2DItems/Rings/Basetypes/SapphireRing",...}]를 base64로 적은 것이다(2026-12-27 카카오 거래소에서 확인).
/// </remarks>
public static class ItemSlots
{
    public const string Ring = "accessory.ring";
    public const string Amulet = "accessory.amulet";
    public const string Belt = "accessory.belt";
    public const string Boots = "armour.boots";
    public const string Gloves = "armour.gloves";
    public const string Helmet = "armour.helmet";
    public const string BodyArmour = "armour.chest";
    public const string Focus = "armour.focus";
    public const string Wand = "weapon.wand";
    public const string Staff = "weapon.staff";
    public const string Sceptre = "weapon.sceptre";

    /// <summary>공격 무기는 원하는 옵션이 같아서 종류를 나누지 않는다.</summary>
    public const string AttackWeapon = "weapon";

    private static readonly (string Folder, string Slot)[] Folders =
    [
        ("/Rings/", Ring),
        ("/Amulets/", Amulet),
        ("/Belts/", Belt),
        ("/Boots/", Boots),
        ("/Gloves/", Gloves),
        ("/Helmets/", Helmet),
        ("/BodyArmours/", BodyArmour),
        ("/Foci/", Focus),
        ("/Wands/", Wand),
        ("/Staves/", Staff),
        ("/Scepters/", Sceptre),
        ("/Weapons/", AttackWeapon),
    ];

    /// <summary>아이템 그림 주소에서 부위를 읽는다. 모르는 모양이거나 추천 기준이 없는 부위면 null.</summary>
    public static string? FromIcon(string? icon)
    {
        const string Marker = "/image/";
        if (icon is null || icon.IndexOf(Marker, StringComparison.Ordinal) is not (>= 0 and var start))
        {
            return null;
        }

        var code = icon[(start + Marker.Length)..].Split('/')[0].Replace('-', '+').Replace('_', '/');
        try
        {
            using var parts = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(code.PadRight((code.Length + 3) / 4 * 4, '='))));
            if (parts.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var path = parts.RootElement.EnumerateArray()
                .Where(part => part.ValueKind == JsonValueKind.Object && part.TryGetProperty("f", out var file) && file.ValueKind == JsonValueKind.String)
                .Select(part => part.GetProperty("f").GetString()!).FirstOrDefault();
            return path is null ? null : Folders.FirstOrDefault(entry => path.Contains(entry.Folder, StringComparison.OrdinalIgnoreCase)).Slot;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }
}
