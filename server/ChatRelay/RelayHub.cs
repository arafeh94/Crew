using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Crew.Core.Teams;

namespace Crew.ChatRelay;

/// <summary>One Crew's open socket: whose it is, what waits to be sent to it, and until when its sign-in holds.</summary>
public sealed class Listener
{
    internal Listener(string userId, DateTimeOffset expires, int queue)
    {
        UserId = userId;
        Expires = expires;
        Outbox = Channel.CreateBounded<string>(new BoundedChannelOptions(queue) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    }

    /// <summary>The user's Microsoft Entra object id (the token's oid: Graph's user id).</summary>
    public string UserId { get; }

    /// <summary>When the token the socket last showed runs out.</summary>
    public DateTimeOffset Expires { get; internal set; }

    /// <summary>Frames waiting to be sent, oldest let go first when the socket stops reading.</summary>
    public Channel<string> Outbox { get; }

    /// <summary>The user as the log shows them: a short hash, never the id itself.</summary>
    public string LogName => RelayHub.LogName(UserId);
}

/// <summary>
/// Who gets which of Graph's notices, in memory only (nothing is written to disk). Each Crew registers its
/// subscription (id and clientState hash) on its socket; a notice goes to every open socket of the person who
/// registered that subscription, and only when its clientState matches the hash. Everything else is dropped: a
/// subscription nobody registered, a clientState that doesn't match, another tenant, a person with no socket open
/// (Crew catches up when it connects again).
/// </summary>
public sealed class RelayHub(RelayOptions options, TimeProvider time)
{
    /// <summary>A registration is kept this long after its last hello (a subscription lasts three days at most).</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(3) + TimeSpan.FromHours(1);

    private sealed record Owner(string UserId, string Hash, DateTimeOffset Until);

    private readonly object _gate = new();
    private readonly Dictionary<string, Owner> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Listener>> _sockets = new(StringComparer.Ordinal);

    public int Sockets { get { lock (_gate) return _sockets.Values.Sum(l => l.Count); } }
    public int Users { get { lock (_gate) return _sockets.Count; } }
    public int Subscriptions { get { lock (_gate) return _subscriptions.Count; } }

    public enum OpenRefusal { None, UserFull, ServerFull }

    /// <summary>A new socket for this person, or the reason it can't open (too many for them, or for the relay).</summary>
    public (Listener? Listener, OpenRefusal Refusal) Open(string userId, DateTimeOffset expires)
    {
        lock (_gate)
        {
            var mine = _sockets.GetValueOrDefault(userId);
            if (mine?.Count >= options.MaxSocketsPerUser) return (null, OpenRefusal.UserFull);
            if (_sockets.Values.Sum(l => l.Count) >= options.MaxSockets) return (null, OpenRefusal.ServerFull);
            var l = new Listener(userId, expires, options.MaxQueuedPerSocket);
            if (mine is null) _sockets[userId] = mine = [];
            mine.Add(l);
            return (l, OpenRefusal.None);
        }
    }

    public void Close(Listener l)
    {
        lock (_gate)
        {
            if (_sockets.TryGetValue(l.UserId, out var mine) && mine.Remove(l) && mine.Count == 0) _sockets.Remove(l.UserId);
        }
        l.Outbox.Writer.TryComplete();
    }

    /// <summary>
    /// The subscriptions a socket says are its person's. One already registered by someone else (and not run out)
    /// is refused: returns why, or null when all were taken. Kept for <see cref="KeepFor"/>, so a notice for this
    /// person still reaches their other Crew after this socket closes.
    /// </summary>
    public string? Register(Listener l, IReadOnlyList<ChatRelayWire.Registration> subscriptions)
    {
        if (subscriptions.Count > options.MaxSubscriptionsPerUser) return "Too many subscriptions.";
        foreach (var r in subscriptions)
            if (r.Id.Length is 0 or > 200 || !ValidHash(r.ClientStateHash)) return "A subscription id or hash isn't valid.";
        var now = time.GetUtcNow();
        lock (_gate)
        {
            Prune(now);
            foreach (var r in subscriptions)
                if (_subscriptions.TryGetValue(r.Id, out var had) && had.UserId != l.UserId) return "A subscription is registered by someone else.";
            foreach (var r in subscriptions) _subscriptions[r.Id] = new Owner(l.UserId, r.ClientStateHash, now + KeepFor);
            // One person's oldest registrations go first past the limit (PCs long gone).
            var theirs = _subscriptions.Where(kv => kv.Value.UserId == l.UserId).OrderByDescending(kv => kv.Value.Until).ToList();
            foreach (var old in theirs.Skip(options.MaxSubscriptionsPerUser)) _subscriptions.Remove(old.Key);
        }
        return null;
    }

    public enum Outcome { Delivered, OtherTenant, Unknown, WrongClientState, Offline }

    /// <summary>
    /// One of Graph's notices: queued for each open socket of the person whose subscription it is when its
    /// clientState matches. Returns what happened and to how many sockets. Never waits: the sockets send on their own.
    /// </summary>
    public (Outcome Outcome, int Sockets) Deliver(GraphNotice n)
    {
        if (n.TenantId is { } tenant && !tenant.Equals(options.TenantId, StringComparison.OrdinalIgnoreCase)) return (Outcome.OtherTenant, 0);
        List<Listener> to;
        lock (_gate)
        {
            if (!_subscriptions.TryGetValue(n.SubscriptionId, out var owner) || owner.Until < time.GetUtcNow()) return (Outcome.Unknown, 0);
            if (!ChatRelayWire.Matches(n.ClientState, owner.Hash)) return (Outcome.WrongClientState, 0);
            if (!_sockets.TryGetValue(owner.UserId, out var open) || open.Count == 0) return (Outcome.Offline, 0);
            to = [.. open];
        }
        var frame = ChatRelayWire.NoticeFrame(n.ForCrew());
        foreach (var l in to) l.Outbox.Writer.TryWrite(frame);
        return (Outcome.Delivered, to.Count);
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var gone in _subscriptions.Where(kv => kv.Value.Until < now).Select(kv => kv.Key).ToList()) _subscriptions.Remove(gone);
    }

    private static bool ValidHash(string hash)
    {
        Span<byte> bytes = stackalloc byte[32];
        return Convert.TryFromBase64String(hash, bytes, out var n) && n == 32;
    }

    /// <summary>A person in the log: the first 8 hex digits of their id's SHA-256, enough to follow one socket.</summary>
    public static string LogName(string userId) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId)))[..8].ToLowerInvariant();
}
