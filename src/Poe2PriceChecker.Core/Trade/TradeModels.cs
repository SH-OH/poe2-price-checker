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

/// <summary>요청 제한에 걸렸을 때. 몇 초 뒤에 다시 하면 되는지 알려 준다.</summary>
public sealed class RateLimitedException(TimeSpan retryAfter)
    : TradeApiException($"거래소 요청 제한에 걸렸습니다. {Math.Ceiling(retryAfter.TotalSeconds):0}초 뒤에 다시 시도하세요.")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}
