using System.Text.Json;
using Poe2PriceChecker.Core.Builds;
using Poe2PriceChecker.Core.Parsing;
using Poe2PriceChecker.Core.Pricing;

namespace Poe2PriceChecker.Core.Valuables;

/// <summary>값을 정하는 옵션 하나. Id는 거래소 옵션 번호, Text는 화면에 보일 글이다.</summary>
public sealed record ValuableStat(string Id, string Text, double Min);

/// <summary>
/// 싸 보이지만 비싸게 팔리는 아이템 한 가지. 장비, 플라스크, 고유 아이템처럼 거래소에서 찾는 것이다.
/// Base, Category, Rarity와 최솟값들이 "이 아이템인지" 가리는 조건이면서 거래소 검색 조건이다.
/// </summary>
/// <param name="Group">목록 창에서 묶을 이름. 예: "흰 장비".</param>
/// <param name="Label">예: "대검".</param>
/// <param name="Condition">예: "홈 3개, 아이템 레벨 82 이상".</param>
/// <param name="How">게임에서 알아보는 방법.</param>
/// <param name="Exalted">조사한 날의 가격(엑잘티드). 새로 받은 시세가 없을 때 보여 준다.</param>
/// <param name="Unique">고유 아이템이면 그 이름.</param>
/// <param name="UnidentifiedFrom">미확인일 때 이 아이템 레벨부터 확인해 볼 만하다. null이면 미확인은 알리지 않는다.</param>
public sealed record ValuableItem(
    string Id,
    string Group,
    string Label,
    string Condition,
    string How,
    string Rarity,
    double Exalted,
    BuildItem? Base = null,
    BuildItem? Unique = null,
    string? Category = null,
    int? MinItemLevel = null,
    int? MinSockets = null,
    ValuableStat? Stat = null,
    int? UnidentifiedFrom = null)
{
    public string Title => $"{Label} ({Condition})";
}

/// <summary>화폐 거래소에서 파는 재료와 젬. 가격은 시세표(poe.ninja)에서 읽는다. Id는 거래소 화폐 번호다.</summary>
public sealed record ValuableMaterial(string Id, string Group, string How);

/// <summary>들고 있는 아이템이 목록의 어느 것인지. Unidentified면 아직 확인 전이라 "그럴 수도 있다"는 뜻이다.</summary>
public sealed record ValuableMatch(ValuableItem Item, bool Unidentified);

/// <summary>놓치기 쉬운 비싼 아이템 목록 (data/valuable-items.json).</summary>
public sealed record ValuableCatalog(
    int Revision,
    DateOnly CheckedOn,
    string League,
    IReadOnlyList<ValuableItem> Items,
    IReadOnlyList<ValuableMaterial> Materials)
{
    private static readonly string[] Rarities = ["normal", "magic", "unique"];
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static ValuableCatalog Parse(string json)
    {
        ValuableCatalog? catalog;
        try
        {
            catalog = JsonSerializer.Deserialize<ValuableCatalog>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"비싼 아이템 목록을 읽지 못했습니다: {ex.Message}", ex);
        }

        if (catalog?.Items is not { Count: > 0 } || catalog.Materials is null || string.IsNullOrEmpty(catalog.League))
        {
            throw new InvalidDataException("비싼 아이템 목록이 비어 있습니다.");
        }

        foreach (var item in catalog.Items)
        {
            if (!Rarities.Contains(item.Rarity) || (item.Base is null && item.Category is null) || (item.Rarity == "unique") != (item.Unique is not null))
            {
                throw new InvalidDataException($"비싼 아이템 목록의 '{item.Id}' 조건이 잘못됐습니다.");
            }
        }

        if (catalog.Items.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != catalog.Items.Count)
        {
            throw new InvalidDataException("비싼 아이템 목록에 같은 번호가 두 번 나옵니다.");
        }

        return catalog;
    }

    /// <summary>
    /// 이 아이템이 목록의 조건에 맞으면 가장 비싼 것을 돌려준다. 타락한 아이템은 고칠 수 없어 값이 다르므로 맞추지 않는다.
    /// </summary>
    public ValuableMatch? Find(ParsedItem item, string? baseType, IReadOnlyList<StatFilter> stats)
    {
        if (item.Corrupted)
        {
            return null;
        }

        var category = ItemClasses.TradeCategory(item.ItemClass);
        ValuableMatch? best = null;
        foreach (var candidate in Items)
        {
            if (Matches(candidate, item, baseType, category, stats) is { } match && (best is null || candidate.Exalted > best.Item.Exalted))
            {
                best = match;
            }
        }

        return best;
    }

    private static ValuableMatch? Matches(ValuableItem candidate, ParsedItem item, string? baseType, string? category, IReadOnlyList<StatFilter> stats)
    {
        var rarity = item.Rarity switch
        {
            ItemRarity.Normal => "normal",
            ItemRarity.Magic => "magic",
            ItemRarity.Unique => "unique",
            _ => null,
        };
        if (candidate.Rarity != rarity
            || (candidate.Base is { } wantedBase && wantedBase.NameFor(item.Language) != baseType)
            || (candidate.Category is { } wantedCategory && wantedCategory != category)
            || (candidate.MinSockets is { } sockets && !(item.Sockets >= sockets)))
        {
            return null;
        }

        // 흰 아이템은 확인할 것이 없으므로 미확인 표시와 상관없다.
        if (item.Unidentified && rarity != "normal")
        {
            return candidate.UnidentifiedFrom is { } from && item.ItemLevel >= from ? new ValuableMatch(candidate, Unidentified: true) : null;
        }

        if ((candidate.MinItemLevel is { } level && !(item.ItemLevel >= level))
            || (candidate.Unique is { } unique && unique.NameFor(item.Language) != item.Name)
            || (candidate.Stat is { } stat && !stats.Any(filter => filter.Match.Stat.Id == stat.Id && filter.Match.SearchValue >= stat.Min)))
        {
            return null;
        }

        return new ValuableMatch(candidate, Unidentified: false);
    }
}
