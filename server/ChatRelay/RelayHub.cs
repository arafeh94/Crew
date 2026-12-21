using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Crew.Core.Teams;

namespace Crew.ChatRelay;

/// <summary>One Crew's open socket: whose it is, what waits to be sent to it, and until when its sign-in holds.</summary>
public sealed class Listener
{
    private readonly Queue<DateTimeOffset> _hellos = new();

    internal Listener(string userId, string logName, DateTimeOffset expires, int queue)
    {
        UserId = userId;
        LogName = logName;
        Expires = expires;
        Outbox = Channel.CreateBounded<string>(new BoundedChannelOptions(queue) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    }

    /// <summary>The user's Microsoft Entra object id (the token's oid: Graph's user id).</summary>
    public string UserId { get; }

    /// <summary>When the token the socket last showed runs out.</summary>
    public DateTimeOffset Expires { get; internal set; }

    /// <summary>Frames waiting to be sent, oldest let go first when the socket stops reading.</summary>
    public Channel<string> Outbox { get; }

    /// <summary>The user as the log shows them: a pseudonym of this run (<see cref="RelayHub.LogName"/>), never the id itself.</summary>
    public string LogName { get; }

    /// <summary>Whether one more hello fits in the last minute's <paramref name="perMinute"/> (one socket reads its own frames: no lock).</summary>
    internal bool TakeHello(DateTimeOffset now, int perMinute)
    {
        while (_hellos.Count > 0 && now - _hellos.Peek() >= TimeSpan.FromMinutes(1)) _hellos.Dequeue();
        if (_hellos.Count >= perMinute) return false;
        _hellos.Enqueue(now);
        return true;
    }
}

/// <summary>
/// Who gets which of Graph's notices, in memory only (nothing is written to disk). Each Crew registers its
/// subscription (id and clientState hash) on its socket; a notice goes to every open socket of each person who
/// registered that subscription id with the hash of the notice's clientState. A registration is the person's own: one
/// person registering an id never stops another from registering the same id (only the one whose clientState matches
/// hears the notices). Everything else is dropped: a subscription nobody registered, a clientState that doesn't match,
/// another tenant, a person with no socket open (Crew catches up when it connects again).
/// </summary>
public sealed class RelayHub : IDisposable
{
    /// <summary>A registration is kept this long after its last hello (a subscription lasts three days at most).</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(3) + TimeSpan.FromHours(1);

    /// <summary>How often registrations that ran out are let go (a delivery skips them before that).</summary>
    public static readonly TimeSpan PruneEvery = TimeSpan.FromMinutes(10);

    /// <summary>One person's registration of a subscription: the clientState's SHA-256 and until when it is kept.</summary>
    private sealed record Registration(byte[] Hash, DateTimeOffset Until);

    /// <summary>One person: their open sockets and the subscriptions they registered (by id).</summary>
    private sealed class Person
    {
        public List<Listener> Sockets { get; } = [];
        public Dictionary<string, Registration> Subscriptions { get; } = new(StringComparer.Ordinal);
        public bool Empty => Sockets.Count == 0 && Subscriptions.Count == 0;
    }

    private readonly RelayOptions _options;
    private readonly TimeProvider _time;
    private readonly ITimer _prune;
    private readonly byte[] _logKey = RandomNumberGenerator.GetBytes(32);
    private readonly object _gate = new();
    private readonly Dictionary<string, Person> _people = new(StringComparer.Ordinal);
    /// <summary>Each registered subscription id: the people who registered it (almost always one).</summary>
    private readonly Dictionary<string, HashSet<string>> _registrants = new(StringComparer.Ordinal);
    private int _sockets;
    private int _registrations;

    public RelayHub(RelayOptions options, TimeProvider time)
    {
        _options = options;
        _time = time;
        _prune = time.CreateTimer(_ => Prune(), null, PruneEvery, PruneEvery);
    }

    public int Sockets { get { lock (_gate) return _sockets; } }
    public int Users { get { lock (_gate) return _people.Values.Count(p => p.Sockets.Count > 0); } }
    public int Subscriptions { get { lock (_gate) return _registrations; } }

    public enum OpenRefusal { None, UserFull, ServerFull }

    /// <summary>A new socket for this person, or the reason it can't open (too many for them, or for the relay).</summary>
    public (Listener? Listener, OpenRefusal Refusal) Open(string userId, DateTimeOffset expires)
    {
        lock (_gate)
        {
            var person = _people.GetValueOrDefault(userId);
            if (person?.Sockets.Count >= _options.MaxSocketsPerUser) return (null, OpenRefusal.UserFull);
            if (_sockets >= _options.MaxSockets) return (null, OpenRefusal.ServerFull);
            var l = new Listener(userId, LogName(userId), expires, _options.MaxQueuedPerSocket);
            if (person is null) _people[userId] = person = new Person();
            person.Sockets.Add(l);
            _sockets++;
            return (l, OpenRefusal.None);
        }
    }

    public void Close(Listener l)
    {
        lock (_gate)
        {
            if (_people.TryGetValue(l.UserId, out var person) && person.Sockets.Remove(l))
            {
                _sockets--;
                if (person.Empty) _people.Remove(l.UserId);
            }
        }
        l.Outbox.Writer.TryComplete();
    }

    /// <summary>
    /// The subscriptions a socket says are its person's: kept as that person's for <see cref="KeepFor"/>, so a notice
    /// still reaches their other Crew after this socket closes. Never refused because someone else registered the same
    /// id. Returns why not, or null when all were taken. Only this person's registrations are looked at.
    /// </summary>
    public string? Register(Listener l, IReadOnlyList<ChatRelayWire.Registration> subscriptions)
    {
        if (subscriptions.Count > _options.MaxSubscriptionsPerUser) return "Too many subscriptions.";
        var hashes = new byte[subscriptions.Count][];
        for (var i = 0; i < subscriptions.Count; i++)
            if (subscriptions[i].Id.Length is 0 or > 200 || Hash(subscriptions[i].ClientStateHash) is not { } hash) return "A subscription id or hash isn't valid.";
            else hashes[i] = hash;
        var until = _time.GetUtcNow() + KeepFor;
        lock (_gate)
        {
            if (!_people.TryGetValue(l.UserId, out var person)) _people[l.UserId] = person = new Person();
            for (var i = 0; i < subscriptions.Count; i++)
            {
                var id = subscriptions[i].Id;
                if (!person.Subscriptions.ContainsKey(id))
                {
                    _registrations++;
                    if (!_registrants.TryGetValue(id, out var who)) _registrants[id] = who = new HashSet<string>(StringComparer.Ordinal);
                    who.Add(l.UserId);
                }
                person.Subscriptions[id] = new Registration(hashes[i], until);
            }
            // One person's oldest registrations go first past the limit (PCs long gone).
            if (person.Subscriptions.Count > _options.MaxSubscriptionsPerUser)
                foreach (var old in person.Subscriptions.OrderByDescending(kv => kv.Value.Until).Skip(_options.MaxSubscriptionsPerUser).Select(kv => kv.Key).ToList())
                    Unregister(l.UserId, person, old);
        }
        return null;
    }

    public enum Outcome { Delivered, OtherTenant, Unknown, WrongClientState, Offline }

    /// <summary>
    /// One of Graph's notices: queued for each open socket of every person who registered its subscription with the
    /// hash of its clientState. Returns what happened and to how many sockets. Never waits: the sockets send on their own.
    /// </summary>
    public (Outcome Outcome, int Sockets) Deliver(GraphNotice n)
    {
        if (n.TenantId is { } tenant && !tenant.Equals(_options.TenantId, StringComparison.OrdinalIgnoreCase)) return (Outcome.OtherTenant, 0);
        var state = n.ClientState is null ? null : SHA256.HashData(Encoding.UTF8.GetBytes(n.ClientState));
        var now = _time.GetUtcNow();
        List<Listener> to = [];
        bool known = false, matched = false;
        lock (_gate)
        {
            if (!_registrants.TryGetValue(n.SubscriptionId, out var who)) return (Outcome.Unknown, 0);
            foreach (var user in who)
            {
                var person = _people[user];
                var r = person.Subscriptions[n.SubscriptionId];
                if (r.Until < now) continue;
                known = true;
                if (state is null || !CryptographicOperations.FixedTimeEquals(state, r.Hash)) continue;
                matched = true;
                to.AddRange(person.Sockets);
            }
        }
        if (!known) return (Outcome.Unknown, 0);
        if (!matched) return (Outcome.WrongClientState, 0);
        if (to.Count == 0) return (Outcome.Offline, 0);
        var frame = ChatRelayWire.NoticeFrame(n.ForCrew());
        foreach (var l in to) l.Outbox.Writer.TryWrite(frame);
        return (Outcome.Delivered, to.Count);
    }

    /// <summary>Lets go of the registrations that ran out, and of people with nothing left (on a timer, every <see cref="PruneEvery"/>).</summary>
    public void Prune()
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            foreach (var (user, person) in _people.ToList())
            {
                foreach (var gone in person.Subscriptions.Where(kv => kv.Value.Until < now).Select(kv => kv.Key).ToList()) Unregister(user, person, gone);
                if (person.Empty) _people.Remove(user);
            }
        }
    }

    /// <summary>Takes one person's registration out of both indexes (under the lock).</summary>
    private void Unregister(string user, Person person, string id)
    {
        if (!person.Subscriptions.Remove(id)) return;
        _registrations--;
        if (_registrants.TryGetValue(id, out var who) && who.Remove(user) && who.Count == 0) _registrants.Remove(id);
    }

    /// <summary>A clientState hash as sent (SHA-256, base64) as its 32 bytes, or null when it isn't one.</summary>
    private static byte[]? Hash(string hash)
    {
        var bytes = new byte[32];
        return Convert.TryFromBase64String(hash, bytes, out var n) && n == 32 ? bytes : null;
    }

    /// <summary>
    /// A person in the log: the first 8 hex digits of an HMAC-SHA256 of their id, with a key made when the relay starts.
    /// The same person has the same name for the whole run (enough to follow their sockets), and a name can't be matched
    /// to the tenant's list of users, nor to the same person in another run's log.
    /// </summary>
    public string LogName(string userId) => Convert.ToHexString(HMACSHA256.HashData(_logKey, Encoding.UTF8.GetBytes(userId)))[..8].ToLowerInvariant();

    public void Dispose() => _prune.Dispose();
}
