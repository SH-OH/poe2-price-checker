using System.Text;
using System.Text.RegularExpressions;
using Poe2PriceChecker.Core.Trade;

namespace Poe2PriceChecker.Core.Rewards;

/// <summary>화면에서 읽은 글을 보상과 맞춘 결과.</summary>
/// <param name="Count">개수. 읽지 못했으면 나올 수 있는 가장 적은 개수다.</param>
/// <param name="CountRead">개수를 화면에서 읽었는지.</param>
/// <param name="Score">글이 얼마나 비슷한지. 1이면 똑같다.</param>
public sealed record RewardMatch(Reward Reward, int Count, bool CountRead, double Score);

/// <summary>
/// 화면에서 읽은 "1x 명성의 룬" 같은 글을 보상 목록과 맞춘다. 글자 읽기는 가끔 틀리므로 가장 비슷한 이름을 고르되,
/// 많이 다르거나 비슷한 이름이 둘이면 맞추지 않는다. 틀린 가격을 보여 주는 것보다 모른다고 하는 편이 낫다.
/// </summary>
public sealed partial class RewardMatcher
{
    /// <summary>이보다 덜 비슷하면 맞추지 않는다.</summary>
    private const double MinScore = 0.74;

    /// <summary>똑같지 않을 때, 두 번째로 비슷한 이름보다 이만큼은 더 비슷해야 한다.</summary>
    private const double MinLead = 0.04;

    private readonly List<(string Key, Reward Reward)> rewards = [];
    private readonly List<(string Key, Reward Reward)> others = [];

    /// <param name="exchangeItems">거래소의 화폐류 전체. 새 패치로 보상이 늘었을 때 목록에 없는 이름도 알아보게 한다.</param>
    public RewardMatcher(RewardCatalog catalog, GameLanguage language, IEnumerable<ExchangeItem>? exchangeItems = null)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reward in catalog.Rewards)
        {
            var key = Key(reward.NameFor(language));
            if (known.Add(key))
            {
                rewards.Add((key, reward));
            }
        }

        foreach (var item in exchangeItems ?? [])
        {
            var key = Key(item.Text);
            if (key.Length > 0 && known.Add(key))
            {
                others.Add((key, new Reward(item.Text, item.Text, RewardKind.Exchange, [], item.Id)));
            }
        }
    }

    public RewardMatch? Match(string text)
    {
        var (digits, name) = Split(text);
        var key = Key(name);
        if (key.Length < 2)
        {
            return null;
        }

        if ((Best(rewards, key) ?? Best(others, key)) is { } best)
        {
            return new RewardMatch(best.Reward, CountOf(digits, best.Reward, out var read), read, best.Score);
        }

        // "5x Random Currency"처럼 앞의 숫자까지가 이름인 보상도 있다.
        return Best(rewards, Key(text)) is { } whole
            ? new RewardMatch(whole.Reward, CountOf(string.Empty, whole.Reward, out var known), known, whole.Score)
            : null;
    }

    private static (Reward Reward, double Score)? Best(List<(string Key, Reward Reward)> candidates, string key)
    {
        (Reward Reward, double Score)? best = null;
        var second = 0.0;
        foreach (var (candidate, reward) in candidates)
        {
            // "(16레벨)"과 "(18레벨)"은 글자 하나 차이지만 다른 아이템이다.
            var score = Similarity(key, candidate) * (Digits(key) == Digits(candidate) ? 1 : 0.75);
            if (best is null || score > best.Value.Score)
            {
                second = best?.Score ?? 0;
                best = (reward, score);
            }
            else if (score > second)
            {
                second = score;
            }
        }

        return best is { } found && found.Score >= MinScore && (found.Score >= 1 || found.Score - second >= MinLead) ? found : null;
    }

    /// <summary>
    /// "1x 명성의 룬" → ("1", "명성의 룬"). 곱하기 표시는 ×, *, % 등으로 잘못 읽히므로 숫자와 글자 사이의 기호는 모두 버린다.
    /// 앞에 룬 그림을 잘못 읽은 글자가 붙어도 마지막 "숫자 + 기호" 뒤를 이름으로 본다. "(5레벨)"의 숫자는 이름의 일부다.
    /// </summary>
    private static (string Digits, string Name) Split(string text)
    {
        text = TrailingNoise().Replace(text, string.Empty);
        var match = CountPattern().Matches(text)
            .LastOrDefault(candidate => text[(candidate.Index + candidate.Length)..].Count(char.IsLetter) >= 2);
        return match is null ? (string.Empty, text) : (match.Groups[1].Value, text[(match.Index + match.Length)..]);
    }

    /// <summary>
    /// 개수. 곱하기 표시까지 숫자로 읽혀 "1×"가 "14"가 되는 일이 있어서, 나올 수 있는 개수와 맞지 않으면 앞 숫자만 본다.
    /// </summary>
    private static int CountOf(string digits, Reward reward, out bool read)
    {
        read = true;
        if (int.TryParse(digits, out var count) && count > 0)
        {
            if (reward.Counts.Count == 0 || reward.Counts.Contains(count))
            {
                return count;
            }

            for (var length = digits.Length - 1; length > 0; length--)
            {
                if (int.TryParse(digits[..length], out var shorter) && reward.Counts.Contains(shorter))
                {
                    return shorter;
                }
            }

            // 목록에 없는 개수라도 한 자리면 그대로 믿는다. 패치로 개수가 바뀌었을 수 있다.
            if (digits.Length == 1)
            {
                return count;
            }
        }

        // 개수가 늘 같은 보상은 읽지 않아도 안다.
        read = reward.Counts.Count == 1;
        return reward.Counts.Count == 0 ? 1 : reward.Counts.Min();
    }

    private static string Digits(string key) => string.Concat(key.Where(char.IsAsciiDigit));

    /// <summary>비교용 글자. 한글은 자모로 풀어서, 받침 하나만 틀린 글자는 조금만 다르게 센다.</summary>
    internal static string Key(string text)
    {
        var key = new StringBuilder();
        foreach (var letter in text)
        {
            if (letter is >= '가' and <= '힣')
            {
                var code = letter - '가';
                key.Append((char)('\u1100' + code / 588)).Append((char)('\u1161' + code % 588 / 28));
                if (code % 28 > 0)
                {
                    key.Append((char)('\u11A7' + code % 28));
                }
            }
            else if (char.IsLetterOrDigit(letter))
            {
                key.Append(char.ToLowerInvariant(letter));
            }
        }

        return key.ToString();
    }

    /// <summary>0(전혀 다름)부터 1(똑같음). 고쳐야 하는 글자 수(편집 거리)로 잰다.</summary>
    internal static double Similarity(string left, string right)
    {
        var longest = Math.Max(left.Length, right.Length);
        if (longest == 0)
        {
            return 1;
        }

        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var column = 0; column <= right.Length; column++)
        {
            previous[column] = column;
        }

        for (var row = 1; row <= left.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
            {
                var change = previous[column - 1] + (left[row - 1] == right[column - 1] ? 0 : 1);
                current[column] = Math.Min(change, Math.Min(previous[column], current[column - 1]) + 1);
            }

            (previous, current) = (current, previous);
        }

        return 1 - (double)previous[right.Length] / longest;
    }

    // 숫자 뒤의 기호와 x. 영어 이름의 첫 글자가 x인 보상은 없다.
    [GeneratedRegex(@"(?<![(\d])(\d{1,3})\s*(?:[xX](?![a-z])|[^\w\s(]|\s)*")]
    private static partial Regex CountPattern();

    // 양피지의 찢어진 끝을 잘못 읽은 기호와 숫자.
    [GeneratedRegex(@"(?:\s+[^\p{L}(]{1,3})+$|(?<=\)).*$")]
    private static partial Regex TrailingNoise();
}
