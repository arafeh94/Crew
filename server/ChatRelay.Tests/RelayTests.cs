using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Crew.ChatRelay;
using Crew.Core.Teams;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Crew.ChatRelay.Tests;

/// <summary>Signs in by token text: "user-a" is A, "user-b" is B; anything else is refused. Counts the checks.</summary>
internal sealed class FakeAuth(TimeProvider time) : IRelayAuth
{
    private int _checks;
    public int Checks => Volatile.Read(ref _checks);

    public Task<AuthResult> CheckAsync(string? token, CancellationToken ct)
    {
        Interlocked.Increment(ref _checks);
        return Task.FromResult(token switch
        {
            "user-a" => new AuthResult(new RelayUser(RelayTests.A, RelayTests.Tenant, time.GetUtcNow().AddHours(1))),
            "user-b" => new AuthResult(new RelayUser(RelayTests.B, RelayTests.Tenant, time.GetUtcNow().AddHours(1))),
            _ => new AuthResult(null, "bad token"),
        });
    }
}

/// <summary>The log lines written, with their category and level.</summary>
internal sealed class ListLogs : ILoggerProvider
{
    public ConcurrentQueue<(string Category, LogLevel Level, string Text)> Lines { get; } = new();
    public ILogger CreateLogger(string category) => new One(this, category);
    public void Dispose() { }

    private sealed class One(ListLogs logs, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) =>
            logs.Lines.Enqueue((category, level, format(state, ex)));
    }
}

public sealed class RelayTests : IAsyncLifetime
{
    public const string Tenant = "ea36d13d-5fd1-4ef6-aaf9-89432bb3ca56";
    public const string Client = "240fe9bc-d3db-43fb-b3d0-8a51bb557876";
    public const string A = "8ea0e38b-efb3-4757-924a-5f94061cf8c2";
    public const string B = "d74fc2ed-cb0e-4288-a219-b5c71abaf2aa";
    private const string Chat = "19:8ea0e38b-efb3-4757-924a-5f94061cf8c2_d74fc2ed-cb0e-4288-a219-b5c71abaf2aa@unq.gbl.spaces";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
    private readonly ListLogs _logs = new();
    private FakeAuth _auth = null!;
    private WebApplication _app = null!;
    private TestServer _server = null!;
    private HttpClient _http = null!;

    public Task InitializeAsync() => StartAsync();

    public async Task DisposeAsync() => await _app.DisposeAsync();

    /// <summary>A relay on a test server, with the tests' settings and <paramref name="settings"/> over them.</summary>
    private async Task StartAsync(params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["ChatRelay:TenantId"] = Tenant;
        builder.Configuration["ChatRelay:ClientId"] = Client;
        builder.Configuration["ChatRelay:MaxSocketsPerUser"] = "2";
        builder.Configuration["ChatRelay:MaxBodyBytes"] = "8192";
        foreach (var (key, value) in settings) builder.Configuration["ChatRelay:" + key] = value;
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton<IRelayAuth>(_auth = new FakeAuth(_time));
        builder.Logging.SetMinimumLevel(LogLevel.Debug).AddProvider(_logs);
        RelayApp.Configure(builder);
        _app = builder.Build();
        RelayApp.Map(_app);
        await _app.StartAsync();
        _server = _app.GetTestServer();
        _http = _server.CreateClient();
    }

    private async Task RestartAsync(params (string Key, string Value)[] settings)
    {
        await _app.DisposeAsync();
        await StartAsync(settings);
    }

    private RelayHub Hub => _app.Services.GetRequiredService<RelayHub>();

    private async Task<WebSocket> ConnectAsync(string token, string? from = null)
    {
        var client = _server.CreateWebSocketClient();
        client.ConfigureRequest = r =>
        {
            r.Headers.Authorization = "Bearer " + token;
            if (from is not null) r.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse(from);
        };
        return await client.ConnectAsync(new Uri(_server.BaseAddress, ChatRelayWire.ListenPath), CancellationToken.None);
    }

    private static async Task<ChatRelayWire.Frame> NextAsync(WebSocket ws)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var text = await ChatRelayWire.ReceiveAsync(ws, limit.Token);
        Assert.NotNull(text);
        return ChatRelayWire.Read(text!)!;
    }

    private static async Task<ChatRelayWire.Frame> SayAsync(WebSocket ws, string frame)
    {
        await ChatRelayWire.SendAsync(ws, frame, CancellationToken.None);
        return await NextAsync(ws);
    }

    private static string Notice(string subscription, string clientState, string resource = $"chats('{Chat}')/messages('1612289765949')",
        string tenant = Tenant, string change = "created") =>
        $$"""
        {"value":[{"id":"lsgTZMr9KwAAA","subscriptionId":"{{subscription}}","subscriptionExpirationDateTime":"2026-12-24T09:00:00Z",
          "clientState":"{{clientState}}","changeType":"{{change}}","resource":"{{resource}}","tenantId":"{{tenant}}",
          "resourceData":{"@odata.type":"#Microsoft.Graph.chatMessage","@odata.id":"{{resource}}","id":"1612289765949"} }]}
        """;

    private Task<HttpResponseMessage> PostAsync(string path, string body) =>
        _http.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));

    /// <summary>A post that comes in from <paramref name="peer"/> (the connection's address), with an X-Forwarded-For.</summary>
    private Task<HttpContext> PostFromAsync(string peer, string? forwardedFor, string body = """{"value":[]}""") =>
        _server.SendAsync(ctx =>
        {
            ctx.Request.Method = "POST";
            ctx.Request.Path = ChatRelayWire.NotifyPath;
            ctx.Request.ContentType = "application/json";
            ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(peer);
            if (forwardedFor is not null) ctx.Request.Headers["X-Forwarded-For"] = forwardedFor;
        });

    private IReadOnlyList<(string Category, LogLevel Level, string Text)> GraphLines() => Lines("ChatRelay.Graph");

    private IReadOnlyList<(string Category, LogLevel Level, string Text)> Lines(string category) =>
        _logs.Lines.Where(l => l.Category == category).ToList();

    /// <summary>A plain GET of /listen from <paramref name="peer"/> (no upgrade): the connect limits still apply to it.</summary>
    private Task<HttpContext> ListenFromAsync(string peer) =>
        _server.SendAsync(ctx =>
        {
            ctx.Request.Method = "GET";
            ctx.Request.Path = ChatRelayWire.ListenPath;
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        });

    [Theory]
    [InlineData(ChatRelayWire.NotifyPath)]
    [InlineData(ChatRelayWire.LifecyclePath)]
    public async Task Graphs_validation_request_gets_its_token_back_as_plain_text_decoded(string path)
    {
        var response = await _http.PostAsync(path + "?validationToken=Validation%3A%20Testing%20client%20application%20reachability", new StringContent(""));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("Validation: Testing client application reachability", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_notice_goes_to_every_socket_of_the_subscriptions_owner_with_the_chat_and_never_the_client_state()
    {
        using var first = await ConnectAsync("user-a");
        using var second = await ConnectAsync("user-a");
        Assert.Equal("ready", (await SayAsync(first, ChatRelayWire.Hello([new("sub-1", ChatRelayWire.Hash("secret-1"))]))).Type);

        var response = await PostAsync(ChatRelayWire.NotifyPath, Notice("sub-1", "secret-1"));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        foreach (var ws in new[] { first, second }) // the same person's other Crew hears it too
        {
            var frame = await NextAsync(ws);
            Assert.Equal("notice", frame.Type);
            Assert.Equal(new ChatRelayWire.Notice("sub-1", Chat, "created", null), frame.Notice);
        }
    }

    [Fact]
    public async Task A_notice_with_the_wrong_client_state_from_another_tenant_or_for_no_one_known_reaches_nobody()
    {
        using var a = await ConnectAsync("user-a");
        using var b = await ConnectAsync("user-b");
        await SayAsync(a, ChatRelayWire.Hello([new("sub-a", ChatRelayWire.Hash("secret-a"))]));
        await SayAsync(b, ChatRelayWire.Hello([new("sub-b", ChatRelayWire.Hash("secret-b"))]));

        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(ChatRelayWire.NotifyPath, Notice("sub-a", "guessed"))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(ChatRelayWire.NotifyPath, Notice("sub-a", "secret-a", tenant: "11111111-2222-3333-4444-555555555555"))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(ChatRelayWire.NotifyPath, Notice("sub-z", "secret-a"))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(ChatRelayWire.NotifyPath, Notice("sub-a", "secret-a"))).StatusCode);

        // A gets only the good one; B, on the same relay, nothing of A's.
        Assert.Equal("sub-a", (await NextAsync(a)).Notice!.SubscriptionId);
        Assert.Equal("pong", (await SayAsync(a, ChatRelayWire.Ping())).Type);
        Assert.Equal("pong", (await SayAsync(b, ChatRelayWire.Ping())).Type);
    }

    [Fact]
    public async Task Someone_who_registers_anothers_subscription_id_first_cant_block_its_owner_nor_hear_it()
    {
        using var a = await ConnectAsync("user-a");
        using var b = await ConnectAsync("user-b");
        // B learnt A's subscription id and registers it first, with a clientState of B's own.
        Assert.Equal("ready", (await SayAsync(b, ChatRelayWire.Hello([new("sub-a", ChatRelayWire.Hash("mine now"))]))).Type);

        Assert.Equal("ready", (await SayAsync(a, ChatRelayWire.Hello([new("sub-a", ChatRelayWire.Hash("secret-a"))]))).Type);
        await PostAsync(ChatRelayWire.NotifyPath, Notice("sub-a", "secret-a"));

        Assert.Equal(new ChatRelayWire.Notice("sub-a", Chat, "created", null), (await NextAsync(a)).Notice);
        Assert.Equal("pong", (await SayAsync(b, ChatRelayWire.Ping())).Type); // nothing for B before the pong
        Assert.Equal(2, Hub.Subscriptions); // one registration each
    }

    [Fact]
    public async Task Lifecycle_events_reach_the_owner_with_no_chat()
    {
        using var a = await ConnectAsync("user-a");
        await SayAsync(a, ChatRelayWire.Hello([new("sub-1", ChatRelayWire.Hash("secret-1"))]));

        await PostAsync(ChatRelayWire.LifecyclePath, $$"""
            {"value":[{"subscriptionId":"sub-1","subscriptionExpirationDateTime":"2026-12-24T09:00:00Z","tenantId":"{{Tenant}}",
              "clientState":"secret-1","lifecycleEvent":"reauthorizationRequired"}]}
            """);

        Assert.Equal(new ChatRelayWire.Notice("sub-1", null, null, "reauthorizationRequired"), (await NextAsync(a)).Notice);
    }

    [Fact]
    public async Task A_notice_for_someone_offline_is_dropped_and_their_registration_still_routes_to_their_other_crew()
    {
        using (var first = await ConnectAsync("user-a"))
        {
            await SayAsync(first, ChatRelayWire.Hello([new("sub-1", ChatRelayWire.Hash("secret-1"))]));
            await first.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        await WaitAsync(() => Hub.Sockets == 0);
        Assert.Equal((RelayHub.Outcome.Offline, 0), Hub.Deliver(new GraphNotice("sub-1", "secret-1", Tenant, "created", $"chats('{Chat}')/messages('1')", null)));

        using var other = await ConnectAsync("user-a"); // the person's other PC, which registered nothing yet
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(ChatRelayWire.NotifyPath, Notice("sub-1", "secret-1"))).StatusCode);
        Assert.Equal(Chat, (await NextAsync(other)).Notice!.ChatId);
    }

    [Fact]
    public async Task Sockets_need_a_good_sign_in_and_each_person_has_a_limit()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("forged"));
        using var one = await ConnectAsync("user-a");
        using var two = await ConnectAsync("user-a");
        var third = await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("user-a"));
        Assert.Contains("429", third.Message);
        using var b = await ConnectAsync("user-b"); // others aren't held up
        Assert.Equal("pong", (await SayAsync(b, ChatRelayWire.Ping())).Type);
    }

    [Fact]
    public async Task A_fresh_token_of_someone_else_closes_the_socket()
    {
        using var a = await ConnectAsync("user-a");
        await ChatRelayWire.SendAsync(a, ChatRelayWire.TokenFrame("user-b"), CancellationToken.None);

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.Null(await ChatRelayWire.ReceiveAsync(a, limit.Token));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, a.CloseStatus);
    }

    [Fact]
    public async Task A_socket_open_for_its_longest_is_closed_asking_crew_to_reconnect_whatever_its_sign_in_says()
    {
        using var a = await ConnectAsync("user-a");
        Assert.Equal("ready", (await SayAsync(a, ChatRelayWire.Hello([new("sub-1", ChatRelayWire.Hash("secret-1"))]))).Type);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var reading = ChatRelayWire.ReceiveAsync(a, limit.Token);

        _time.Advance(TimeSpan.FromMinutes(new RelayOptions().MaxSocketMinutes)); // its sign-in ran out long before too
        for (var i = 0; i < 100 && !reading.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(20);
        }

        Assert.Null(await reading);
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, a.CloseStatus);
        Assert.True(ChatRelayWire.AsksToReconnect(a));
        await WaitAsync(() => Hub.Sockets == 0);
    }

    [Fact]
    public async Task A_socket_may_say_hello_only_so_often()
    {
        await RestartAsync(("HellosPerMinute", "2"));
        using var a = await ConnectAsync("user-a");
        var hello = ChatRelayWire.Hello([new("sub-1", ChatRelayWire.Hash("secret-1"))]);

        Assert.Equal("ready", (await SayAsync(a, hello)).Type);
        Assert.Equal("ready", (await SayAsync(a, hello)).Type);
        Assert.Equal("error", (await SayAsync(a, hello)).Type);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("ready", (await SayAsync(a, hello)).Type);
    }

    [Fact]
    public async Task A_flood_of_made_up_notices_is_read_up_to_the_cap_and_logged_as_one_debug_line()
    {
        await RestartAsync(("MaxNoticesPerPost", "5"));
        var flood = """{"value":[""" + string.Join(",", Enumerable.Repeat("""{"subscriptionId":"a"}""", 200)) + "]}";

        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(ChatRelayWire.NotifyPath, flood)).StatusCode);

        var line = Assert.Single(GraphLines());
        Assert.Equal(LogLevel.Debug, line.Level);
        Assert.Contains("5 notice(s) (more left unread)", line.Text);
        Assert.Contains("5 unknown", line.Text);

        // Something delivered is worth an Information line: one for the post.
        using var a = await ConnectAsync("user-a");
        await SayAsync(a, ChatRelayWire.Hello([new("sub-1", ChatRelayWire.Hash("secret-1"))]));
        await PostAsync(ChatRelayWire.NotifyPath, Notice("sub-1", "secret-1"));
        Assert.Equal("notice", (await NextAsync(a)).Type);
        var delivered = GraphLines()[1];
        Assert.Equal(LogLevel.Information, delivered.Level);
        Assert.Contains("1 delivered to 1 socket(s)", delivered.Text);
        Assert.Equal(2, GraphLines().Count);
        Assert.DoesNotContain(_logs.Lines, l => l.Text.Contains(A, StringComparison.OrdinalIgnoreCase) || l.Text.Contains(Chat)); // no ids
    }

    [Fact]
    public async Task Graphs_posts_are_limited_per_client_and_only_the_local_proxy_may_say_who_the_client_is()
    {
        await RestartAsync(("GraphPostsPerMinute", "2"));
        async Task<int> Post(string peer, string? forwardedFor) => (await PostFromAsync(peer, forwardedFor)).Response.StatusCode;

        // Through Caddy on this machine: each client has its own limit.
        Assert.Equal(202, await Post("127.0.0.1", "203.0.113.1"));
        Assert.Equal(202, await Post("127.0.0.1", "203.0.113.1"));
        var refused = await PostFromAsync("127.0.0.1", "203.0.113.1");
        Assert.Equal(429, refused.Response.StatusCode);
        Assert.True(int.Parse(refused.Response.Headers.RetryAfter!) > 0);
        Assert.Equal(202, await Post("127.0.0.1", "203.0.113.2")); // another client through the same proxy
        Assert.Equal(429, await Post("::1", "203.0.113.1")); // the first client again, through the proxy's IPv6 side

        // From anywhere else X-Forwarded-For is ignored: a new one each time doesn't make a new client.
        Assert.Equal(202, await Post("198.51.100.7", "203.0.113.3"));
        Assert.Equal(202, await Post("198.51.100.7", "203.0.113.4"));
        Assert.Equal(429, await Post("198.51.100.7", "203.0.113.5"));
    }

    [Fact]
    public async Task Socket_connects_are_limited_per_client_signed_in_or_not()
    {
        await RestartAsync(("ConnectsPerMinute", "3"));

        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("forged")); // refused, and it counts
        using var a = await ConnectAsync("user-a");
        using var b = await ConnectAsync("user-b");
        var fourth = await _http.GetAsync(ChatRelayWire.ListenPath);

        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
        Assert.NotNull(fourth.Headers.RetryAfter); // Crew tells this apart from "too many Crew windows"
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(ChatRelayWire.NotifyPath, """{"value":[]}""")).StatusCode); // Graph's limit is its own
    }

    [Fact]
    public async Task Refused_graph_posts_leave_one_line_a_minute_with_their_count_and_no_address()
    {
        await RestartAsync(("GraphPostsPerMinute", "2"));
        for (var i = 0; i < 5; i++) await PostFromAsync("127.0.0.1", "203.0.113.1");
        Assert.Empty(Lines("ChatRelay.Refused")); // nothing per refusal

        _time.Advance(RelayTally.Every);

        var line = Assert.Single(Lines("ChatRelay.Refused"));
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Contains("3 Graph post(s) over the per-address limit", line.Text);
        Assert.Contains("0 over the per-address limit, 0 over the cap", line.Text); // sockets: none
        Assert.DoesNotContain(_logs.Lines, l => l.Text.Contains("203.0.113"));

        _time.Advance(RelayTally.Every); // a quiet minute: no line
        Assert.Single(Lines("ChatRelay.Refused"));
        await PostFromAsync("127.0.0.1", "203.0.113.1");
        _time.Advance(RelayTally.Every);
        Assert.Contains("1 Graph post(s)", Lines("ChatRelay.Refused")[1].Text); // counted again from 0
    }

    [Fact]
    public async Task A_refused_socket_is_a_debug_line_and_counts_in_the_minutes_line()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("forged"));
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(""));

        var listen = Lines("ChatRelay.Listen");
        Assert.Equal(2, listen.Count(l => l.Level == LogLevel.Debug && l.Text.StartsWith("socket refused")));
        Assert.DoesNotContain(listen, l => l.Level >= LogLevel.Warning);

        _time.Advance(RelayTally.Every);
        var line = Assert.Single(Lines("ChatRelay.Refused"));
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Contains("2 without a good sign-in", line.Text);
    }

    [Fact]
    public async Task Past_the_cap_on_refused_connects_every_connect_waits_out_the_minute_before_its_token_is_read()
    {
        await RestartAsync(("ConnectsPerMinute", "2"), ("RefusedConnectsPerMinute", "3"));
        // Forged tokens from three addresses (three /64s of one /48, say), each within its own limit.
        foreach (var from in new[] { "2001:db8:1:1::1", "2001:db8:1:2::1", "2001:db8:1:3::1" })
            await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("forged", from));
        Assert.Equal(3, _auth.Checks);

        // Spent: a fourth address, even with a good sign-in, waits out the minute; its token isn't read.
        var turned = await ListenFromAsync("2001:db8:1:4::1");
        Assert.Equal(429, turned.Response.StatusCode);
        Assert.Equal("60", turned.Response.Headers.RetryAfter.ToString());
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("user-a", "198.51.100.7"));
        Assert.Contains("429", refused.Message);
        Assert.Equal(3, _auth.Checks);
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(ChatRelayWire.NotifyPath, """{"value":[]}""")).StatusCode); // Graph isn't held up

        _time.Advance(RelayTally.Every);
        var line = Assert.Single(Lines("ChatRelay.Refused"));
        Assert.Contains("2 over the cap on refused connects, 3 without a good sign-in", line.Text);
        Assert.DoesNotContain(_logs.Lines, l => l.Text.Contains("2001:db8") || l.Text.Contains("198.51.100"));

        // The next minute: signed-in connects go through again (and never take from the cap).
        using var a = await ConnectAsync("user-a", "198.51.100.7");
        using var b = await ConnectAsync("user-b", "198.51.100.8");
        Assert.Equal("pong", (await SayAsync(a, ChatRelayWire.Ping())).Type);
        Assert.Equal(400, (await ListenFromAsync("2001:db8:1:4::1")).Response.StatusCode); // "WebSocket only.": past the limits
    }

    [Fact]
    public void Kestrel_takes_a_limited_number_of_connections_and_body_size()
    {
        var kestrel = _app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        Assert.Equal(new RelayOptions().MaxConnections, kestrel.Limits.MaxConcurrentConnections);
        Assert.Equal(8192, kestrel.Limits.MaxRequestBodySize);
        Assert.False(kestrel.AddServerHeader);
    }

    [Fact]
    public async Task Kestrel_doesnt_name_itself_and_health_still_gives_the_build()
    {
        // A real Kestrel on a loopback port (the test server sends no Server header of its own, so it can't tell).
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["ChatRelay:TenantId"] = Tenant;
        builder.Configuration["ChatRelay:ClientId"] = Client;
        builder.Services.AddSingleton<IRelayAuth>(new FakeAuth(_time));
        RelayApp.Configure(builder);
        await using var app = builder.Build();
        RelayApp.Map(app);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        using var health = await http.GetAsync(ChatRelayWire.HealthPath);

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Empty(health.Headers.Server);
        Assert.False(health.Headers.Contains("Server"));
        Assert.Contains($"\"version\":\"{RelayApp.Version}\"", await health.Content.ReadAsStringAsync());
        await app.StopAsync();
    }

    [Fact]
    public async Task Health_says_only_what_it_is_unless_details_are_on_and_too_big_or_broken_posts_are_refused()
    {
        var health = await _http.GetStringAsync(ChatRelayWire.HealthPath);
        Assert.Contains($"\"service\":\"{ChatRelayWire.Service}\"", health);
        Assert.Contains("\"status\":\"ok\"", health);
        Assert.Contains($"\"version\":\"{RelayApp.Version}\"", health);
        Assert.DoesNotContain("sockets", health);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await PostAsync(ChatRelayWire.NotifyPath, new string('x', 9000))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(ChatRelayWire.NotifyPath, "not json")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync(ChatRelayWire.ListenPath)).StatusCode);

        await RestartAsync(("HealthDetails", "true"));
        using var a = await ConnectAsync("user-a");
        Assert.Contains("\"sockets\":1", await _http.GetStringAsync(ChatRelayWire.HealthPath));
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(25);
        Assert.True(done());
    }
}

public sealed class RelayHubTests
{
    private const string Tenant = RelayTests.Tenant;
    private static readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));

    private static RelayHub Hub(int maxSubs = 10) => new(new RelayOptions { TenantId = Tenant, ClientId = RelayTests.Client, MaxSubscriptionsPerUser = maxSubs }, Time);

    private static GraphNotice Change(string subscription, string clientState) =>
        new(subscription, clientState, Tenant, "created", "chats('19:a')/messages('1')", null);

    [Fact]
    public void Registrations_need_valid_hashes_and_run_out_after_three_days()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        using var hub = new RelayHub(new RelayOptions { TenantId = Tenant, ClientId = RelayTests.Client }, time);
        var (l, _) = hub.Open("user-a", time.GetUtcNow().AddHours(1));

        Assert.NotNull(hub.Register(l!, [new("sub-1", "not a hash")]));
        Assert.Null(hub.Register(l!, [new("sub-1", ChatRelayWire.Hash("s"))]));
        Assert.Equal(RelayHub.Outcome.Delivered, hub.Deliver(Change("sub-1", "s")).Outcome);

        time.Advance(RelayHub.KeepFor + TimeSpan.FromMinutes(1));
        Assert.Equal(RelayHub.Outcome.Unknown, hub.Deliver(Change("sub-1", "s")).Outcome);
    }

    [Fact]
    public void Registrations_that_ran_out_are_let_go_on_a_timer_with_no_hello_needed()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        using var hub = new RelayHub(new RelayOptions { TenantId = Tenant, ClientId = RelayTests.Client }, time);
        var (a, _) = hub.Open("user-a", time.GetUtcNow().AddHours(1));
        var (b, _) = hub.Open("user-b", time.GetUtcNow().AddHours(1));
        hub.Register(a!, [new("sub-a", ChatRelayWire.Hash("1"))]);
        hub.Register(b!, [new("sub-b", ChatRelayWire.Hash("2"))]);
        hub.Close(b!); // B gone: its registration stays for B's other Crew, until it runs out

        time.Advance(RelayHub.KeepFor - TimeSpan.FromMinutes(30));
        Assert.Equal(2, hub.Subscriptions);
        time.Advance(TimeSpan.FromMinutes(30) + RelayHub.PruneEvery);

        Assert.Equal(0, hub.Subscriptions);
        Assert.Equal(1, hub.Users); // A still has a socket open
    }

    [Fact]
    public void A_person_keeps_their_newest_subscriptions_past_the_limit()
    {
        var hub = Hub(maxSubs: 2);
        var (l, _) = hub.Open("user-a", Time.GetUtcNow().AddHours(1));
        hub.Register(l!, [new("old", ChatRelayWire.Hash("1"))]);
        Time.Advance(TimeSpan.FromMinutes(1));
        hub.Register(l!, [new("mid", ChatRelayWire.Hash("2"))]);
        Time.Advance(TimeSpan.FromMinutes(1));
        hub.Register(l!, [new("new", ChatRelayWire.Hash("3"))]);

        Assert.Equal(2, hub.Subscriptions);
        Assert.Equal(RelayHub.Outcome.Unknown, hub.Deliver(new GraphNotice("old", "1", Tenant, "created", null, null)).Outcome);
        Assert.Equal(RelayHub.Outcome.Delivered, hub.Deliver(new GraphNotice("new", "3", Tenant, "created", null, null)).Outcome);
        Assert.Equal("Too many subscriptions.", hub.Register(l!, [new("a", ChatRelayWire.Hash("a")), new("b", ChatRelayWire.Hash("b")), new("c", ChatRelayWire.Hash("c"))]));
    }

    [Fact]
    public void The_same_subscription_id_registered_by_two_people_reaches_only_the_one_whose_client_state_matches()
    {
        using var hub = Hub();
        var (a, _) = hub.Open("user-a", Time.GetUtcNow().AddHours(1));
        var (b, _) = hub.Open("user-b", Time.GetUtcNow().AddHours(1));
        Assert.Null(hub.Register(b!, [new("sub-a", ChatRelayWire.Hash("bs guess"))])); // first, and not refused…
        Assert.Null(hub.Register(a!, [new("sub-a", ChatRelayWire.Hash("as secret"))])); // …nor is the owner after

        Assert.Equal((RelayHub.Outcome.Delivered, 1), hub.Deliver(Change("sub-a", "as secret")));
        Assert.True(a!.Outbox.Reader.TryRead(out _));
        Assert.False(b!.Outbox.Reader.TryRead(out _));
        Assert.Equal(RelayHub.Outcome.WrongClientState, hub.Deliver(Change("sub-a", "someone else's")).Outcome);

        hub.Close(a);
        Assert.Equal(RelayHub.Outcome.Offline, hub.Deliver(Change("sub-a", "as secret")).Outcome);
    }

    [Fact]
    public void People_show_in_the_log_by_a_name_stable_for_the_run_that_cant_be_traced_back()
    {
        using var hub = Hub();
        using var other = Hub(); // another run

        var name = hub.LogName(RelayTests.A);

        Assert.Matches("^[0-9a-f]{8}$", name);
        Assert.Equal(name, hub.LogName(RelayTests.A));
        Assert.NotEqual(name, hub.LogName(RelayTests.B));
        Assert.NotEqual(name, other.LogName(RelayTests.A));
        Assert.False(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(RelayTests.A))).StartsWith(name, StringComparison.OrdinalIgnoreCase)); // not a plain hash
        Assert.Equal(name, hub.Open(RelayTests.A, Time.GetUtcNow().AddHours(1)).Listener!.LogName);
    }

    [Fact]
    public void Graphs_post_reads_changes_and_lifecycle_events_and_skips_what_isnt_a_notice()
    {
        var post = GraphNotices.Parse("""
            {"validationTokens":["x"],"value":[
              {"subscriptionId":"s","clientState":"c","tenantId":"t","changeType":"updated","resource":"chats('19:abc@thread.v2')/messages('17')"},
              {"subscriptionId":"s","clientState":"c","tenantId":"t","lifecycleEvent":"subscriptionRemoved","extra":{"deep":[1,2,{"x":null}]}},
              {"subscriptionId":"s","clientState":"c","changeType":"created","resourceData":{"id":"1","@odata.id":"chats('19:d@thread.v2')/messages('1')"}},
              {"clientState":"no subscription"},
              {"subscriptionId":7},
              "not an object"
            ]}
            """)!;

        Assert.False(post.Capped);
        Assert.Equal(3, post.Notices.Count);
        Assert.Equal(new ChatRelayWire.Notice("s", "19:abc@thread.v2", "updated", null), post.Notices[0].ForCrew());
        Assert.Equal(new ChatRelayWire.Notice("s", null, null, "subscriptionRemoved"), post.Notices[1].ForCrew());
        Assert.Equal("19:d@thread.v2", post.Notices[2].ForCrew().ChatId);
        Assert.Null(GraphNotices.Parse("[]"));
        Assert.Null(GraphNotices.Parse("""{"value":{}}"""));
        Assert.Null(GraphNotices.Parse("""{"other":[]}"""));
        Assert.Null(GraphNotices.Parse("""{"value":[{"subscriptionId":"s" """));
        Assert.Null(GraphNotices.Parse([.. """{"value":[{"subscriptionId":" """u8.ToArray()[..^1], 0xC3, 0x28, .. "\"}]}"u8.ToArray()])); // not UTF-8
        Assert.Null(GraphNotices.ValidationToken(["a", "b"]));
        Assert.Null(GraphNotices.ValidationToken([new string('x', GraphNotices.MaxValidationToken + 1)]));
    }

    [Fact]
    public void A_post_is_read_up_to_the_cap_and_no_further()
    {
        var items = string.Join(",", Enumerable.Range(0, 10).Select(i => $$"""{"subscriptionId":"s{{i}}"}"""));

        var post = GraphNotices.Parse("""{"value":[""" + items + """,{"broken":]}""", max: 4)!; // what's past the cap isn't even read

        Assert.True(post.Capped);
        Assert.Equal(["s0", "s1", "s2", "s3"], post.Notices.Select(n => n.SubscriptionId));
        Assert.False(GraphNotices.Parse("""{"value":[""" + items + "]}", max: 10)!.Capped);
    }
}

public sealed class RelayOptionsTests
{
    [Fact]
    public void The_settings_need_the_tenant_and_crews_app_registration()
    {
        Assert.NotNull(new RelayOptions().Problem());
        Assert.NotNull(new RelayOptions { TenantId = RelayTests.Tenant }.Problem());
        Assert.Null(new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client }.Problem());
        Assert.Equal($"api://{RelayTests.Client}", new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client }.Audience2);
    }

    [Fact]
    public void Extra_apps_and_proxies_must_be_ids_and_addresses_and_limits_can_be_too_small()
    {
        RelayOptions Good() => new() { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client };

        Assert.NotNull(new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client, AllowedClientIds = "not-a-guid" }.Problem());
        Assert.NotNull(new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client, TrustedProxies = "caddy" }.Problem());
        Assert.NotNull(new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client, MaxSocketMinutes = 1 }.Problem());
        Assert.NotNull(new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client, MaxNoticesPerPost = 0 }.Problem());
        Assert.NotNull(new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client, RefusedConnectsPerMinute = 0 }.Problem());
        Assert.Contains("RefusedConnectsPerMinute", new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client, RefusedConnectsPerMinute = 119 }.Problem());
        Assert.Null(new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client, ConnectsPerMinute = 10, RefusedConnectsPerMinute = 10 }.Problem());
        var extra = new RelayOptions { TenantId = RelayTests.Tenant, ClientId = RelayTests.Client, AllowedClientIds = "11111111-2222-3333-4444-555555555555, 66666666-7777-8888-9999-000000000000" };
        Assert.Null(extra.Problem());
        Assert.Equal(3, extra.ClientIds.Count);
        Assert.Equal([IPAddress.Loopback, IPAddress.IPv6Loopback], Good().Proxies()!);
        Assert.Equal(256 * 1024, Good().MaxBodyBytes);
        Assert.False(Good().HealthDetails);
        Assert.Equal(10 * Good().ConnectsPerMinute, Good().RefusedConnectsPerMinute);
    }

    [Fact]
    public void A_clients_limit_is_its_ipv4_address_or_its_ipv6_64()
    {
        string Key(string ip) => RelayApp.ClientKey(IPAddress.Parse(ip));

        Assert.Equal("203.0.113.9", Key("203.0.113.9"));
        Assert.Equal("203.0.113.9", Key("::ffff:203.0.113.9"));
        Assert.Equal(Key("2001:db8:1:2::1"), Key("2001:db8:1:2:ffff:ffff:ffff:9"));
        Assert.NotEqual(Key("2001:db8:1:2::1"), Key("2001:db8:1:3::1"));
        Assert.Equal("unknown", RelayApp.ClientKey(null));
    }
}

public sealed class EntraAuthTests
{
    private const string Tenant = RelayTests.Tenant;
    private const string Client = RelayTests.Client;
    private const string OtherApp = "11111111-2222-3333-4444-555555555555";
    private static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "test-key" };
    private static readonly RsaSecurityKey Other = new(RSA.Create(2048)) { KeyId = "test-key" };
    private static readonly RsaSecurityKey Rolled = new(RSA.Create(2048)) { KeyId = "rolled-key" };
    private static readonly RsaSecurityKey Forged = new(RSA.Create(2048)) { KeyId = "forged-key" };

    private static RelayOptions Options(string allowed = "") => new() { TenantId = Tenant, ClientId = Client, AllowedClientIds = allowed };

    private static EntraAuth Auth(string allowed = "")
    {
        var config = new OpenIdConnectConfiguration();
        config.SigningKeys.Add(Key);
        return new EntraAuth(Options(allowed), new StaticConfigurationManager<OpenIdConnectConfiguration>(config));
    }

    private static string Token(string issuer = $"https://login.microsoftonline.com/{Tenant}/v2.0", string audience = Client, string scp = "ChatRelay.Listen",
        string tid = Tenant, string? oid = RelayTests.A, string? azp = Client, string? appid = null, DateTime? expires = null, SecurityKey? key = null)
    {
        var claims = new Dictionary<string, object> { ["scp"] = scp, ["tid"] = tid };
        if (oid is not null) claims["oid"] = oid;
        if (azp is not null) claims["azp"] = azp;
        if (appid is not null) claims["appid"] = appid;
        var exp = expires ?? DateTime.UtcNow.AddHours(1);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = exp.AddHours(-1),
            NotBefore = exp.AddHours(-1),
            Expires = exp,
            Claims = claims,
            SigningCredentials = new SigningCredentials(key ?? Key, SecurityAlgorithms.RsaSha256),
        });
    }

    /// <summary>Microsoft's OpenID metadata and keys, from memory: counts the key reads, can be made to fail.</summary>
    private sealed class Documents(params RsaSecurityKey[] keys) : IDocumentRetriever
    {
        private int _keyReads;
        public RsaSecurityKey[] Keys { get; set; } = keys;
        public bool Offline { get; set; }
        public int KeyReads => Volatile.Read(ref _keyReads);

        public Task<string> GetDocumentAsync(string address, CancellationToken cancel)
        {
            if (Offline) throw new IOException("offline");
            if (address == EntraAuth.MetadataUrl(Tenant))
                return Task.FromResult($$"""{"issuer":"https://login.microsoftonline.com/{{Tenant}}/v2.0","jwks_uri":"https://login.microsoftonline.com/{{Tenant}}/discovery/v2.0/keys"}""");
            Interlocked.Increment(ref _keyReads);
            var jwks = Keys.Select(k =>
            {
                var p = k.Rsa.ExportParameters(false);
                return $$"""{"kty":"RSA","use":"sig","kid":"{{k.KeyId}}","n":"{{Base64UrlEncoder.Encode(p.Modulus)}}","e":"{{Base64UrlEncoder.Encode(p.Exponent)}}"}""";
            });
            return Task.FromResult($$"""{"keys":[{{string.Join(",", jwks)}}]}""");
        }
    }

    [Fact]
    public async Task A_v2_or_v1_token_of_the_tenant_crew_asked_for_its_registration_with_the_scope_is_the_user()
    {
        var v2 = await Auth().CheckAsync(Token(), CancellationToken.None);
        var v1 = await Auth().CheckAsync(Token(issuer: $"https://sts.windows.net/{Tenant}/", audience: $"api://{Client}", scp: "User.Read ChatRelay.Listen", azp: null, appid: Client), CancellationToken.None);

        Assert.Equal(RelayTests.A, v2.User?.UserId);
        Assert.Equal(RelayTests.A, v1.User?.UserId);
        Assert.True(v2.User!.Expires > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Tokens_for_another_app_tenant_or_scope_expired_or_not_signed_by_microsoft_are_refused()
    {
        var auth = Auth();
        foreach (var bad in new[]
        {
            Token(audience: "https://graph.microsoft.com"),
            Token(issuer: "https://login.microsoftonline.com/11111111-2222-3333-4444-555555555555/v2.0"),
            Token(tid: "11111111-2222-3333-4444-555555555555"),
            Token(scp: "User.Read"),
            Token(oid: null),
            Token(expires: DateTime.UtcNow.AddMinutes(-10)),
            Token(key: Other),
            "not a token",
        })
        {
            var r = await auth.CheckAsync(bad, CancellationToken.None);
            Assert.Null(r.User);
            Assert.False(r.Unavailable);
        }
        Assert.Null((await auth.CheckAsync(null, CancellationToken.None)).User);
    }

    [Fact]
    public async Task A_token_another_app_of_the_tenant_asked_for_is_refused_unless_that_app_is_allowed()
    {
        foreach (var bad in new[] { Token(azp: OtherApp), Token(azp: null), Token(azp: null, appid: OtherApp) })
        {
            var r = await Auth().CheckAsync(bad, CancellationToken.None);
            Assert.Null(r.User);
            Assert.Equal("token for another app", r.Why);
        }

        Assert.Equal(RelayTests.A, (await Auth(allowed: OtherApp).CheckAsync(Token(azp: OtherApp), CancellationToken.None)).User?.UserId);
        Assert.Equal(RelayTests.A, (await Auth(allowed: OtherApp).CheckAsync(Token(), CancellationToken.None)).User?.UserId); // Crew still
    }

    [Fact]
    public async Task A_token_signed_with_a_rolled_key_has_the_keys_read_again_but_made_up_key_ids_dont_hammer_microsoft()
    {
        var documents = new Documents(Key);
        var auth = new EntraAuth(Options(), EntraAuth.Keys(Tenant, documents));
        Assert.Equal(RelayTests.A, (await auth.CheckAsync(Token(), CancellationToken.None)).User?.UserId);
        Assert.Equal(1, documents.KeyReads);

        // Microsoft rolls its keys before the relay's 12-hour refresh: the first token with the new key has them read again.
        documents.Keys = [Key, Rolled];
        AuthResult rolled = new(null);
        for (var i = 0; i < 100 && (rolled = await auth.CheckAsync(Token(key: Rolled), CancellationToken.None)).User is null; i++) await Task.Delay(20);
        Assert.Equal(RelayTests.A, rolled.User?.UserId);
        Assert.Equal(2, documents.KeyReads);

        // Forged tokens with key ids nobody has: refused, without reading the keys again (once per 5 minutes at most).
        for (var i = 0; i < 20; i++) Assert.Null((await auth.CheckAsync(Token(key: Forged), CancellationToken.None)).User);
        await Task.Delay(100);
        Assert.Equal(2, documents.KeyReads);

        // Microsoft out of reach: the keys read last still work.
        documents.Offline = true;
        Assert.Equal(RelayTests.A, (await auth.CheckAsync(Token(key: Rolled), CancellationToken.None)).User?.UserId);
    }

    [Fact]
    public async Task Without_microsofts_keys_the_check_says_try_later_not_refused()
    {
        var auth = new EntraAuth(Options(), EntraAuth.Keys(Tenant, new Documents { Offline = true }));
        var r = await auth.CheckAsync(Token(), CancellationToken.None);
        Assert.True(r.Unavailable);
    }
}
