using System.Net;
using System.Text;

namespace Crew.Core.Tests.Fakes;

/// <summary>Answers each request with the next queued response and records the requests.</summary>
public class FakeHttpHandler : HttpMessageHandler
{
    private readonly Queue<(HttpStatusCode Status, string Body, (string Name, string Value)[] Headers)> _responses = new();
    public List<HttpRequestMessage> Requests { get; } = [];

    public FakeHttpHandler Respond(string body, HttpStatusCode status = HttpStatusCode.OK, params (string Name, string Value)[] headers)
    {
        _responses.Enqueue((status, body, headers));
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var (status, body, headers) = _responses.Dequeue();
        var resp = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (n, v) in headers) resp.Headers.TryAddWithoutValidation(n, v);
        return Task.FromResult(resp);
    }
}
