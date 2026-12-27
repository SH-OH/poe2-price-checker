namespace Poe2PriceChecker.Core.Search;

/// <summary>추천할 때 매물의 무엇을 견줬는지.</summary>
public enum PickBasis
{
    /// <summary>옵션 단계로 매긴 점수.</summary>
    Mods,

    /// <summary>옵션 점수와 초당 피해를 반씩.</summary>
    ModsAndDamage,

    /// <summary>옵션 점수와 방어 수치를 반씩.</summary>
    ModsAndDefence,

    /// <summary>고유 아이템의 옵션 수치가 범위에서 얼마나 좋은지.</summary>
    Rolls,

    /// <summary>고유 무기의 옵션 수치와 초당 피해를 반씩.</summary>
    RollsAndDamage,

    /// <summary>고유 갑옷의 옵션 수치와 방어 수치를 반씩.</summary>
    RollsAndDefence,

    /// <summary>검색 조건에 넣은 옵션의 수치.</summary>
    WantedStats,

    /// <summary>젬 레벨, 퀄리티, 홈.</summary>
    Gem,

    /// <summary>일반 베이스의 아이템 레벨, 퀄리티, 홈.</summary>
    Base,

    /// <summary>견줄 것이 없어 가격만.</summary>
    PriceOnly,
}

/// <summary>추천하는 매물 하나.</summary>
/// <param name="Position">검색 결과 목록에서 몇 번째 매물인지. 1부터.</param>
/// <param name="Wins">이 매물이 확실히 나은 매물 수.</param>
/// <param name="Losses">이 매물보다 확실히 나은 매물 수.</param>
/// <param name="Compared">견준 다른 매물 수. 종류가 같은 매물끼리만 견준다.</param>
/// <param name="GoodMods">점수를 얻은 옵션. 점수가 높은 것부터.</param>
/// <param name="Roll">고유 아이템의 옵션 수치가 범위에서 얼마나 좋은지. 가장 나쁘면 0, 가장 좋으면 1이고 타락하면 벗어날 수 있다. 다른 아이템이면 null.</param>
public sealed record BuyPick(MarketListing Listing, int Position, PickBasis Basis, int Wins, int Losses, int Compared, IReadOnlyList<ListedMod> GoodMods, double? Roll);

/// <summary>추천 결과.</summary>
/// <param name="Seen">살펴본 매물 수.</param>
/// <param name="Compared">그중 견준 매물 수.</param>
/// <param name="NotInstant">즉시 구입이 아니어서 뺀 수.</param>
/// <param name="Unclear">가격을 견줄 수 없거나 미확인이어서 뺀 수.</param>
public sealed record BuyPicks(IReadOnlyList<BuyPick> Picks, int Seen, int Compared, int NotInstant, int Unclear);

/// <summary>
/// 받은 매물 가운데 살 만한 것을 고른다. 판매자의 답을 기다리지 않고 살 수 있는 즉시 구입 매물만 본다.
/// 매물을 둘씩 견줘, 더 비싸지 않으면서 더 좋거나 더 나쁘지 않으면서 더 싸면 이긴 것으로 센다. 비싼 대신 더 좋은 것은 승부를 가리지 않는다.
/// 이긴 수에서 진 수를 뺀 값이 큰 순서로 추천한다. 그래서 싸기만 하거나 좋지만 너무 비싼 매물은 앞에 오지 않는다.
/// </summary>
public static class BuyPicker
{
    /// <summary>검색 하나에서 살펴볼 매물 수. 거래소가 검색 한 번에 알려 주는 매물이 이만큼이다.</summary>
    public const int MaxListings = 50;

    public const int MaxPicks = 3;

    /// <summary>이만큼까지의 가격 차이는 같은 값으로 본다.</summary>
    private const double SamePrice = 1.05;

    private const double Epsilon = 1e-9;

    private sealed record Candidate(MarketListing Listing, int Position, double Price);

    private sealed record Judged(Candidate Item, double Quality, IReadOnlyList<ListedMod> GoodMods, double? Roll);

    public static BuyPicks Pick(IReadOnlyList<MarketListing> listings, ItemSearchQuery query)
    {
        // 묶음 판매와 게임 안 화폐 거래소 평균은 아이템 거래소의 매물이 아니라 세지 않는다.
        var seen = listings.Select((listing, index) => (Listing: listing, Position: index + 1))
            .Where(entry => entry.Listing.Venue is MarketVenue.Instant or MarketVenue.InPerson).Take(MaxListings).ToList();
        var instant = seen.Where(entry => entry.Listing.Venue == MarketVenue.Instant).ToList();
        var candidates = Priced(instant.Where(entry => entry.Listing is { HasPrice: true, IsPriceHint: false, Unidentified: false }).ToList());
        var wanted = GearScore.Wanted(query);
        var picks = candidates.GroupBy(candidate => GroupOf(candidate.Listing))
            .SelectMany(group => Judge([.. group], wanted))
            .OrderByDescending(pick => pick.Wins - pick.Losses)
            .ThenBy(pick => candidates.First(candidate => candidate.Position == pick.Position).Price)
            .ThenBy(pick => pick.Position)
            .Take(MaxPicks)
            .ToList();
        return new BuyPicks(picks, seen.Count, candidates.Count, seen.Count - instant.Count, instant.Count - candidates.Count);
    }

    /// <summary>엑잘티드로 바꾼 값을 붙인다. 환율을 모르는 매물이 있으면 가장 많이 쓰인 화폐의 매물끼리만 견준다.</summary>
    private static List<Candidate> Priced(List<(MarketListing Listing, int Position)> entries)
    {
        if (entries.All(entry => entry.Listing.ExaltedValue is > 0))
        {
            return entries.Select(entry => new Candidate(entry.Listing, entry.Position, entry.Listing.ExaltedValue!.Value)).ToList();
        }

        // 환율을 아는 매물이 더 많으면 모르는 것만 뺀다.
        var known = entries.Where(entry => entry.Listing.ExaltedValue is > 0).ToList();
        var common = entries.GroupBy(entry => entry.Listing.CurrencyId).MaxBy(group => group.Count())!.ToList();
        return known.Count >= common.Count
            ? Priced(known)
            : common.Select(entry => new Candidate(entry.Listing, entry.Position, entry.Listing.UnitPrice)).ToList();
    }

    /// <summary>희귀도. 젬에는 희귀도가 없어서 젬 레벨로 가린다.</summary>
    private static string? KindOf(MarketListing listing) => listing.Stats.GemLevel > 0 ? "gem" : listing.Rarity?.ToLowerInvariant();

    /// <summary>옵션의 뜻이 서로 다른 아이템은 견주지 않는다.</summary>
    private static string GroupOf(MarketListing listing) =>
        KindOf(listing) switch
        {
            "unique" => $"unique|{listing.Name}",
            "normal" => $"normal|{listing.BaseType ?? listing.Name}",
            "gem" => $"gem|{listing.BaseType ?? listing.Name}",
            _ => GearScore.Knows(listing.Slot) ? $"gear|{listing.Slot}" : "other",
        };

    private static IEnumerable<BuyPick> Judge(IReadOnlyList<Candidate> group, IReadOnlySet<string> wanted)
    {
        var (basis, judged) = Measure(group, wanted);
        foreach (var one in judged)
        {
            var others = judged.Where(other => !ReferenceEquals(other, one)).ToList();
            yield return new BuyPick(one.Item.Listing, one.Item.Position, basis, others.Count(other => Beats(one, other)), others.Count(other => Beats(other, one)), others.Count, one.GoodMods, one.Roll);
        }
    }

    /// <summary>더 비싸지 않으면서 더 좋거나, 더 나쁘지 않으면서 더 싼지.</summary>
    private static bool Beats(Judged one, Judged other)
    {
        var notDearer = one.Item.Price <= other.Item.Price * SamePrice;
        var cheaper = one.Item.Price * SamePrice < other.Item.Price;
        return (notDearer && one.Quality > other.Quality + Epsilon) || (cheaper && one.Quality >= other.Quality - Epsilon);
    }

    private static (PickBasis Basis, List<Judged> Judged) Measure(IReadOnlyList<Candidate> group, IReadOnlySet<string> wanted)
    {
        var first = group[0].Listing;
        switch (KindOf(first))
        {
            case "unique":
                var rolls = group.Select(candidate => RollOf(candidate.Listing)).ToList();
                var known = rolls.Any(roll => roll is not null);
                // 수치가 모두 정해진 매물이 섞여 있으면 가운데로 본다.
                var rolled = group.Select((candidate, index) => new Judged(candidate, known ? rolls[index] ?? 0.5 : 0, [], rolls[index])).ToList();
                return WithAmount(first.Slot, known ? PickBasis.Rolls : PickBasis.PriceOnly, PickBasis.RollsAndDamage, PickBasis.RollsAndDefence, rolled);
            case "gem":
                return ByRanks(PickBasis.Gem, group, stats => stats.GemLevel, stats => stats.Quality, stats => stats.Sockets);
            case "normal":
                return ByRanks(PickBasis.Base, group, null, stats => stats.Quality, stats => stats.Sockets);
        }

        if (!GearScore.Knows(first.Slot))
        {
            return ByWantedStats(group, wanted);
        }

        var scored = group.Select(candidate =>
        {
            var mods = candidate.Listing.Mods.Select(mod => (Mod: mod, Score: GearScore.Of(mod, first.Slot!, wanted))).Where(entry => entry.Score > 0).ToList();
            return new Judged(candidate, mods.Sum(entry => entry.Score), mods.OrderByDescending(entry => entry.Score).Select(entry => entry.Mod).ToList(), null);
        }).ToList();

        return WithAmount(first.Slot, PickBasis.Mods, PickBasis.ModsAndDamage, PickBasis.ModsAndDefence, scored);
    }

    /// <summary>무기와 갑옷은 옵션만큼 초당 피해와 방어 수치도 값을 가른다. 단위가 달라 순위로 바꿔 더한다.</summary>
    private static (PickBasis Basis, List<Judged> Judged) WithAmount(string? slot, PickBasis alone, PickBasis withDamage, PickBasis withDefence, List<Judged> judged)
    {
        var (basis, amount) = slot switch
        {
            ItemSlots.AttackWeapon => (withDamage, (Func<ListedStats, double>)(stats => stats.DamagePerSecond)),
            ItemSlots.BodyArmour => (withDefence, stats => stats.Defence),
            _ => (alone, null!),
        };
        if (amount is null || judged.All(one => amount(one.Item.Listing.Stats) <= 0))
        {
            return (alone, judged);
        }

        var byMods = Ranks(judged.Select(one => one.Quality).ToList());
        var byAmount = Ranks(judged.Select(one => amount(one.Item.Listing.Stats)).ToList());
        return (basis, judged.Select((one, index) => one with { Quality = (byMods[index] + byAmount[index]) / 2 }).ToList());
    }

    private static List<Judged> Plain(IReadOnlyList<Candidate> group) => group.Select(candidate => new Judged(candidate, 0, [], null)).ToList();

    /// <summary>옵션마다 수치가 나올 수 있는 범위에서 얼마나 좋은지의 평균.</summary>
    private static double? RollOf(MarketListing listing)
    {
        var rolls = listing.Mods.Where(mod => mod.Category is not ("implicit" or "enchant" or "rune")).Select(mod => mod.Roll).OfType<double>().ToList();
        return rolls.Count > 0 ? rolls.Average() : null;
    }

    /// <summary>단위가 다른 수치 여러 개를 순위로 바꿔 더한다. measures가 null인 칸은 아이템 레벨이다.</summary>
    private static (PickBasis Basis, List<Judged> Judged) ByRanks(PickBasis basis, IReadOnlyList<Candidate> group, params Func<ListedStats, int>?[] measures)
    {
        var ranks = measures.Select(measure => Ranks(group.Select(candidate => (double)(measure is null ? candidate.Listing.ItemLevel ?? 0 : measure(candidate.Listing.Stats))).ToList())).ToList();
        return (basis, group.Select((candidate, index) => new Judged(candidate, ranks.Sum(rank => rank[index]), [], null)).ToList());
    }

    /// <summary>부위 기준이 없는 아이템은 검색 조건에 넣은 옵션의 수치만 견준다. 조건이 없으면 가격만 본다.</summary>
    private static (PickBasis Basis, List<Judged> Judged) ByWantedStats(IReadOnlyList<Candidate> group, IReadOnlySet<string> wanted)
    {
        var found = group.Select(candidate => candidate.Listing.Mods.Where(mod => mod is { StatId: { } id, Value: not null } && wanted.Contains(id)).ToList()).ToList();
        var best = found.SelectMany(mods => mods).GroupBy(mod => mod.StatId!).ToDictionary(mods => mods.Key, mods => mods.Max(mod => mod.Value!.Value));
        return best.Count == 0
            ? (PickBasis.PriceOnly, Plain(group))
            : (PickBasis.WantedStats, group.Select((candidate, index) =>
                new Judged(candidate, found[index].Sum(mod => best[mod.StatId!] > 0 ? mod.Value!.Value / best[mod.StatId!] : 0), found[index], null)).ToList());
    }

    /// <summary>작은 것부터 매긴 순위. 같은 값은 순위의 평균을 나눠 갖는다.</summary>
    private static double[] Ranks(IReadOnlyList<double> values) =>
        [.. values.Select(value => values.Count(other => other < value) + (values.Count(other => other == value) - 1) / 2.0)];
}
