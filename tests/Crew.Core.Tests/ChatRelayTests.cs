using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Crew.Core.Settings;
using Crew.Core.Teams;
using Crew.Core.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace Crew.Core.Tests;

public class ChatRelayWireTests
{
    [Fact]
    public void Frames_read_back_as_written()
    {
        var hello = ChatRelayWire.Read(ChatRelayWire.Hello([new("sub-1", ChatRelayWire.Hash("secret"))]))!;
        Assert.Equal("hello", hello.Type);
        Assert.Equal([new ChatRelayWire.Registration("sub-1", ChatRelayWire.Hash("secret"))], hello.Subscriptions!);

        var notice = new ChatRelayWire.Notice("sub-1", "19:a@thread.v2", "created", null);
        Assert.Equal(notice, ChatRelayWire.Read(ChatRelayWire.NoticeFrame(notice))!.Notice);
        Assert.Equal("t0k", ChatRelayWire.Read(ChatRelayWire.TokenFrame("t0k"))!.Token);
        Assert.Equal("ping", ChatRelayWire.Read(ChatRelayWire.Ping())!.Type);
        Assert.Equal("nope", ChatRelayWire.Read(ChatRelayWire.Error("nope"))!.Message);
        Assert.Null(ChatRelayWire.Read("not json"));
        Assert.Null(ChatRelayWire.Read("""{"type":"hello","subscriptions":[1]}"""));
        Assert.Null(ChatRelayWire.Read("""{"type":"notice"}"""));
        Assert.DoesNotContain("secret", ChatRelayWire.Hello([new("sub-1", ChatRelayWire.Hash("secret"))]));
    }

    [Fact]
    public void A_client_state_matches_only_its_own_hash()
    {
        var hash = ChatRelayWire.Hash("Zp8-secret");
        Assert.True(ChatRelayWire.Matches("Zp8-secret", hash));
        Assert.False(ChatRelayWire.Matches("Zp8-secreT", hash));
        Assert.False(ChatRelayWire.Matches(null, hash));
        Assert.False(ChatRelayWire.Matches("Zp8-secret", "not base64!"));
    }

    [Theory]
    [InlineData("chats('19:8ea0e38b-efb3_97f62344@unq.gbl.spaces')/messages('1612289765949')", "19:8ea0e38b-efb3_97f62344@unq.gbl.spaces")]
    [InlineData("chats('19%3Aabc%40thread.v2')/messages('1')", "19:abc@thread.v2")]
    [InlineData("/chats/19:abc@thread.v2/messages/1", "19:abc@thread.v2")]
    [InlineData("teams('t')/channels('19:c@thread.tacv2')/messages('1')", null)]
    [InlineData("/users/u/chats/getAllMessages", null)]
    [InlineData(null, null)]
    public void The_chat_comes_from_the_notices_resource(string? resource, string? chat) => Assert.Equal(chat, ChatRelayWire.ChatOf(resource));

    [Fact]
    public void The_relay_address_is_https_and_crew_listens_over_wss()
    {
        Assert.Equal(new Uri("wss://chat-relay.example.com/listen"), ChatRelaySignal.ListenUri("https://chat-relay.example.com/"));
        Assert.Equal(new Uri("wss://example.com/relay/listen"), ChatRelaySignal.ListenUri("https://example.com/relay"));
        Assert.Equal(new Uri("ws://localhost:8080/listen"), ChatRelaySignal.ListenUri("http://localhost:8080"));
        Assert.Null(ChatRelaySignal.UrlError("https://chat-relay.example.com"));
        Assert.Null(ChatRelaySignal.UrlError("http://localhost:8080"));
        Assert.NotNull(ChatRelaySignal.UrlError("http://chat-relay.example.com"));
        Assert.NotNull(ChatRelaySignal.UrlError("chat-relay.example.com"));
        Assert.NotNull(ChatRelaySignal.UrlError("https://chat-relay.example.com/?key=1"));
    }

    [Fact]
    public void Connecting_again_waits_longer_each_time_up_to_five_minutes()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), ChatRelaySignal.Backoff(0, 0.5));
        Assert.Equal(TimeSpan.FromSeconds(8), ChatRelaySignal.Backoff(3, 0.5));
        Assert.Equal(TimeSpan.FromSeconds(6.4), ChatRelaySignal.Backoff(3, 0));
        Assert.Equal(ChatRelaySignal.BackoffMax, ChatRelaySignal.Backoff(12, 1));
        Assert.Equal(ChatRelaySignal.BackoffMax, ChatRelaySignal.Backoff(100, 0.5));
    }
}

public class ChatSubscriptionTests
{
    internal const string Me = "8ea0e38b-efb3-4757-924a-5f94061cf8c2";
    internal const string Relay = "https://chat-relay.example.com";
    internal static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    internal static string Made(string id, DateTimeOffset expires) =>
        $$"""{"id":"{{id}}","resource":"/users/{{Me}}/chats/getAllMessages","changeType":"created,updated,deleted","expirationDateTime":"{{expires.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}}"}""";

    private static (ChatSubscription Sub, FakeHttpHandler Http, FakeSecrets Secrets, FakeTimeProvider Time) Make()
    {
        var http = new FakeHttpHandler();
        var time = new FakeTimeProvider(Now);
        var secrets = new FakeSecrets();
        var chat = new ChatClient(new HttpClient(http), _ => Task.FromResult("tok"), Me);
        return (new ChatSubscription(_ => Task.FromResult(chat), secrets, time), http, secrets, time);
    }

    private static string Call(FakeHttpHandler http, int i) => $"{http.Requests[i].Method} {Uri.UnescapeDataString(http.Requests[i].RequestUri!.AbsoluteUri)}";

    [Fact]
    public async Task The_first_check_subscribes_to_all_the_users_chat_messages_at_the_relay_and_keeps_the_secret_out_of_sight()
    {
        var (sub, http, secrets, _) = Make();
        http.Respond(Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);

        var result = await sub.EnsureAsync(Relay + "/", CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal("POST https://graph.microsoft.com/v1.0/subscriptions", Call(http, 0));
        var body = JsonNode.Parse(http.Bodies[0]!)!;
        Assert.Equal("created,updated,deleted", (string?)body["changeType"]);
        Assert.Equal($"/users/{Me}/chats/getAllMessages", (string?)body["resource"]);
        Assert.Equal("https://chat-relay.example.com/graph/notify", (string?)body["notificationUrl"]);
        Assert.Equal("https://chat-relay.example.com/graph/lifecycle", (string?)body["lifecycleNotificationUrl"]);
        Assert.False((bool)body["includeResourceData"]!);
        Assert.Equal("2026-12-24T08:30:00.000Z", (string?)body["expirationDateTime"]); // 4,290 minutes: Graph's 4,320 less half an hour
        var clientState = (string)body["clientState"]!;
        Assert.Equal(43, clientState.Length);

        var state = result.Value!;
        Assert.Equal(("sub-1", clientState, Me), (state.Id, state.ClientState, state.UserId));
        Assert.Equal(ChatRelayWire.Hash(clientState), state.Registration.ClientStateHash);
        Assert.Contains(clientState, secrets.Values[SecretNames.TeamsChatRelay]); // in Credential Manager, nowhere else
        Assert.Equal("sub-1", sub.Current?.Id);
    }

    [Fact]
    public async Task It_is_kept_while_it_has_more_than_a_third_left_then_renewed_and_made_again_when_graph_lost_it()
    {
        var (sub, http, _, time) = Make();
        http.Respond(Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        var first = (await sub.EnsureAsync(Relay, CancellationToken.None)).Value!;

        time.Advance(TimeSpan.FromHours(47));
        Assert.Equal("sub-1", (await sub.EnsureAsync(Relay, CancellationToken.None)).Value!.Id);
        Assert.Single(http.Requests); // nothing asked

        time.Advance(TimeSpan.FromHours(2)); // past two-thirds
        http.Respond($$"""{"id":"sub-1","expirationDateTime":"2026-12-26T08:30:00Z"}""");
        var renewed = (await sub.EnsureAsync(Relay, CancellationToken.None)).Value!;
        Assert.Equal("PATCH https://graph.microsoft.com/v1.0/subscriptions/sub-1", Call(http, 1));
        Assert.Contains("expirationDateTime", http.Bodies[1]);
        Assert.Equal(first.ClientState, renewed.ClientState);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 8, 30, 0, TimeSpan.Zero), renewed.Expires);

        time.Advance(TimeSpan.FromHours(49));
        http.Respond("""{"error":{"code":"ResourceNotFound","message":"The object was not found."}}""", HttpStatusCode.NotFound);
        http.Respond(Made("sub-2", time.GetUtcNow() + ChatSubscription.Life), HttpStatusCode.Created);
        var again = (await sub.EnsureAsync(Relay, CancellationToken.None)).Value!;
        Assert.Equal("sub-2", again.Id);
        Assert.NotEqual(first.ClientState, again.ClientState);
    }

    internal static string Renewed(DateTimeOffset expires) =>
        $$"""{"id":"sub-1","expirationDateTime":"{{expires.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}}"}""";

    [Theory]
    [InlineData(60)] // an hour, as some of Microsoft's pages say chat message subscriptions last
    [InlineData(4290)] // three days less half an hour: what Crew asks for
    public async Task It_is_renewed_two_thirds_into_the_life_graph_granted_whatever_that_is(int minutes)
    {
        var (sub, http, secrets, time) = Make();
        var life = TimeSpan.FromMinutes(minutes);
        http.Respond(Made("sub-1", Now + life), HttpStatusCode.Created); // Crew asks for three days; Graph grants this

        var made = (await sub.EnsureAsync(Relay, CancellationToken.None)).Value!;
        Assert.Equal(Now + life * 2 / 3, made.RenewAt);

        time.Advance(life * 2 / 3 - TimeSpan.FromMinutes(1));
        await sub.EnsureAsync(Relay, CancellationToken.None);
        Assert.Single(http.Requests); // not due yet

        time.Advance(TimeSpan.FromMinutes(2));
        var at = time.GetUtcNow();
        http.Respond(Renewed(at + life));
        var renewed = (await sub.EnsureAsync(Relay, CancellationToken.None)).Value!;

        Assert.Equal(HttpMethod.Patch, http.Requests[1].Method);
        Assert.Equal(at + life, renewed.Expires);
        Assert.Equal(at + life * 2 / 3, renewed.RenewAt); // the next renewal follows the new grant
        Assert.Contains("granted", secrets.Values[SecretNames.TeamsChatRelay]);
        Assert.Equal(at, sub.Current!.Granted); // kept for the next run too
    }

    [Fact]
    public async Task A_subscription_kept_before_crew_noted_its_grant_counts_as_a_three_day_one_so_a_short_one_renews_at_once()
    {
        var (sub, http, secrets, _) = Make();
        secrets.Set(SecretNames.TeamsChatRelay, $$"""{"id":"sub-1","clientState":"cs","expires":"{{Now + TimeSpan.FromMinutes(50):O}}","userId":"{{Me}}","relayUrl":"{{Relay}}"}""");
        http.Respond(Renewed(Now + TimeSpan.FromMinutes(60)));

        var result = await sub.EnsureAsync(Relay, CancellationToken.None);

        Assert.Equal("PATCH https://graph.microsoft.com/v1.0/subscriptions/sub-1", Call(http, 0));
        Assert.Equal(Now + TimeSpan.FromMinutes(40), result.Value!.RenewAt);
    }

    [Fact]
    public async Task A_renewal_that_fails_for_a_passing_reason_keeps_the_running_one_and_says_it_failed()
    {
        var (sub, http, _, time) = Make();
        http.Respond(Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        await sub.EnsureAsync(Relay, CancellationToken.None);
        time.Advance(TimeSpan.FromHours(50));
        http.Respond("{}", HttpStatusCode.ServiceUnavailable);

        var result = await sub.EnsureAsync(Relay, CancellationToken.None);

        Assert.False(result.Ok); // the renewal failed…
        Assert.Equal(ChatProblem.Failed, result.Problem);
        Assert.Equal("sub-1", result.Value!.Id); // …and the running one is still the one to use
        Assert.Equal(TimeSpan.FromMinutes(2), result.RetryAfter); // when the renewal is tried again
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public async Task A_renewal_graph_refuses_for_hours_is_tried_a_handful_of_times_and_a_renewal_resets_the_wait()
    {
        var (sub, http, _, time) = Make();
        http.Respond(Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        var made = (await sub.EnsureAsync(Relay, CancellationToken.None)).Value!;
        time.Advance(made.RenewAt - Now);

        // Graph refuses every PATCH (a 403 after a consent change, an outage); Crew checks every minute for three hours.
        // Only these minutes ask Graph (an unexpected request would find no answer queued and fail the test).
        int[] tries = [0, 2, 6, 14, 30, 60, 90, 120, 150, 180];
        for (var minute = 0; minute <= 180; minute++)
        {
            if (tries.Contains(minute)) http.Respond("""{"error":{"code":"Forbidden","message":"No."}}""", HttpStatusCode.Forbidden);
            var check = await sub.EnsureAsync(Relay, CancellationToken.None);
            Assert.Equal(("sub-1", ChatProblem.Forbidden), (check.Value!.Id, check.Problem)); // still running, still refused
            Assert.Equal(1 + tries.Count(t => t <= minute), http.Requests.Count);
            time.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.All(http.Requests.Skip(1), r => Assert.Equal(HttpMethod.Patch, r.Method)); // 10 PATCHes in 3 h, not 180

        // Graph takes it again at the next try: renewed, and the wait starts over.
        time.Advance(TimeSpan.FromMinutes(29)); // 210: the next try
        http.Respond(Renewed(time.GetUtcNow() + ChatSubscription.Life));
        var renewed = await sub.EnsureAsync(Relay, CancellationToken.None);
        Assert.True(renewed.Ok);
        Assert.Equal(12, http.Requests.Count);

        time.Advance(renewed.Value!.RenewAt - time.GetUtcNow());
        http.Respond("{}", HttpStatusCode.ServiceUnavailable);
        Assert.Equal(TimeSpan.FromMinutes(2), (await sub.EnsureAsync(Relay, CancellationToken.None)).RetryAfter); // 2 min again, not 30
    }

    [Fact]
    public async Task A_429_waits_graphs_retry_after_even_past_the_usual_wait()
    {
        var (sub, http, _, time) = Make();
        http.Respond(Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        var made = (await sub.EnsureAsync(Relay, CancellationToken.None)).Value!;
        time.Advance(made.RenewAt - Now);
        http.Respond("""{"error":{"code":"TooManyRequests","message":"Slow down."}}""", (HttpStatusCode)429, ("Retry-After", "3600"));

        var throttled = await sub.EnsureAsync(Relay, CancellationToken.None);
        Assert.Equal((ChatProblem.Throttled, TimeSpan.FromHours(1)), (throttled.Problem, throttled.RetryAfter));

        time.Advance(TimeSpan.FromMinutes(59)); // past 2 minutes, not past Graph's hour: nothing asked
        Assert.Equal(TimeSpan.FromMinutes(1), (await sub.EnsureAsync(Relay, CancellationToken.None)).RetryAfter);
        Assert.Equal(2, http.Requests.Count);
        time.Advance(TimeSpan.FromMinutes(1));
        http.Respond(Renewed(time.GetUtcNow() + ChatSubscription.Life));
        Assert.True((await sub.EnsureAsync(Relay, CancellationToken.None)).Ok);
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public void A_refused_renewal_waits_longer_each_time_but_comes_before_the_subscription_ends()
    {
        ChatSubscriptionState Ends(int minutes) => new("sub-1", "cs", Now + TimeSpan.FromMinutes(minutes), Me, Relay, Now - TimeSpan.FromDays(2));
        DateTimeOffset At(int minutes) => Now + TimeSpan.FromMinutes(minutes);

        Assert.Equal([2, 4, 8, 16, 30, 30, 30], Enumerable.Range(1, 7).Select(n => ChatSubscription.RetryWait(n).TotalMinutes));
        Assert.Equal(At(8), ChatSubscription.RetryAt(Now, Ends(1000), 3, null));
        Assert.Equal(At(15), ChatSubscription.RetryAt(Now, Ends(20), 5, null)); // 30 would be past its last chance (5 before the end)
        Assert.Equal(At(1), ChatSubscription.RetryAt(Now, Ends(4), 5, null)); // that's gone already: a minute
        Assert.Equal(At(2), ChatSubscription.RetryAt(Now, Ends(1000), 1, TimeSpan.FromSeconds(10))); // a short Retry-After doesn't hurry it
        Assert.Equal(At(120), ChatSubscription.RetryAt(Now, Ends(20), 1, TimeSpan.FromHours(2))); // Graph's Retry-After wins
    }

    [Fact]
    public async Task Another_relay_replaces_the_subscription_and_one_left_by_another_pc_is_deleted_first()
    {
        var (sub, http, _, _) = Make();
        http.Respond(Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        await sub.EnsureAsync(Relay, CancellationToken.None);

        http.Respond("", HttpStatusCode.NoContent); // delete sub-1
        http.Respond("""{"error":{"code":"ExtensionError","message":"Subscription Id sub-x already exists for the requested combination"}}""", HttpStatusCode.Conflict);
        http.Respond($$"""{"value":[{"id":"sub-x","resource":"/users/{{Me}}/chats/getAllMessages"},{"id":"other","resource":"/me/events"}]}""");
        http.Respond("", HttpStatusCode.NoContent); // delete sub-x
        http.Respond(Made("sub-2", Now + ChatSubscription.Life), HttpStatusCode.Created);

        var result = await sub.EnsureAsync("https://new-relay.example.com", CancellationToken.None);

        Assert.Equal("sub-2", result.Value!.Id);
        Assert.Equal("https://new-relay.example.com", result.Value.RelayUrl);
        Assert.Equal(
            ["POST https://graph.microsoft.com/v1.0/subscriptions", "DELETE https://graph.microsoft.com/v1.0/subscriptions/sub-1",
             "POST https://graph.microsoft.com/v1.0/subscriptions", "GET https://graph.microsoft.com/v1.0/subscriptions",
             "DELETE https://graph.microsoft.com/v1.0/subscriptions/sub-x", "POST https://graph.microsoft.com/v1.0/subscriptions"],
            Enumerable.Range(0, http.Requests.Count).Select(i => Call(http, i)));
        Assert.Contains("new-relay.example.com/graph/notify", http.Bodies[5]);
    }

    [Fact]
    public async Task Lifecycle_events_renew_or_subscribe_again_and_forget_deletes_it()
    {
        var (sub, http, secrets, _) = Make();
        http.Respond(Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        await sub.EnsureAsync(Relay, CancellationToken.None);

        http.Respond("""{"id":"sub-1","expirationDateTime":"2026-12-24T08:30:00Z"}""");
        Assert.Equal("sub-1", (await sub.LifecycleAsync(ChatRelayWire.ReauthorizationRequired, Relay, CancellationToken.None)).Value!.Id);
        Assert.Equal("PATCH https://graph.microsoft.com/v1.0/subscriptions/sub-1", Call(http, 1)); // an update reauthorizes too

        http.Respond(Made("sub-2", Now + ChatSubscription.Life), HttpStatusCode.Created);
        Assert.Equal("sub-2", (await sub.LifecycleAsync(ChatRelayWire.SubscriptionRemoved, Relay, CancellationToken.None)).Value!.Id);

        Assert.Equal("sub-2", (await sub.LifecycleAsync(ChatRelayWire.Missed, Relay, CancellationToken.None)).Value!.Id);
        Assert.Equal(3, http.Requests.Count);

        http.Respond("", HttpStatusCode.NoContent);
        await sub.ForgetAsync(CancellationToken.None);
        Assert.Equal("DELETE https://graph.microsoft.com/v1.0/subscriptions/sub-2", Call(http, 3));
        Assert.Empty(secrets.Values);
        Assert.Null(sub.Current);
    }

    [Fact]
    public async Task Graph_refusing_the_relay_comes_back_as_a_result()
    {
        var (sub, http, secrets, _) = Make();
        http.Respond("""{"error":{"code":"InvalidRequest","message":"Subscription validation request failed. Notification endpoint must respond with 200 OK to validation request."}}""", HttpStatusCode.BadRequest);

        var result = await sub.EnsureAsync(Relay, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("validation request failed", result.Error);
        Assert.Empty(secrets.Values);
    }
}

public class ChatFeedTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = Now - TimeSpan.FromMinutes(1);

    private sealed class Engine
    {
        public FakeTimeProvider Time { get; } = new(Now);
        public List<(string Chat, DateTimeOffset Since)> Reads { get; } = [];
        public int Lists { get; private set; }
        public List<(string Chat, ChatChanges Changes)> Taken { get; } = [];
        public Dictionary<string, DateTimeOffset> Known { get; } = [];
        public List<ChatThread> List { get; set; } = [];
        public string? Open { get; set; }
        public Queue<ChatResult<ChatChanges>> Answers { get; } = new();

        public ChatFeed Feed() => new(
            (chat, since, _) =>
            {
                Reads.Add((chat, since));
                return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : ChatResult<ChatChanges>.Of(new ChatChanges([], since + TimeSpan.FromSeconds(5), [])));
            },
            _ =>
            {
                Lists++;
                foreach (var c in List) Known[c.Id] = c.Updated;
                return Task.FromResult(ChatResult<IReadOnlyList<ChatThread>>.Of(List));
            },
            (chat, changes) => Taken.Add((chat, changes)),
            chat => Known.TryGetValue(chat, out var t) ? t : null,
            () => Open,
            Time);
    }

    private static ChatThread Thread(string id, DateTimeOffset updated) => new(id, ChatKind.OneOnOne, null, [], null, false, null, updated);

    [Fact]
    public async Task A_notice_is_one_read_of_that_chat_from_where_the_last_read_stopped_and_repeats_waiting_are_one()
    {
        var e = new Engine();
        e.Known["19:a"] = Now - TimeSpan.FromHours(3); // its newest message, as the engine knows it
        var feed = e.Feed();
        feed.Reset();

        feed.Notice("19:a");
        feed.Notice("19:a");
        await feed.PumpAsync(CancellationToken.None);
        Assert.Equal([("19:a", Start)], e.Reads); // from when following started: older messages aren't news
        Assert.Single(e.Taken);

        e.Time.Advance(TimeSpan.FromMinutes(5));
        feed.Notice("19:a");
        await feed.PumpAsync(CancellationToken.None);
        Assert.Equal(("19:a", Start + TimeSpan.FromSeconds(5)), e.Reads[1]); // the last read's Until
        Assert.Equal(0, e.Lists);
    }

    [Fact]
    public async Task A_read_starts_at_the_engines_own_mark_when_that_is_later()
    {
        var e = new Engine();
        e.Known["19:open"] = Now + TimeSpan.FromMinutes(2); // the open chat's own check went further
        var feed = e.Feed();
        feed.Reset();

        feed.Notice("19:open");
        await feed.PumpAsync(CancellationToken.None);

        Assert.Equal(Now + TimeSpan.FromMinutes(2), e.Reads[0].Since);
    }

    [Fact]
    public async Task A_new_chat_is_brought_in_by_the_list_and_a_chat_the_list_never_has_is_let_be()
    {
        var e = new Engine();
        e.List = [Thread("19:new", Now + TimeSpan.FromSeconds(30)), Thread("19:old", Now - TimeSpan.FromDays(2))];
        var feed = e.Feed();
        feed.Reset();

        feed.Notice("19:new");
        await feed.PumpAsync(CancellationToken.None);
        Assert.Equal(1, e.Lists);
        Assert.Equal([("19:new", Start)], e.Reads); // not 19:old: nothing new there

        feed.Notice("19:meeting_x@thread.v2"); // a meeting chat: never in the list
        await feed.PumpAsync(CancellationToken.None);
        feed.Notice("19:meeting_x@thread.v2");
        await feed.PumpAsync(CancellationToken.None);
        Assert.Equal(2, e.Lists); // asked once, then let be
        Assert.Single(e.Reads);
    }

    [Fact]
    public async Task A_catch_up_reads_the_list_then_only_the_chats_with_something_new_and_the_open_chat()
    {
        var e = new Engine();
        e.List =
        [
            Thread("19:quiet", Now - TimeSpan.FromHours(5)),
            Thread("19:busy", Now + TimeSpan.FromMinutes(3)),
            Thread("19:open", Now - TimeSpan.FromHours(1)),
        ];
        e.Open = "19:open";
        var feed = e.Feed();
        feed.Reset();

        feed.Notice(null);
        feed.Notice("19:busy");
        await feed.PumpAsync(CancellationToken.None);

        Assert.Equal(1, e.Lists);
        Assert.Equal(["19:open", "19:busy"], e.Reads.Select(r => r.Chat)); // the notice waiting before it is covered
        Assert.Equal([Start, Start], e.Reads.Select(r => r.Since)); // both from when following started (the later mark)

        feed.Notice("19:busy");
        await feed.PumpAsync(CancellationToken.None);
        Assert.Equal(Now + TimeSpan.FromMinutes(3), e.Reads[2].Since); // past what the catch-up read
    }

    [Fact]
    public async Task A_catch_up_reads_twenty_chats_at_most()
    {
        var e = new Engine();
        e.List = Enumerable.Range(0, 30).Select(i => Thread($"19:{i}", Now + TimeSpan.FromSeconds(i + 1))).ToList();
        var feed = e.Feed();
        feed.Reset();

        feed.Notice(null);
        await feed.PumpAsync(CancellationToken.None);

        Assert.Equal(ChatFeed.CatchUpMax, e.Reads.Count);
        Assert.Equal("19:29", e.Reads[0].Chat); // newest first
    }

    [Fact]
    public async Task After_a_429_the_feed_waits_teams_retry_after_then_reads_again()
    {
        var e = new Engine();
        e.Known["19:a"] = Now;
        e.Answers.Enqueue(new ChatResult<ChatChanges>(null, ChatProblem.Throttled, "slow down", TimeSpan.FromSeconds(20)));
        var feed = e.Feed();
        feed.Reset();

        feed.Notice("19:a");
        await feed.PumpAsync(CancellationToken.None);
        Assert.Single(e.Reads);
        await feed.PumpAsync(CancellationToken.None);
        Assert.Single(e.Reads); // still waiting
        Assert.Empty(e.Taken);

        e.Time.Advance(TimeSpan.FromSeconds(21));
        await feed.PumpAsync(CancellationToken.None);
        Assert.Equal(2, e.Reads.Count);
        Assert.Single(e.Taken);
    }

    [Fact]
    public async Task Through_graph_a_notice_is_one_get_of_that_chats_changes()
    {
        var http = new FakeHttpHandler().Respond("""{"value":[]}""");
        var client = new ChatClient(new HttpClient(http), _ => Task.FromResult("tok"), ChatSubscriptionTests.Me);
        var time = new FakeTimeProvider(Now);
        var feed = new ChatFeed((c, s, ct) => client.ChangesAsync(c, s, ct), _ => throw new InvalidOperationException("no list read"),
            (_, _) => { }, _ => Now - TimeSpan.FromHours(1), () => null, time);
        feed.Reset();

        feed.Notice("19:a@thread.v2");
        await feed.PumpAsync(CancellationToken.None);

        var url = Uri.UnescapeDataString(Assert.Single(http.Requests).RequestUri!.AbsoluteUri);
        Assert.Contains("/chats/19:a@thread.v2/messages?$top=50&$orderby=lastModifiedDateTime desc&$filter=lastModifiedDateTime gt 2026-12-21T08:59:00.000Z", url);
    }
}

public class ChatRelaySignalTests
{
    private const string Me = ChatSubscriptionTests.Me;
    private const string Relay = ChatSubscriptionTests.Relay;
    private static readonly DateTimeOffset Now = ChatSubscriptionTests.Now;

    private sealed class Setup
    {
        public FakeHttpHandler Http { get; } = new();
        public FakeSecrets Secrets { get; } = new();
        public FakeTimeProvider Time { get; } = new(Now);
        public ConcurrentQueue<string?> Changed { get; } = new();
        public ConcurrentQueue<(WebSocket Client, WebSocket Server)> Sockets { get; } = new();
        public List<(Uri Uri, string Token)> Connects { get; } = [];
        public Func<int, Exception?> Fail { get; set; } = _ => null;
        public ChatSubscription Subscription { get; }
        public ChatRelaySignal Signal { get; }

        public Setup()
        {
            var chat = new ChatClient(new HttpClient(Http), _ => Task.FromResult("graph-tok"), Me);
            Subscription = new ChatSubscription(_ => Task.FromResult(chat), Secrets, Time);
            Signal = new ChatRelaySignal(Relay, _ => Task.FromResult("relay-tok"), Subscription, (uri, token, _) =>
            {
                lock (Connects) Connects.Add((uri, token));
                if (Fail(Connects.Count) is { } ex) throw ex;
                var pair = FakeSockets.Pair();
                Sockets.Enqueue(pair);
                return Task.FromResult(pair.Client);
            }, Time);
            Signal.ChatChanged += c => Changed.Enqueue(c);
        }

        public async Task<WebSocket> ServerAsync(int n)
        {
            await Until(() => Sockets.Count >= n);
            return Sockets.ElementAt(n - 1).Server;
        }
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    private static async Task<ChatRelayWire.Frame> NextAsync(WebSocket ws)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return ChatRelayWire.Read((await ChatRelayWire.ReceiveAsync(ws, limit.Token))!)!;
    }

    private static Task Say(WebSocket ws, string frame) => ChatRelayWire.SendAsync(ws, frame, CancellationToken.None);

    [Fact]
    public async Task It_connects_signed_in_subscribes_says_hello_and_turns_notices_into_chat_changes()
    {
        var s = new Setup();
        s.Http.Respond(ChatSubscriptionTests.Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);

        s.Signal.Start();
        var server = await s.ServerAsync(1);
        var hello = await NextAsync(server);

        Assert.Equal((new Uri("wss://chat-relay.example.com/listen"), "relay-tok"), s.Connects[0]);
        Assert.Equal("hello", hello.Type);
        Assert.Equal([s.Subscription.Current!.Registration], hello.Subscriptions!);
        Assert.Equal(ChatSignalState.Connecting, s.Signal.State);

        await Say(server, ChatRelayWire.Ready(1));
        await Until(() => s.Signal.State == ChatSignalState.Up);
        await Until(() => s.Changed.Count == 1);
        Assert.Null(s.Changed.Single()); // connected: catch up once

        await Say(server, ChatRelayWire.NoticeFrame(new("sub-1", "19:a@thread.v2", "created", null)));
        await Say(server, ChatRelayWire.NoticeFrame(new("sub-other-pc", "19:b@thread.v2", "updated", null)));
        await Until(() => s.Changed.Count == 3);
        Assert.Equal([null, "19:a@thread.v2", "19:b@thread.v2"], s.Changed);

        s.Signal.Stop();
        Assert.Equal(ChatSignalState.Off, s.Signal.State);
    }

    [Fact]
    public async Task Graphs_lifecycle_events_for_its_own_subscription_are_answered()
    {
        var s = new Setup();
        s.Http.Respond(ChatSubscriptionTests.Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        s.Signal.Start();
        var server = await s.ServerAsync(1);
        await NextAsync(server);
        await Say(server, ChatRelayWire.Ready(1));
        await Until(() => s.Changed.Count == 1);

        // Removed: subscribed again, and the relay told the new one.
        s.Http.Respond(ChatSubscriptionTests.Made("sub-2", Now + ChatSubscription.Life), HttpStatusCode.Created);
        await Say(server, ChatRelayWire.NoticeFrame(new("sub-1", null, null, ChatRelayWire.SubscriptionRemoved)));
        var again = await NextAsync(server);
        Assert.Equal("sub-2", again.Subscriptions!.Single().Id);
        await Until(() => s.Changed.Count == 2);

        // Reauthorization: an update of the same subscription.
        s.Http.Respond("""{"id":"sub-2","expirationDateTime":"2026-12-24T08:30:00Z"}""");
        await Say(server, ChatRelayWire.NoticeFrame(new("sub-2", null, null, ChatRelayWire.ReauthorizationRequired)));
        // Another PC's lifecycle event: that Crew answers it, this one does nothing.
        await Say(server, ChatRelayWire.NoticeFrame(new("sub-other-pc", null, null, ChatRelayWire.SubscriptionRemoved)));
        await Say(server, ChatRelayWire.NoticeFrame(new("sub-2", "19:c", "created", null)));
        await Until(() => s.Changed.Contains("19:c"));

        Assert.Equal(3, s.Http.Requests.Count);
        Assert.Equal(HttpMethod.Patch, s.Http.Requests[2].Method);
        Assert.Equal([null, null, "19:c"], s.Changed);
        s.Signal.Stop();
    }

    [Fact]
    public async Task When_the_relay_cant_be_reached_it_says_so_and_tries_again_later()
    {
        var s = new Setup { Fail = n => n == 1 ? new WebSocketException("connection refused") : null };
        s.Http.Respond(ChatSubscriptionTests.Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        var downs = 0;
        s.Signal.StateChanged += () => { if (s.Signal.State == ChatSignalState.Down) downs++; };

        s.Signal.Start();
        await Until(() => s.Signal.State == ChatSignalState.Down);
        Assert.Contains("Can't reach the chat relay", s.Signal.Problem);
        Assert.Single(s.Connects);

        s.Time.Advance(TimeSpan.FromSeconds(2)); // past the first wait
        var server = await s.ServerAsync(1);
        Assert.Equal("hello", (await NextAsync(server)).Type);
        await Say(server, ChatRelayWire.Ready(1));
        await Until(() => s.Signal.State == ChatSignalState.Up);
        Assert.Null(s.Signal.Problem);
        Assert.Equal(1, downs);
        s.Signal.Stop();
    }

    [Fact]
    public async Task It_pings_and_connects_again_when_the_relay_goes_quiet_then_catches_up()
    {
        var s = new Setup();
        s.Http.Respond(ChatSubscriptionTests.Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        s.Signal.Start();
        var server = await s.ServerAsync(1);
        await NextAsync(server);
        await Say(server, ChatRelayWire.Ready(1));
        await Until(() => s.Signal.State == ChatSignalState.Up);

        var reading = NextAsync(server);
        for (var i = 0; i < 7 && !reading.IsCompleted; i++)
        {
            s.Time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(30);
        }
        Assert.Equal("ping", (await reading).Type);

        // No answer: after 75 s of silence it drops the socket and connects again.
        for (var i = 0; i < 40 && s.Signal.State == ChatSignalState.Up; i++)
        {
            s.Time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(30);
        }
        await Until(() => s.Signal.State == ChatSignalState.Down);
        Assert.Equal("The chat relay stopped answering.", s.Signal.Problem);

        s.Time.Advance(TimeSpan.FromSeconds(2));
        var second = await s.ServerAsync(2);
        Assert.Equal("sub-1", (await NextAsync(second)).Subscriptions!.Single().Id); // the same subscription, no new one
        await Say(second, ChatRelayWire.Ready(1));
        await Until(() => s.Changed.Count == 2);
        Assert.Equal([null, null], s.Changed); // back: catch up again
        Assert.Single(s.Http.Requests);
        s.Signal.Stop();
    }

    [Fact]
    public void The_subscription_is_checked_when_its_renewal_is_due_and_at_least_every_fifteen_minutes()
    {
        ChatSubscriptionState Granted(int minutes) => new("sub-1", "cs", Now + TimeSpan.FromMinutes(minutes), Me, Relay, Now);
        DateTimeOffset At(int minutes) => Now + TimeSpan.FromMinutes(minutes);

        Assert.Equal(At(15), ChatRelaySignal.NextCheck(Now, Granted(4290))); // three days: renewed in 47 h, checked meanwhile
        Assert.Equal(At(2860), ChatRelaySignal.NextCheck(At(2850), Granted(4290)));
        Assert.Equal(At(15), ChatRelaySignal.NextCheck(Now, Granted(60))); // an hour: renewed at 40 minutes
        Assert.Equal(At(40), ChatRelaySignal.NextCheck(At(30), Granted(60)));
        Assert.Equal(At(5), ChatRelaySignal.NextCheck(Now, Granted(10))); // ten minutes: 5 before the end
        Assert.Equal(At(42), ChatRelaySignal.NextCheck(At(41), Granted(60))); // due, the check's own floor: a minute
    }

    [Fact]
    public void After_graph_refused_a_check_the_next_waits_for_the_renewals_own_time_or_longer_and_longer()
    {
        var kept = new ChatSubscriptionState("sub-1", "cs", Now + TimeSpan.FromHours(20), Me, Relay, Now - TimeSpan.FromDays(2));
        DateTimeOffset At(int minutes) => Now + TimeSpan.FromMinutes(minutes);

        // The running one kept: when the subscription says its renewal may go again.
        Assert.Equal(At(8), ChatRelaySignal.RetryCheck(Now, new(kept, ChatProblem.Forbidden, null, TimeSpan.FromMinutes(8)), 5));
        Assert.Equal(At(1), ChatRelaySignal.RetryCheck(Now, new(kept, ChatProblem.Failed, null, TimeSpan.Zero), 5));
        // None at all (a new one refused): 2, 4 … 30 minutes, or Graph's Retry-After when longer.
        Assert.Equal(At(2), ChatRelaySignal.RetryCheck(Now, new(null, ChatProblem.Failed), 1));
        Assert.Equal(At(30), ChatRelaySignal.RetryCheck(Now, new(null, ChatProblem.Failed), 9));
        Assert.Equal(At(45), ChatRelaySignal.RetryCheck(Now, new(null, ChatProblem.Throttled, null, TimeSpan.FromMinutes(45)), 1));
    }

    [Fact]
    public async Task While_connected_a_renewal_graph_refuses_is_tried_later_and_later_with_no_new_hello()
    {
        var s = new Setup();
        s.Http.Respond(ChatSubscriptionTests.Made("sub-1", Now + TimeSpan.FromMinutes(60)), HttpStatusCode.Created); // renewed at 40 min
        s.Signal.Start();
        var server = await s.ServerAsync(1);
        Assert.Equal("hello", (await NextAsync(server)).Type);
        await Say(server, ChatRelayWire.Ready(1));
        await Until(() => s.Signal.State == ChatSignalState.Up);
        int pings = 0, hellos = 0;
        _ = Task.Run(async () =>
        {
            try
            {
                while (await ChatRelayWire.ReceiveAsync(server, CancellationToken.None) is { } text)
                    switch (ChatRelayWire.Read(text)?.Type)
                    {
                        case "ping":
                            await Say(server, ChatRelayWire.Pong());
                            Interlocked.Increment(ref pings);
                            break;
                        case "hello":
                            Interlocked.Increment(ref hellos);
                            break;
                    }
            }
            catch (Exception) { } // the socket goes at Stop
        });
        // Graph refuses the renewals at 40, 42 and 46 minutes (each answer queued once: a try more would find none).
        for (var i = 0; i < 3; i++) s.Http.Respond("{}", HttpStatusCode.ServiceUnavailable);

        var clock = TimeSpan.Zero;
        async Task HalfMinute()
        {
            var before = Volatile.Read(ref pings);
            s.Time.Advance(TimeSpan.FromSeconds(30));
            clock += TimeSpan.FromSeconds(30);
            await Until(() => Volatile.Read(ref pings) > before); // that half minute's ping, answered
            await Task.Delay(5); // and the check after it done
        }
        var at = new Dictionary<int, int> { [39] = 1, [41] = 2, [43] = 3, [45] = 3, [47] = 4, [53] = 4 }; // requests by minute
        while (clock < TimeSpan.FromMinutes(53.5))
        {
            await HalfMinute();
            if (clock.Seconds == 30 && at.TryGetValue((int)clock.TotalMinutes, out var requests)) Assert.Equal(requests, s.Http.Requests.Count);
        }
        Assert.Equal(ChatSignalState.Up, s.Signal.State); // the running subscription still works: no drop
        Assert.Single(s.Connects);

        // The next try (54 min, the last before its end) goes through.
        s.Http.Respond(ChatSubscriptionTests.Renewed(Now + TimeSpan.FromMinutes(114)));
        await HalfMinute();
        await Until(() => s.Http.Requests.Count == 5);
        await Until(() => s.Subscription.Current!.Expires == Now + TimeSpan.FromMinutes(114));
        Assert.All(s.Http.Requests.Skip(1), r => Assert.Equal(HttpMethod.Patch, r.Method));
        Assert.Equal(0, Volatile.Read(ref hellos)); // the same subscription throughout: the relay was told once
        s.Signal.Stop();
    }

    [Fact]
    public async Task With_an_hour_long_subscription_it_renews_forty_minutes_in_while_connected()
    {
        var s = new Setup();
        s.Http.Respond(ChatSubscriptionTests.Made("sub-1", Now + TimeSpan.FromMinutes(60)), HttpStatusCode.Created);
        s.Signal.Start();
        var server = await s.ServerAsync(1);
        await NextAsync(server);
        await Say(server, ChatRelayWire.Ready(1));
        await Until(() => s.Signal.State == ChatSignalState.Up);
        var pings = 0;
        _ = Task.Run(async () =>
        {
            try
            {
                while (await ChatRelayWire.ReceiveAsync(server, CancellationToken.None) is { } text)
                    if (ChatRelayWire.Read(text)?.Type == "ping")
                    {
                        await Say(server, ChatRelayWire.Pong());
                        Interlocked.Increment(ref pings);
                    }
            }
            catch (Exception) { } // the socket goes at Stop
        });
        s.Http.Respond(ChatSubscriptionTests.Renewed(Now + TimeSpan.FromMinutes(100)));

        for (var seconds = 30; seconds <= 41 * 60; seconds += 30)
        {
            var before = Volatile.Read(ref pings);
            s.Time.Advance(TimeSpan.FromSeconds(30));
            await Until(() => Volatile.Read(ref pings) > before); // the relay answered this half minute's ping
            if (seconds < 40 * 60) Assert.Single(s.Http.Requests); // not renewed before two-thirds of its hour
        }

        await Until(() => s.Http.Requests.Count == 2);
        Assert.Equal(HttpMethod.Patch, s.Http.Requests[1].Method);
        await Until(() => s.Subscription.Current!.Expires == Now + TimeSpan.FromMinutes(100));
        Assert.Equal(ChatSignalState.Up, s.Signal.State);
        s.Signal.Stop();
    }

    [Fact]
    public async Task When_the_relay_asks_for_a_new_connection_it_connects_again_at_once_without_showing_a_drop()
    {
        var s = new Setup();
        s.Http.Respond(ChatSubscriptionTests.Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        var downs = 0;
        s.Signal.StateChanged += () => { if (s.Signal.State == ChatSignalState.Down) Interlocked.Increment(ref downs); };
        s.Signal.Start();
        var first = await s.ServerAsync(1);
        await NextAsync(first);
        await Say(first, ChatRelayWire.Ready(1));
        await Until(() => s.Changed.Count == 1);

        // The relay ends a socket open for its longest: Crew is straight back (the clock doesn't move: no wait), still Up.
        await first.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, ChatRelayWire.ReconnectReason, CancellationToken.None);
        var second = await s.ServerAsync(2);
        Assert.Equal("sub-1", (await NextAsync(second)).Subscriptions!.Single().Id); // the same subscription, no new one
        Assert.Equal(ChatSignalState.Up, s.Signal.State);
        await Say(second, ChatRelayWire.Ready(1));
        await Until(() => s.Changed.Count == 2); // caught up on what came between
        Assert.Equal(0, downs);
        Assert.Null(s.Signal.Problem);
        Assert.Single(s.Http.Requests);

        // Asked again within the minute: a relay that keeps asking gets the usual drop and wait.
        await second.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, ChatRelayWire.ReconnectReason, CancellationToken.None);
        await Until(() => s.Signal.State == ChatSignalState.Down);
        Assert.Equal(1, downs);
        Assert.Equal(2, s.Connects.Count);
        s.Signal.Stop();
    }

    [Theory]
    [InlineData("Retry-After: 30\r\n", "The chat relay is busy")]
    [InlineData("", "too many Crew windows")]
    public async Task A_relay_limiting_connects_is_told_apart_from_too_many_crew_windows(string header, string says)
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serve = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var request = new byte[16 * 1024];
            var read = 0;
            while (!System.Text.Encoding.ASCII.GetString(request, 0, read).Contains("\r\n\r\n"))
            {
                var n = await stream.ReadAsync(request.AsMemory(read));
                if (n == 0) return;
                read += n;
            }
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 429 Too Many Requests\r\n{header}Content-Length: 0\r\nConnection: close\r\n\r\n"));
        });

        var refused = await Assert.ThrowsAsync<ChatRelayException>(() => ChatRelaySignal.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/listen"), "tok", CancellationToken.None));

        Assert.Contains(says, refused.Message);
        await serve;
    }

    [Fact]
    public async Task Graph_refusing_the_subscription_keeps_it_down_with_the_reason()
    {
        var s = new Setup();
        s.Http.Respond("""{"error":{"code":"InvalidRequest","message":"Subscription validation request failed."}}""", HttpStatusCode.BadRequest);

        s.Signal.Start();
        await Until(() => s.Signal.State == ChatSignalState.Down);

        Assert.StartsWith("Teams couldn't send notifications to the chat relay", s.Signal.Problem);
        s.Signal.Stop();
    }

    [Fact]
    public async Task Until_the_relay_sign_in_is_allowed_it_waits_quietly_and_tries_hourly_or_when_asked()
    {
        // Before IT exposes the relay's scope, Microsoft refuses the token (AADSTS65001, AADSTS650053…) every time.
        var tries = 0;
        var connects = 0;
        var log = new ConcurrentQueue<string>();
        var states = new ConcurrentQueue<ChatSignalState>();
        var time = new FakeTimeProvider(Now);
        var subscription = new ChatSubscription(_ => throw new InvalidOperationException("no Graph without the relay's sign-in"), new FakeSecrets(), time);
        var signal = new ChatRelaySignal(Relay, _ =>
        {
            Interlocked.Increment(ref tries);
            throw new ChatRelayException("Not set up yet.", notReady: true, detail: "MsalUiRequiredException invalid_grant: AADSTS65001");
        }, subscription, (_, _, _) =>
        {
            Interlocked.Increment(ref connects);
            throw new WebSocketException("never reached");
        }, time, log.Enqueue);
        signal.StateChanged += () => states.Enqueue(signal.State);

        signal.Start();
        await Until(() => signal.State == ChatSignalState.NotReady);
        Assert.Equal("Not set up yet.", signal.Problem);
        await Task.Delay(50); // into its wait

        // Not every few seconds, as after a drop: 59 minutes on it has still tried once.
        for (var i = 0; i < 59; i++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(5);
        }
        Assert.Equal(1, tries);
        time.Advance(TimeSpan.FromMinutes(2));
        await Until(() => tries == 2);

        // Asked (Settings saved, Test, chat allowed): at once, then waits again.
        await Task.Delay(50);
        signal.Retry();
        await Until(() => tries == 3);
        await Task.Delay(100);
        Assert.Equal(3, tries);

        Assert.Equal(0, connects); // never as far as the relay
        Assert.DoesNotContain(ChatSignalState.Down, states); // never Down: no toast
        Assert.Equal(ChatSignalState.NotReady, signal.State);
        Assert.Single(log, l => l.Contains("not ready")); // one line, not one per try
        Assert.Contains("AADSTS65001", log.Single(l => l.Contains("not ready")));
        signal.Stop();
        Assert.Equal(ChatSignalState.Off, signal.State);
    }

    [Fact]
    public async Task Retry_skips_the_wait_after_a_drop_and_does_nothing_once_stopped()
    {
        var s = new Setup { Fail = n => n == 1 ? new WebSocketException("connection refused") : null };
        s.Http.Respond(ChatSubscriptionTests.Made("sub-1", Now + ChatSubscription.Life), HttpStatusCode.Created);
        s.Signal.Start();
        await Until(() => s.Signal.State == ChatSignalState.Down);
        await Task.Delay(50);

        s.Signal.Retry(); // no time passes: the retry connects
        var server = await s.ServerAsync(1);
        Assert.Equal("hello", (await NextAsync(server)).Type);
        Assert.Equal(2, s.Connects.Count);
        s.Signal.Stop();
        s.Signal.Retry();
        Assert.Equal(ChatSignalState.Off, s.Signal.State);
    }
}

public class ChatDeliveryTests
{
    [Fact]
    public void The_relay_is_the_default_and_settings_from_before_keep_their_choice()
    {
        Assert.Equal(ChatDelivery.Relay, ChatDelivery.Of(new CrewSettings()));
        Assert.Equal("", new CrewSettings().TeamsChatRelayUrl); // empty: the built-in relay
        // Saved before Delivery existed: Checking on stays Checking; off was "no relay" and is now the built-in relay.
        Assert.Equal(ChatDelivery.Checking, ChatDelivery.Of(new CrewSettings { TeamsChatChecks = true }));
        Assert.Equal(ChatDelivery.Relay, ChatDelivery.Of(new CrewSettings { TeamsChatChecks = false, TeamsChatRelayUrl = "" }));
        // Chosen: as chosen, whatever the old flag says.
        Assert.Equal(ChatDelivery.Off, ChatDelivery.Of(new CrewSettings { TeamsChatDelivery = "off", TeamsChatChecks = true }));
        Assert.Equal(ChatDelivery.Relay, ChatDelivery.Of(new CrewSettings { TeamsChatDelivery = "Relay", TeamsChatChecks = true }));
        Assert.Equal(ChatDelivery.Checking, ChatDelivery.Of(new CrewSettings { TeamsChatDelivery = "checking" }));
        // Something unknown (a newer Crew's choice): read as if unset.
        Assert.Equal(ChatDelivery.Checking, ChatDelivery.Of(new CrewSettings { TeamsChatDelivery = "push", TeamsChatChecks = true }));
    }

    [Fact]
    public void Off_runs_neither_the_relay_nor_the_checker()
    {
        var off = new CrewSettings { TeamsChatDelivery = ChatDelivery.Off };
        Assert.False(ChatDelivery.Relays(off));
        Assert.False(ChatDelivery.Checks(off));
        Assert.False(ChatDelivery.Relays(new CrewSettings { TeamsChatDelivery = ChatDelivery.Off, TeamsChatRelayUrl = "https://relay.example.com" }));

        Assert.True(ChatDelivery.Relays(new CrewSettings()));
        Assert.False(ChatDelivery.Checks(new CrewSettings()));
        var checking = new CrewSettings { TeamsChatDelivery = ChatDelivery.Checking };
        Assert.True(ChatDelivery.Checks(checking));
        Assert.False(ChatDelivery.Relays(checking));
    }

    [Fact]
    public void An_empty_relay_address_is_the_built_in_one()
    {
        const string builtIn = "https://built-in-relay.example.com";
        Assert.Equal(builtIn, ChatDelivery.RelayUrl("", builtIn));
        Assert.Equal(builtIn, ChatDelivery.RelayUrl("   ", builtIn));
        Assert.Equal(builtIn, ChatDelivery.RelayUrl(null, builtIn));
        Assert.Equal("https://other.example.com", ChatDelivery.RelayUrl(" https://other.example.com/ ", builtIn));

        // Settings keeps "" for the built-in one, typed out or left empty, so it follows when that address moves.
        Assert.Equal("", ChatDelivery.StoredRelayUrl("", builtIn));
        Assert.Equal("", ChatDelivery.StoredRelayUrl("https://BUILT-IN-relay.example.com/", builtIn));
        Assert.Equal("https://other.example.com", ChatDelivery.StoredRelayUrl("https://other.example.com/", builtIn));
    }

    [Fact]
    public void The_built_in_relay_is_one_https_constant_beside_the_app_registration()
    {
        var app = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Crew.App"));
        var clock = File.ReadAllText(Path.Combine(app, "Services", "TeamsClock.cs"));
        var m = System.Text.RegularExpressions.Regex.Match(clock, "public const string DefaultChatRelayUrl = \"([^\"]+)\";");
        Assert.True(m.Success, "TeamsClock.DefaultChatRelayUrl not found");
        Assert.Contains("DefaultClientId", clock[..m.Index]); // next to the tenant and client ids
        var url = m.Groups[1].Value;
        Assert.Null(ChatRelaySignal.UrlError(url));
        Assert.StartsWith("https://", url);
        Assert.Equal("wss", ChatRelaySignal.ListenUri(url).Scheme);

        // Written once: every other place goes through the constant.
        var host = new Uri(url).Host;
        var src = Path.GetFullPath(Path.Combine(app, ".."));
        var holders = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Where(f => File.ReadAllText(f).Contains(host, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal([Path.Combine(app, "Services", "TeamsClock.cs")], holders);
    }

    [Fact]
    public void A_refused_relay_sign_in_is_logged_by_its_codes_only()
    {
        var said = ChatRelayException.SignInDetail("MsalUiRequiredException", "invalid_grant",
            "AADSTS65001: The user or administrator has not consented to use the application. User account 'someone@company.example' ... AADSTS65001");
        Assert.Equal("MsalUiRequiredException invalid_grant AADSTS65001", said);
        Assert.Equal("MsalServiceException invalid_scope AADSTS650053 AADSTS70011",
            ChatRelayException.SignInDetail("MsalServiceException", "invalid_scope", "AADSTS650053: no scope 'ChatRelay.Listen'. AADSTS70011: invalid scope."));
        Assert.Equal("MsalUiRequiredException no_account", ChatRelayException.SignInDetail("MsalUiRequiredException", "no_account", "No Microsoft account connected."));
    }

    [Fact]
    public void A_settings_file_from_before_reads_its_delivery()
    {
        var dir = Path.Combine(Path.GetTempPath(), "crew-delivery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, """{"teamsChatChecks":true,"teamsChatRelayUrl":""}""");
            Assert.Equal(ChatDelivery.Checking, ChatDelivery.Of(new SettingsStore(path).Load()));
            File.WriteAllText(path, """{"teamsChatChecks":false,"teamsChatRelayUrl":""}""");
            Assert.Equal(ChatDelivery.Relay, ChatDelivery.Of(new SettingsStore(path).Load()));
        }
        finally { Directory.Delete(dir, true); }
    }
}
