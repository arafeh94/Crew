using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Settings;

namespace Crew.Core.Teams;

/// <summary>
/// The subscription Crew keeps at Graph for the Crew chat relay: its id, the clientState Graph sends back with each
/// notification (a secret: kept in Windows Credential Manager, never in settings.json or the log), when it ends, whose
/// it is and which relay it sends to.
/// </summary>
/// <param name="Granted">When Graph granted <paramref name="Expires"/> (made or renewed it); null in a state saved before
/// Crew kept it, which is then taken as a grant of <see cref="ChatSubscription.Life"/>.</param>
public sealed record ChatSubscriptionState(string Id, string ClientState, DateTimeOffset Expires, string UserId, string RelayUrl, DateTimeOffset? Granted = null)
{
    /// <summary>What the relay is told about it: the id and the clientState's hash.</summary>
    public ChatRelayWire.Registration Registration => new(Id, ChatRelayWire.Hash(ClientState));

    /// <summary>
    /// When to renew it: two-thirds into the life Graph granted (whatever that was: three days, an hour…), and at least
    /// <see cref="ChatSubscription.RenewLead"/> before it ends, but no sooner than <see cref="ChatSubscription.RenewGap"/>
    /// after the grant.
    /// </summary>
    public DateTimeOffset RenewAt
    {
        get
        {
            var from = Granted ?? Expires - ChatSubscription.Life;
            var at = from + (Expires - from) * 2 / 3;
            if (at > Expires - ChatSubscription.RenewLead) at = Expires - ChatSubscription.RenewLead;
            return at < from + ChatSubscription.RenewGap ? from + ChatSubscription.RenewGap : at;
        }
    }
}

/// <summary>
/// Keeps one Graph subscription to all of the user's chat messages pointed at the Crew chat relay: asks for an end
/// near Graph's limit for chat messages (<see cref="MaxLife"/>, three days), keeps the end Graph actually grants (some
/// of Microsoft's pages say an hour), renews it two-thirds into that (<see cref="ChatSubscriptionState.RenewAt"/>),
/// makes it again when Graph removed it (subscriptionRemoved) or no longer knows it (404), and answers Graph's
/// reauthorizationRequired with a renewal. Its id and clientState stay in the secret store between runs, so a restart
/// keeps the same subscription. A renewal Graph refuses (a 403 after a consent change, a 429, an outage) is tried again
/// later and later (<see cref="RetryAt"/>: 2, 4, 8 … <see cref="RetryMax"/> minutes, never before a 429's Retry-After),
/// however often the subscription is checked, while the running one keeps working. One call at a time.
/// </summary>
public sealed class ChatSubscription(Func<CancellationToken, Task<ChatClient>> client, ISecretStore secrets, TimeProvider? time = null, Action<string>? log = null)
{
    /// <summary>The longest a chat message subscription may last (Graph: 4,320 minutes).</summary>
    public static readonly TimeSpan MaxLife = TimeSpan.FromMinutes(4320);
    /// <summary>What Crew asks for: the limit, less half an hour so clocks a little apart don't make Graph refuse it.</summary>
    public static readonly TimeSpan Life = MaxLife - TimeSpan.FromMinutes(30);
    /// <summary>A renewal comes at least this long before the end, however short the grant.</summary>
    public static readonly TimeSpan RenewLead = TimeSpan.FromMinutes(5);
    /// <summary>…and no sooner than this after the grant, so a very short one isn't renewed over and over.</summary>
    public static readonly TimeSpan RenewGap = TimeSpan.FromMinutes(1);
    /// <summary>A refused try waits 2, 4, 8 … minutes before the next, this at most…</summary>
    public static readonly TimeSpan RetryMax = TimeSpan.FromMinutes(30);
    /// <summary>…and at least this.</summary>
    public static readonly TimeSpan RetryMin = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // Renewals of one subscription Graph refused in a row, the last refusal, and when the next try may go (all reset by
    // a renewal or a new subscription).
    private int _refusals;
    private string? _refusedId;
    private ChatResult<DateTimeOffset>? _refused;
    private DateTimeOffset _retryAt;

    /// <summary>The wait after the <paramref name="refusals"/>th refused try in a row: 2, 4, 8, 16 minutes, then <see cref="RetryMax"/>.</summary>
    public static TimeSpan RetryWait(int refusals) =>
        TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Clamp(refusals, 1, 10)), RetryMax.TotalMinutes));

    /// <summary>
    /// When to try a refused renewal of <paramref name="had"/> again: after <see cref="RetryWait"/>, but by the last
    /// moment a renewal still helps (<see cref="RenewLead"/> before its end); never sooner than <see cref="RetryMin"/>,
    /// nor than Graph's Retry-After (<paramref name="retryAfter"/>, a 429's, which wins over that last moment).
    /// </summary>
    public static DateTimeOffset RetryAt(DateTimeOffset now, ChatSubscriptionState had, int refusals, TimeSpan? retryAfter)
    {
        var at = now + RetryWait(refusals);
        var last = had.Expires - RenewLead;
        if (at > last) at = last;
        var soonest = now + (retryAfter is { } graph && graph > RetryMin ? graph : RetryMin);
        return at < soonest ? soonest : at;
    }

    /// <summary>The subscription as last kept, or null when there is none.</summary>
    public ChatSubscriptionState? Current => Load();

    public static string NotifyUrl(string relayUrl) => relayUrl.TrimEnd('/') + ChatRelayWire.NotifyPath;
    public static string LifecycleUrl(string relayUrl) => relayUrl.TrimEnd('/') + ChatRelayWire.LifecyclePath;

    /// <summary>A new clientState: 32 random bytes, base64url (43 characters; Graph takes 128 at most).</summary>
    public static string NewClientState() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// The subscription, ready for <paramref name="relayUrl"/>: the kept one while it lasts (renewed once past its
    /// <see cref="ChatSubscriptionState.RenewAt"/>), else a new one. One for another account or another relay is deleted
    /// first. The caller checks again at <see cref="ChatSubscriptionState.RenewAt"/>.
    /// <para>
    /// A renewal Graph refuses (anything but 404, which makes a new one) leaves the kept one as it is: it still runs.
    /// The result then says so: the kept one as its Value, not Ok, with the refusal's problem and, as RetryAfter, the wait
    /// until the renewal is tried again (<see cref="RetryAt"/>). A check before then asks Graph nothing and says the same.
    /// </para>
    /// </summary>
    public async Task<ChatResult<ChatSubscriptionState>> EnsureAsync(string relayUrl, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var c = await client(ct);
            var now = _time.GetUtcNow();
            var had = Load();
            if (had is not null && (had.UserId != c.MyUserId || !SameUrl(had.RelayUrl, relayUrl)))
            {
                log?.Invoke("chat relay: subscription for another account or relay, replaced");
                await c.DeleteSubscriptionAsync(had.Id, ct);
                Clear();
                had = null;
            }
            if (had is not null && had.Expires > now + TimeSpan.FromMinutes(1))
            {
                if (now < had.RenewAt) return ChatResult<ChatSubscriptionState>.Of(had);
                if (_refused is { } waiting && _refusedId == had.Id && now < _retryAt) return Kept(had, waiting, now); // backing off: Graph isn't asked
                var renewed = await RenewAsync(c, had, now, ct);
                if (renewed.Ok) return renewed;
                if (renewed.Problem != ChatProblem.NotFound) return Kept(had, _refused!, now);
            }
            return await CreateAsync(c, relayUrl, now, ct);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// One of Graph's lifecycle events for the kept subscription: reauthorizationRequired renews it (which reauthorizes
    /// it too), subscriptionRemoved makes it again, missed changes nothing here (the caller catches up). Returns the
    /// subscription as it is after.
    /// </summary>
    public async Task<ChatResult<ChatSubscriptionState>> LifecycleAsync(string lifecycleEvent, string relayUrl, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var c = await client(ct);
            var now = _time.GetUtcNow();
            var had = Load();
            switch (lifecycleEvent)
            {
                case ChatRelayWire.ReauthorizationRequired when had is not null:
                    var renewed = await RenewAsync(c, had, now, ct);
                    return renewed.Problem == ChatProblem.NotFound ? await CreateAsync(c, relayUrl, now, ct) : renewed;
                case ChatRelayWire.ReauthorizationRequired:
                case ChatRelayWire.SubscriptionRemoved:
                    log?.Invoke($"chat relay: Graph says {lifecycleEvent}, subscribing again");
                    Clear();
                    return await CreateAsync(c, relayUrl, now, ct);
                default:
                    return had is null ? new(null, ChatProblem.NotFound, "No subscription.") : ChatResult<ChatSubscriptionState>.Of(had);
            }
        }
        finally { _gate.Release(); }
    }

    /// <summary>Deletes the subscription at Graph (when it can) and forgets it: signing out, or the relay turned off.</summary>
    public async Task ForgetAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Load() is not { } had) return;
            Clear();
            try
            {
                var deleted = await (await client(ct)).DeleteSubscriptionAsync(had.Id, ct);
                if (!deleted.Ok && deleted.Problem != ChatProblem.NotFound) log?.Invoke($"chat relay: delete subscription: {deleted.Problem}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // No token any more (signed out first): Graph ends it within three days on its own.
                log?.Invoke("chat relay: delete subscription: " + ex.GetType().Name);
            }
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Renews <paramref name="had"/>. A refusal (but 404: Graph lost it, a new one follows) is counted and sets when the
    /// next try may go (<see cref="RetryAt"/>); a renewal resets that.
    /// </summary>
    private async Task<ChatResult<ChatSubscriptionState>> RenewAsync(ChatClient c, ChatSubscriptionState had, DateTimeOffset now, CancellationToken ct)
    {
        var renewed = await c.RenewSubscriptionAsync(had.Id, now + Life, ct);
        if (renewed.Ok)
        {
            Calm();
            return ChatResult<ChatSubscriptionState>.Of(Save(had with { Expires = renewed.Value, Granted = now }));
        }
        if (renewed.Problem == ChatProblem.NotFound)
        {
            Calm();
            log?.Invoke("chat relay: renew subscription: Graph no longer has it");
            return renewed.As<ChatSubscriptionState>();
        }
        if (_refusedId != had.Id) Calm();
        _refusals++;
        _refusedId = had.Id;
        _refused = renewed;
        _retryAt = RetryAt(now, had, _refusals, renewed.RetryAfter);
        log?.Invoke($"chat relay: renew subscription: {renewed.Problem} ({_refusals} in a row); again in {(_retryAt - now).TotalMinutes:0} min");
        return renewed.As<ChatSubscriptionState>();
    }

    /// <summary>The kept subscription whose renewal Graph refused: still its Value, with the refusal and the wait until the next try.</summary>
    private ChatResult<ChatSubscriptionState> Kept(ChatSubscriptionState had, ChatResult<DateTimeOffset> refused, DateTimeOffset now) =>
        new(had, refused.Problem, refused.Error, _retryAt > now ? _retryAt - now : TimeSpan.Zero);

    /// <summary>No refusals pending: the next renewal goes when it is due.</summary>
    private void Calm()
    {
        _refusals = 0;
        _refusedId = null;
        _refused = null;
        _retryAt = default;
    }

    /// <summary>
    /// A new subscription with a new clientState. When Graph already has one for these chats (409: Crew on another PC
    /// of the same user, or one whose clientState this PC lost), that one is deleted and this one made: the relay
    /// hands a user's notifications to every Crew the user has open, so the other PC still hears them.
    /// </summary>
    private async Task<ChatResult<ChatSubscriptionState>> CreateAsync(ChatClient c, string relayUrl, DateTimeOffset now, CancellationToken ct)
    {
        var clientState = NewClientState();
        var made = await c.SubscribeAsync(NotifyUrl(relayUrl), LifecycleUrl(relayUrl), clientState, now + Life, ct);
        if (made.Problem == ChatProblem.Conflict)
        {
            var list = await c.SubscriptionsAsync(ct);
            var mine = ChatClient.AllMessages(c.MyUserId);
            foreach (var s in list.Value ?? [])
                if (s.Resource.Equals(mine, StringComparison.OrdinalIgnoreCase) || s.Resource.Equals(mine.TrimStart('/'), StringComparison.OrdinalIgnoreCase))
                    await c.DeleteSubscriptionAsync(s.Id, ct);
            log?.Invoke("chat relay: Graph had a subscription for these chats already; replaced it");
            made = await c.SubscribeAsync(NotifyUrl(relayUrl), LifecycleUrl(relayUrl), clientState, now + Life, ct);
        }
        if (!made.Ok)
        {
            log?.Invoke($"chat relay: subscribe: {made.Problem}");
            return made.As<ChatSubscriptionState>();
        }
        var sub = made.Value!;
        Calm();
        log?.Invoke($"chat relay: subscribed until {sub.Expires:yyyy-MM-dd HH:mm} UTC");
        return ChatResult<ChatSubscriptionState>.Of(Save(new ChatSubscriptionState(sub.Id, clientState, sub.Expires, c.MyUserId, relayUrl, now)));
    }

    private static bool SameUrl(string a, string b) => string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private ChatSubscriptionState? Load()
    {
        if (secrets.Get(SecretNames.TeamsChatRelay) is not { Length: > 0 } text) return null;
        try
        {
            var o = JsonNode.Parse(text);
            var id = (string?)o?["id"];
            var state = (string?)o?["clientState"];
            var user = (string?)o?["userId"];
            var url = (string?)o?["relayUrl"];
            var expires = o?["expires"] is JsonValue v && v.TryGetValue<DateTimeOffset>(out var e) ? e : DateTimeOffset.MinValue;
            DateTimeOffset? granted = o?["granted"] is JsonValue g && g.TryGetValue<DateTimeOffset>(out var at) ? at : null;
            return id is { Length: > 0 } && state is { Length: > 0 } && user is not null && url is not null
                ? new ChatSubscriptionState(id, state, expires, user, url, granted) : null;
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private void Clear()
    {
        secrets.Remove(SecretNames.TeamsChatRelay);
        Calm();
    }

    private ChatSubscriptionState Save(ChatSubscriptionState state)
    {
        secrets.Set(SecretNames.TeamsChatRelay, new JsonObject
        {
            ["id"] = state.Id,
            ["clientState"] = state.ClientState,
            ["expires"] = state.Expires,
            ["granted"] = state.Granted,
            ["userId"] = state.UserId,
            ["relayUrl"] = state.RelayUrl,
        }.ToJsonString());
        return state;
    }
}
