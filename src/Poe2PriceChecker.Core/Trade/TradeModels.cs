using System.Text.Json;
using System.Text.Json.Serialization;

namespace Poe2PriceChecker.Core.Trade;

public sealed class TradeLeague
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("realm")] public string? Realm { get; set; }
    [JsonPropertyName("text")] public string? Text { get; set; }

    public override string ToString() => Text ?? Id;
}

public sealed class SearchResponse
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("result")] public List<string> Result { get; set; } = [];
    [JsonPropertyName("total")] public int Total { get; set; }
}

public sealed class FetchResponse
{
    [JsonPropertyName("result")] public List<FetchResult?> Result { get; set; } = [];
}

public sealed class FetchResult
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("listing")] public Listing? Listing { get; set; }
    [JsonPropertyName("item")] public JsonElement Item { get; set; }

    /// <summary>팔렸거나 내려간 매물인지. 거래소는 이런 매물도 며칠 동안은 가격과 아이템까지 그대로 알려 준다.</summary>
    [JsonPropertyName("gone")] public bool Gone { get; set; }
}

public sealed class Listing
{
    [JsonPropertyName("indexed")] public DateTimeOffset? Indexed { get; set; }
    [JsonPropertyName("price")] public ListingPrice? Price { get; set; }
    [JsonPropertyName("account")] public TradeAccount? Account { get; set; }

    /// <summary>즉시 구입할 때 내는 골드. 즉시 구입 매물에만 있다.</summary>
    [JsonPropertyName("fee")] public double? GoldFee { get; set; }

    /// <summary>직접 거래할 때 판매자에게 보내는 귓속말.</summary>
    [JsonPropertyName("whisper")] public string? Whisper { get; set; }
}

public sealed class ListingPrice
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("amount")] public double Amount { get; set; }
    [JsonPropertyName("currency")] public string Currency { get; set; } = string.Empty;
}

public sealed class TradeAccount
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("lastCharacterName")] public string? LastCharacterName { get; set; }

    /// <summary>접속 정보. 접속해 있지 않으면 null이다. 거래소는 이때 null이나 false를 준다.</summary>
    [JsonPropertyName("online"), JsonConverter(typeof(OnlineStatusConverter))] public OnlineStatus? Online { get; set; }
}

public sealed class OnlineStatus
{
    [JsonPropertyName("status")] public string? Status { get; set; }
}

/// <summary>객체가 아닌 값(false)은 접속하지 않은 것으로 읽는다.</summary>
internal sealed class OnlineStatusConverter : JsonConverter<OnlineStatus>
{
    public override OnlineStatus? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            return JsonSerializer.Deserialize<OnlineStatus>(ref reader, options);
        }

        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, OnlineStatus value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, options);
}

/// <summary>환전(일괄 거래) 검색 결과. result는 id를 키로 한 객체다.</summary>
public sealed class ExchangeResponse
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("result")] public JsonElement Result { get; set; }

    /// <summary>result가 객체든 배열이든 결과 목록으로 꺼낸다.</summary>
    public IReadOnlyList<ExchangeResult> GetResults()
    {
        var list = new List<ExchangeResult>();
        IEnumerable<JsonElement> elements = Result.ValueKind switch
        {
            JsonValueKind.Object => Result.EnumerateObject().Select(property => property.Value),
            JsonValueKind.Array => Result.EnumerateArray(),
            _ => [],
        };

        foreach (var element in elements)
        {
            if (element.ValueKind == JsonValueKind.Object
                && element.Deserialize<ExchangeResult>() is { } result)
            {
                list.Add(result);
            }
        }

        return list;
    }
}

public sealed class ExchangeResult
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("listing")] public ExchangeListing? Listing { get; set; }
}

public sealed class ExchangeListing
{
    [JsonPropertyName("indexed")] public DateTimeOffset? Indexed { get; set; }
    [JsonPropertyName("account")] public TradeAccount? Account { get; set; }
    [JsonPropertyName("offers")] public List<ExchangeOffer> Offers { get; set; } = [];

    /// <summary>귓속말 틀. {0}에 살 물건, {1}에 낼 화폐가 들어간다.</summary>
    [JsonPropertyName("whisper")] public string? Whisper { get; set; }
}

public sealed class ExchangeOffer
{
    [JsonPropertyName("exchange")] public ExchangeSide? Exchange { get; set; }
    [JsonPropertyName("item")] public ExchangeSide? Item { get; set; }
}

public sealed class ExchangeSide
{
    [JsonPropertyName("currency")] public string? Currency { get; set; }
    [JsonPropertyName("amount")] public double Amount { get; set; }
    [JsonPropertyName("stock")] public int? Stock { get; set; }

    /// <summary>귓속말에 넣을 글 틀. {0}에 개수가 들어간다.</summary>
    [JsonPropertyName("whisper")] public string? Whisper { get; set; }
}

internal sealed class TradeErrorResponse
{
    [JsonPropertyName("error")] public TradeError? Error { get; set; }
}

internal sealed class TradeError
{
    [JsonPropertyName("code")] public int Code { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}

/// <summary>거래소 응답이 실패했을 때. 메시지는 화면에 그대로 보여 준다.</summary>
public class TradeApiException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 거래소가 로그인하지 않은 요청을 받지 않을 때. 2026-12-29에 카카오 화폐 거래소(묶음 매물)가 이렇게 답했다.
/// 거래소 로그인을 켜도 옵션이 많은 아이템 검색에만 쓰므로, 시세표에 있는 것은 poe.ninja 시세로 대신 보여 준다.
/// </summary>
public sealed class LoginRequiredException() : TradeApiException("거래소가 로그인 없이는 이 매물을 보여 주지 않습니다.");

/// <summary>
/// 거래소가 조건이 너무 많다고 거절할 때. 2026-12-30에 거래소가 로그인하지 않은 검색이 쓸 수 있는 조건 수를 크게 줄였다.
/// limit은 받는 점수(QueryCost)이고, 모르면 null이다. member는 로그인한 검색이 거절당했는지다.
/// </summary>
public sealed class QueryTooComplexException(int? limit = null, bool member = false) : TradeApiException(
    "조건이 많아 거래소가 받지 않았습니다. "
    + (member
        ? "로그인한 검색에도 조건 수 제한이 있습니다. 옵션이나 필터를 줄여 주세요."
        : limit is > 3
            ? $"로그인하지 않은 검색은 아이템 종류를 고르면 옵션 {limit - 2}개까지, 희귀도까지 고르면 {limit - 3}개까지만 받습니다. 옵션이나 필터를 줄여 주세요."
            : "옵션이나 필터를 줄여 주세요."))
{
    public bool Member { get; } = member;
}

/// <summary>요청 제한에 걸렸을 때. 몇 초 뒤에 다시 하면 되는지 알려 준다.</summary>
/// <param name="rule">다 쓴 규칙. 몇 시간짜리 긴 규칙이면 까닭을 알 수 있게 함께 적는다.</param>
public sealed class RateLimitedException(TimeSpan retryAfter, RateLimitRule? rule = null)
    : TradeApiException($"거래소에서 찾을 수 있는 횟수{(rule is { IsLong: true } ? $"({rule.PeriodSeconds / 3600}시간에 {rule.MaxHits}번)" : string.Empty)}를 다 썼습니다. {Describe(retryAfter)} 뒤에 다시 시도하세요.")
{
    public TimeSpan RetryAfter { get; } = retryAfter;

    /// <summary>"45초", "4분", "1시간 40분"처럼 남은 시간을 읽기 쉽게 쓴다.</summary>
    public static string Describe(TimeSpan time)
    {
        if (time < TimeSpan.FromMinutes(2))
        {
            return $"{Math.Max(1, Math.Ceiling(time.TotalSeconds)):0}초";
        }

        var minutes = (int)Math.Ceiling(time.TotalMinutes);
        return minutes < 60 ? $"{minutes}분" : minutes % 60 == 0 ? $"{minutes / 60}시간" : $"{minutes / 60}시간 {minutes % 60}분";
    }
}

/// <summary>
/// 요청 제한이 풀릴 때까지 기다렸다가 이어서 보내 달라는 뜻. 기다리는 동안 화면은 Left로 남은 시간을 보여 준다.
/// 이것을 주지 않은 요청은 3초 넘게 기다려야 하면 바로 RateLimitedException을 던진다.
/// </summary>
public sealed class RequestWait
{
    /// <summary>
    /// 이보다 오래 기다려야 하면 기다리지 않고 알린다. 가장 자주 닿는 규칙(5분에 30번)이 풀리는 시간보다 조금 길다.
    /// </summary>
    public static readonly TimeSpan Max = TimeSpan.FromMinutes(6);

    private readonly Lock gate = new();
    private DateTimeOffset? until;

    /// <summary>기다리는 중이면 다시 보낼 시각. 아니면 null.</summary>
    public DateTimeOffset? Until
    {
        get
        {
            lock (gate)
            {
                return until;
            }
        }

        internal set
        {
            lock (gate)
            {
                until = value;
            }
        }
    }

    /// <summary>기다리는 중이면 "3분 56초"처럼 쓴 남은 시간. 아니면 null.</summary>
    public string? LeftText(DateTimeOffset now)
    {
        if (Until is not { } at)
        {
            return null;
        }

        var seconds = Math.Max(1, (int)Math.Ceiling((at - now).TotalSeconds));
        return seconds < 60 ? $"{seconds}초" : $"{seconds / 60}분 {seconds % 60}초";
    }
}
