using System.Net;
using System.Text;
using Crew.Core.Kv;
using Xunit;

namespace Crew.Core.Tests;

public class KvClientTests
{
    /// <summary>Answers each request with the next reply, and keeps what was asked.</summary>
    private sealed class Fake(params Func<HttpRequestMessage, HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        private int _next;
        public List<(HttpRequestMessage Request, string Body)> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Asked.Add((request, body));
            if (_next >= replies.Length) throw new HttpRequestException("no more replies");
            return replies[_next++](request);
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode code, string body = "", string type = "application/json") =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, type) };

    private static KvClient Client(Fake fake, string? key = "okv_test") => new(new HttpClient(fake), new KvKey(key), "https://kv.example");

    [Fact]
    public void The_store_is_on_the_relay_server_named_once()
    {
        var clock = File.ReadAllText(Path.Combine(RepoRoot.Src("Crew.App"), "Services", "TeamsClock.cs"));
        Assert.Contains("DefaultKvUrl = DefaultChatRelayUrl.Replace(\"https://\", \"https://kv.\")", clock);
    }

    [Fact]
    public async Task Saves_and_reads_a_value_with_its_type()
    {
        var fake = new Fake(_ => new HttpResponseMessage(HttpStatusCode.NoContent), _ => Reply(HttpStatusCode.OK, "{\"n\":3}"));
        var kv = Client(fake);
        await kv.PutJsonAsync("user:1", new { n = 3 }, TimeSpan.FromMinutes(1));
        var back = await kv.GetAsync("user:1");

        var (put, body) = fake.Asked[0];
        Assert.Equal(HttpMethod.Put, put.Method);
        Assert.Equal("https://kv.example/v1/crew/user%3A1?ttl=60", put.RequestUri!.ToString());
        Assert.Equal("Bearer okv_test", put.Headers.Authorization!.ToString());
        Assert.Equal("application/json", put.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("{\"n\":3}", body);
        Assert.Equal("{\"n\":3}", back!.Text);
        Assert.StartsWith("application/json", back.ContentType);
    }

    [Fact]
    public async Task A_missing_key_is_null_and_delete_says_whether_it_was_there()
    {
        var fake = new Fake(_ => Reply(HttpStatusCode.NotFound, "{\"error\":\"not found\"}"), _ => new HttpResponseMessage(HttpStatusCode.NoContent), _ => Reply(HttpStatusCode.NotFound));
        var kv = Client(fake);
        Assert.Null(await kv.GetTextAsync("gone"));
        Assert.True(await kv.DeleteAsync("there"));
        Assert.False(await kv.DeleteAsync("gone"));
    }

    [Fact]
    public async Task Lists_page_by_page()
    {
        var fake = new Fake(
            _ => Reply(HttpStatusCode.OK, "{\"keys\":[{\"key\":\"a:1\",\"size\":2,\"content_type\":\"application/json\"},{\"key\":\"a:2\",\"size\":5}],\"next\":\"a:2\"}"),
            _ => Reply(HttpStatusCode.OK, "{\"keys\":[{\"key\":\"a:3\",\"size\":1}],\"next\":null}"));
        var keys = new List<string>();
        await foreach (var k in Client(fake).ListAllAsync("a:")) keys.Add(k);

        Assert.Equal(["a:1", "a:2", "a:3"], keys);
        Assert.Equal("https://kv.example/v1/crew?prefix=a%3A&limit=1000", fake.Asked[0].Request.RequestUri!.ToString());
        Assert.EndsWith("&after=a%3A2", fake.Asked[1].Request.RequestUri!.ToString());
    }

    [Fact]
    public async Task Errors_carry_the_servers_message_and_nothing_is_sent_without_a_key()
    {
        var refused = await Assert.ThrowsAsync<KvException>(() => Client(new Fake(_ => Reply(HttpStatusCode.Forbidden, "{\"error\":\"no access to crew\"}"))).GetAsync("x"));
        Assert.Equal(403, refused.Status);
        Assert.True(refused.Denied);
        Assert.Equal("no access to crew", refused.Message);

        var none = new Fake();
        var unset = await Assert.ThrowsAsync<KvException>(() => Client(none, key: null).GetAsync("x"));
        Assert.Equal(KvClient.NotConfigured, unset.Message);
        Assert.Empty(none.Asked);

        await Assert.ThrowsAsync<KvException>(() => Client(new Fake()).GetAsync(new string('k', 513)));
    }

    [Fact]
    public void Reads_events_and_keeps_the_last_id()
    {
        var r = new KvEventReader();
        KvEvent? Feed(params string[] lines)
        {
            KvEvent? last = null;
            foreach (var line in lines) last = r.Line(line);
            return last;
        }

        var ready = Feed("event: ready", "data: {}", "");
        Assert.Equal(KvEventKind.Ready, ready!.Kind);

        var put = Feed("id: 1798000540389-128", "event: put",
            "data: {\"key\":\"user:1\",\"size\":14,\"content_type\":\"application/json\",\"updated_at\":1798000667183,\"expires_at\":null}", "");
        Assert.Equal(new KvEvent(KvEventKind.Put, "user:1", 14, "application/json", DateTimeOffset.FromUnixTimeMilliseconds(1798000667183), null, "1798000540389-128"), put);

        Assert.Null(Feed(": a comment", "id:", "")); // the keep-alive: no event
        Assert.Equal("", r.LastId);
        Assert.Null(Feed("event: something-new", "data: {}", ""));
        Assert.Equal(KvEventKind.Expire, Feed("id: 9", "event: expire", "data: {\"key\":\"t\"}", "")!.Kind);
        Assert.Equal("9", r.LastId);
    }

    [Fact]
    public async Task A_listener_reconnects_with_the_last_id_and_stops_on_a_refused_key()
    {
        var fake = new Fake(
            _ => Reply(HttpStatusCode.OK, "event: ready\ndata: {}\n\nid: 7\nevent: put\ndata: {\"key\":\"a\"}\n\n", "text/event-stream"),
            _ => Reply(HttpStatusCode.Unauthorized, "{\"error\":\"key revoked\"}"));
        var watch = Client(fake).Watch("a");
        var seen = new List<KvEvent>();
        watch.Changed += seen.Add;

        var stopped = await Assert.ThrowsAsync<KvException>(() => watch.RunAsync(CancellationToken.None));

        Assert.Equal("key revoked", stopped.Message);
        Assert.Equal([KvEventKind.Ready, KvEventKind.Put], seen.Select(e => e.Kind));
        Assert.Equal("https://kv.example/v1/crew?watch=true&prefix=a", fake.Asked[0].Request.RequestUri!.ToString());
        Assert.False(fake.Asked[0].Request.Headers.Contains("Last-Event-ID"));
        Assert.Equal("7", fake.Asked[1].Request.Headers.GetValues("Last-Event-ID").Single());
        Assert.Equal("Bearer okv_test", fake.Asked[1].Request.Headers.Authorization!.ToString());
    }
}
