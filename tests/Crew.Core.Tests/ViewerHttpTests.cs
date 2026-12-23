using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Crew.Core.Handlers;

namespace Crew.Core.Tests;

public sealed class ViewerHttpTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-http-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static HttpCall? Parse(string json, out string? error) => ViewerHttp.Parse(JsonDocument.Parse(json).RootElement, out error);

    [Fact]
    public void A_request_is_read_from_the_page_and_odd_ones_are_refused()
    {
        var c = Parse("""
            {"method":"post","url":"https://api.example.com/v1/items?q=1","headers":[{"key":"Content-Type","value":"application/json"},
             {"key":"X-Bad:Name","value":"x"},{"key":"X-Two","value":"a\nb"}],"body":"{\"a\":1}","timeout":999999,"ssl":false}
            """, out var error)!;
        Assert.Null(error);
        Assert.Equal("POST", c.Method);
        Assert.Equal("https://api.example.com/v1/items?q=1", c.Url);
        Assert.Equal(["Content-Type", "X-Two"], c.Headers.Select(h => h.Key));
        Assert.Equal("a b", c.Headers[1].Value); // no header splitting
        Assert.Equal("{\"a\":1}", Encoding.UTF8.GetString(c.Body!));
        Assert.Equal(ViewerHttp.MaxTimeoutMs, c.TimeoutMs);
        Assert.False(c.VerifySsl);
        Assert.True(c.FollowRedirects);

        Assert.Null(Parse("""{"url":"file:///C:/secret.txt"}""", out error));
        Assert.Contains("isn't an http or https address", error);
        Assert.Null(Parse("""{"url":"{{baseUrl}}/users"}""", out error));
        Assert.Null(Parse("""{"method":"GET /x","url":"http://a.b"}""", out error));
        Assert.Equal("GET", Parse("""{"url":"http://a.b"}""", out _)!.Method);
    }

    [Fact]
    public void Content_headers_go_on_the_body()
    {
        var c = new HttpCall("POST", "http://a.b/", [new("Content-Type", "text/plain"), new("Accept", "application/json")], "hi"u8.ToArray());
        using var m = ViewerHttp.Build(c, new Uri(c.Url));
        Assert.Equal("text/plain", m.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("application/json", m.Headers.Accept.Single().MediaType);
        Assert.Equal("Crew", m.Headers.UserAgent.ToString());
    }

    [Fact]
    public async Task It_sends_follows_a_redirect_keeps_its_cookie_and_reads_the_answer()
    {
        using var server = new TinyServer(path => path switch
        {
            "/login" => "HTTP/1.1 302 Found\r\nLocation: /me\r\nSet-Cookie: sid=abc123; Path=/\r\nContent-Length: 0\r\n\r\n",
            "/me" => null, // answers with the request it got
            _ => "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n",
        });
        var outcome = await ViewerHttp.SendAsync(new HttpCall("POST", server.Url + "login", [new("Content-Type", "text/plain")], "secret"u8.ToArray()), CancellationToken.None);
        Assert.Null(outcome.Error);
        Assert.Equal(200, outcome.Status);
        Assert.Equal(server.Url + "me", outcome.Url);
        var echoed = Encoding.UTF8.GetString(Convert.FromBase64String(outcome.Body64));
        Assert.StartsWith("GET /me ", echoed); // a 302 after a POST goes on as a GET
        Assert.Contains("Cookie: sid=abc123", echoed);
        Assert.DoesNotContain("secret", echoed);
        Assert.Contains(outcome.Headers, h => h.Key == "Content-Type" && h.Value == "text/plain");
        Assert.False(outcome.Truncated);
    }

    [Fact]
    public async Task Nothing_listening_is_an_outcome_with_why_not_an_exception()
    {
        var port = TinyServer.FreePort();
        var outcome = await ViewerHttp.SendAsync(new HttpCall("GET", $"http://127.0.0.1:{port}/", [], null, TimeoutMs: 5000), CancellationToken.None);
        Assert.Equal(0, outcome.Status);
        Assert.False(string.IsNullOrEmpty(outcome.Error));
    }

    [Fact]
    public void Environments_are_found_beside_the_collection_and_above_it()
    {
        Directory.CreateDirectory(Path.Combine(_root, "api", "postman"));
        File.WriteAllText(Path.Combine(_root, "api", "postman", "dev.postman_environment.json"), "{\"name\":\"Dev\"}");
        File.WriteAllText(Path.Combine(_root, "api", "postman", "shop.postman_collection.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "prod.postman_environment.json"), "{\"name\":\"Prod\"}");
        File.WriteAllText(Path.Combine(_root, "workspace.postman_globals.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "other.json"), "{}");
        var found = ViewerHttp.Environments(_root, "api/postman/shop.postman_collection.json");
        Assert.Equal(["api/postman/dev.postman_environment.json", "prod.postman_environment.json", "workspace.postman_globals.json"], found.Select(f => f.Path));
        Assert.Equal("{\"name\":\"Dev\"}", found[0].Text);
    }

    /// <summary>A one-thread HTTP server on 127.0.0.1: answers each path with the given response, or echoes the request.</summary>
    private sealed class TinyServer : IDisposable
    {
        private readonly TcpListener _listener;
        public string Url { get; }

        public static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        public TinyServer(Func<string, string?> answer)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(); }
                    catch { return; }
                    using (client)
                    {
                        var stream = client.GetStream();
                        var buffer = new byte[16384];
                        var read = 0;
                        var text = "";
                        while (!text.Contains("\r\n\r\n") && (read = await stream.ReadAsync(buffer)) > 0) text += Encoding.ASCII.GetString(buffer, 0, read);
                        var head = text[..Math.Max(0, text.IndexOf("\r\n\r\n", StringComparison.Ordinal))];
                        var length = head.Split("\r\n").FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) is { } cl
                            ? int.Parse(cl[15..].Trim()) : 0;
                        while (Encoding.ASCII.GetByteCount(text) - head.Length - 4 < length && (read = await stream.ReadAsync(buffer)) > 0)
                            text += Encoding.ASCII.GetString(buffer, 0, read);
                        var path = head.Split(' ').ElementAtOrDefault(1) ?? "/";
                        var reply = answer(path) ?? $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {Encoding.UTF8.GetByteCount(text)}\r\nConnection: close\r\n\r\n{text}";
                        if (!reply.Contains("Connection:")) reply = reply.Replace("\r\n\r\n", "\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(Encoding.UTF8.GetBytes(reply));
                    }
                }
            });
        }

        public void Dispose() => _listener.Stop();
    }
}
