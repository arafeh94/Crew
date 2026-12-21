using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Crew.ChatRelay;
using Crew.Core.Teams;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Crew.ChatRelay.Tests;

/// <summary>Signs in by token text: "user-a" is A, "user-b" is B; anything else is refused.</summary>
internal sealed class FakeAuth(TimeProvider time) : IRelayAuth
{
    public Task<AuthResult> CheckAsync(string? token, CancellationToken ct) => Task.FromResult(token switch
    {
        "user-a" => new AuthResult(new RelayUser(RelayTests.A, RelayTests.Tenant, time.GetUtcNow().AddHours(1))),
        "user-b" => new AuthResult(new RelayUser(RelayTests.B, RelayTests.Tenant, time.GetUtcNow().AddHours(1))),
        _ => new AuthResult(null, "bad token"),
    });
}

public sealed class RelayTests : IAsyncLifetime
{
    public const string Tenant = "ea36d13d-5fd1-4ef6-aaf9-89432bb3ca56";
    public const string Client = "240fe9bc-d3db-43fb-b3d0-8a51bb557876";
    public const string A = "8ea0e38b-efb3-4757-924a-5f94061cf8c2";
    public const string B = "d74fc2ed-cb0e-4288-a219-b5c71abaf2aa";
    private const string Chat = "19:8ea0e38b-efb3-4757-924a-5f94061cf8c2_d74fc2ed-cb0e-4288-a219-b5c71abaf2aa@unq.gbl.spaces";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
    private WebApplication _app = null!;
    private TestServer _server = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["ChatRelay:TenantId"] = Tenant;
        builder.Configuration["ChatRelay:ClientId"] = Client;
        builder.Configuration["ChatRelay:MaxSocketsPerUser"] = "2";
        builder.Configuration["ChatRelay:MaxBodyBytes"] = "8192";
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton<IRelayAuth>(new FakeAuth(_time));
        RelayApp.Configure(builder);
        _app = builder.Build();
        RelayApp.Map(_app);
        await _app.StartAsync();
        _server = _app.GetTestServer();
        _http = _server.CreateClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private RelayHub Hub => _app.Services.GetRequiredService<RelayHub>();

    private async Task<WebSocket> ConnectAsync(string token)
    {
        var client = _server.CreateWebSocketClient();
        client.ConfigureRequest = r => r.Headers.Authorization = "Bearer " + token;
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
    public async Task Someone_else_cant_register_a_subscription_that_is_already_anothers()
    {
        using var a = await ConnectAsync("user-a");
        using var b = await ConnectAsync("user-b");
        await SayAsync(a, ChatRelayWire.Hello([new("sub-a", ChatRelayWire.Hash("secret-a"))]));

        var refused = await SayAsync(b, ChatRelayWire.Hello([new("sub-a", ChatRelayWire.Hash("mine now"))]));

        Assert.Equal("error", refused.Type);
        await PostAsync(ChatRelayWire.NotifyPath, Notice("sub-a", "mine now"));
        Assert.Equal("pong", (await SayAsync(b, ChatRelayWire.Ping())).Type);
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
    public async Task Health_says_what_it_is_and_too_big_or_broken_posts_are_refused()
    {
        var health = await _http.GetStringAsync(ChatRelayWire.HealthPath);
        Assert.Contains($"\"service\":\"{ChatRelayWire.Service}\"", health);
        Assert.Contains("\"status\":\"ok\"", health);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await PostAsync(ChatRelayWire.NotifyPath, new string('x', 9000))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(ChatRelayWire.NotifyPath, "not json")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync(ChatRelayWire.ListenPath)).StatusCode);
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

    [Fact]
    public void Registrations_need_valid_hashes_and_run_out_after_three_days()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var hub = new RelayHub(new RelayOptions { TenantId = Tenant, ClientId = RelayTests.Client }, time);
        var (l, _) = hub.Open("user-a", time.GetUtcNow().AddHours(1));

        Assert.NotNull(hub.Register(l!, [new("sub-1", "not a hash")]));
        Assert.Null(hub.Register(l!, [new("sub-1", ChatRelayWire.Hash("s"))]));
        Assert.Equal(RelayHub.Outcome.Delivered, hub.Deliver(new GraphNotice("sub-1", "s", Tenant, "created", "chats('19:a')/messages('1')", null)).Outcome);

        time.Advance(RelayHub.KeepFor + TimeSpan.FromMinutes(1));
        Assert.Equal(RelayHub.Outcome.Unknown, hub.Deliver(new GraphNotice("sub-1", "s", Tenant, "created", "chats('19:a')/messages('1')", null)).Outcome);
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
    public void Graphs_post_reads_changes_and_lifecycle_events_and_skips_what_isnt_a_notice()
    {
        var list = GraphNotices.Parse("""
            {"value":[
              {"subscriptionId":"s","clientState":"c","tenantId":"t","changeType":"updated","resource":"chats('19:abc@thread.v2')/messages('17')"},
              {"subscriptionId":"s","clientState":"c","tenantId":"t","lifecycleEvent":"subscriptionRemoved"},
              {"clientState":"no subscription"}
            ]}
            """)!;

        Assert.Equal(2, list.Count);
        Assert.Equal(new ChatRelayWire.Notice("s", "19:abc@thread.v2", "updated", null), list[0].ForCrew());
        Assert.Equal(new ChatRelayWire.Notice("s", null, null, "subscriptionRemoved"), list[1].ForCrew());
        Assert.Null(GraphNotices.Parse("[]"));
        Assert.Null(GraphNotices.ValidationToken(["a", "b"]));
        Assert.Null(GraphNotices.ValidationToken([new string('x', GraphNotices.MaxValidationToken + 1)]));
    }
}

public sealed class EntraAuthTests
{
    private const string Tenant = RelayTests.Tenant;
    private const string Client = RelayTests.Client;
    private static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "test-key" };
    private static readonly RsaSecurityKey Other = new(RSA.Create(2048)) { KeyId = "test-key" };

    private static EntraAuth Auth()
    {
        var config = new OpenIdConnectConfiguration();
        config.SigningKeys.Add(Key);
        return new EntraAuth(new RelayOptions { TenantId = Tenant, ClientId = Client }, new StaticConfigurationManager<OpenIdConnectConfiguration>(config));
    }

    private static string Token(string issuer = $"https://login.microsoftonline.com/{Tenant}/v2.0", string audience = Client, string scp = "ChatRelay.Listen",
        string tid = Tenant, string? oid = RelayTests.A, DateTime? expires = null, SecurityKey? key = null)
    {
        var claims = new Dictionary<string, object> { ["scp"] = scp, ["tid"] = tid };
        if (oid is not null) claims["oid"] = oid;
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

    [Fact]
    public async Task A_v2_or_v1_token_of_the_tenant_for_crews_registration_with_the_scope_is_the_user()
    {
        var v2 = await Auth().CheckAsync(Token(), CancellationToken.None);
        var v1 = await Auth().CheckAsync(Token(issuer: $"https://sts.windows.net/{Tenant}/", audience: $"api://{Client}", scp: "User.Read ChatRelay.Listen"), CancellationToken.None);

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
    public async Task Without_microsofts_keys_the_check_says_try_later_not_refused()
    {
        var auth = new EntraAuth(new RelayOptions { TenantId = Tenant, ClientId = Client }, new FailingKeys());
        var r = await auth.CheckAsync(Token(), CancellationToken.None);
        Assert.True(r.Unavailable);
    }

    private sealed class FailingKeys : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => throw new HttpRequestException("offline");
        public void RequestRefresh() { }
    }

    [Fact]
    public void The_settings_need_the_tenant_and_crews_app_registration()
    {
        Assert.NotNull(new RelayOptions().Problem());
        Assert.NotNull(new RelayOptions { TenantId = Tenant }.Problem());
        Assert.Null(new RelayOptions { TenantId = Tenant, ClientId = Client }.Problem());
        Assert.Equal($"api://{Client}", new RelayOptions { TenantId = Tenant, ClientId = Client }.Audience2);
    }
}
