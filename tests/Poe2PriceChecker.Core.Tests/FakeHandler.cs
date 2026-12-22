using System.Net;
using System.Text;

namespace Poe2PriceChecker.Core.Tests;

/// <summary>정해 둔 응답을 돌려주는 가짜 HTTP 처리기. 받은 요청을 기록한다.</summary>
internal sealed class FakeHandler : HttpMessageHandler
{
    private readonly List<(Func<HttpRequestMessage, bool> Match, Func<HttpRequestMessage, HttpResponseMessage> Respond)> routes = [];

    public List<(HttpMethod Method, string Url, string? Body)> Requests { get; } = [];

    public FakeHandler On(HttpMethod method, string pathContains, string json, HttpStatusCode status = HttpStatusCode.OK, Action<HttpResponseMessage>? configure = null)
    {
        routes.Add((
            request => request.Method == method && request.RequestUri!.ToString().Contains(pathContains, StringComparison.Ordinal),
            _ =>
            {
                var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                configure?.Invoke(response);
                return response;
            }));
        return this;
    }

    /// <summary>본문에 bodyContains가 들어 있는 요청에만 답한다. 먼저 등록한 것이 먼저 맞춰진다.</summary>
    public FakeHandler OnBody(HttpMethod method, string pathContains, string bodyContains, string json)
    {
        routes.Add((
            request => request.Method == method
                && request.RequestUri!.ToString().Contains(pathContains, StringComparison.Ordinal)
                && request.Content is not null
                && request.Content.ReadAsStringAsync().GetAwaiter().GetResult().Contains(bodyContains, StringComparison.Ordinal),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.Method, request.RequestUri!.ToString(), body));
        foreach (var (match, respond) in routes)
        {
            if (match(request))
            {
                return respond(request);
            }
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
    }
}
