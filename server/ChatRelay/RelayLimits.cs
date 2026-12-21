using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Crew.ChatRelay;

/// <summary>Why the relay turned something away, as the minute's line (<see cref="RelayTally"/>) counts it.</summary>
public enum Refusal
{
    /// <summary>A post to /graph/* over its address's <see cref="RelayOptions.GraphPostsPerMinute"/>.</summary>
    GraphPosts,
    /// <summary>A socket connect over its address's <see cref="RelayOptions.ConnectsPerMinute"/>.</summary>
    Connects,
    /// <summary>A socket connect while the minute's <see cref="RelayOptions.RefusedConnectsPerMinute"/> were spent.</summary>
    RefusedCap,
    /// <summary>A socket connect without a good sign-in (no token, or one the relay doesn't take).</summary>
    SignIn,
    /// <summary>A socket connect whose sign-in couldn't be checked: Microsoft's keys couldn't be read.</summary>
    KeysUnreadable,
}

/// <summary>
/// What the relay turned away, counted as it happens and written as one Information line a minute, only when there was
/// any. Each refusal on its own logs at Debug at most, so a flood (Graph over its limit, a client trying forged tokens
/// from a routed IPv6 /48) can't fill the log, and the minute's line still shows it happened. Counts only: no
/// addresses, no ids.
/// </summary>
public sealed class RelayTally : IDisposable
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly long[] _counts = new long[Enum.GetValues<Refusal>().Length];
    private readonly ILogger _log;
    private readonly ITimer _timer;

    public RelayTally(TimeProvider time, ILoggerFactory logs)
    {
        _log = logs.CreateLogger("ChatRelay.Refused");
        _timer = time.CreateTimer(_ => Flush(), null, Every, Every);
    }

    public void Count(Refusal why) => Interlocked.Increment(ref _counts[(int)why]);

    /// <summary>The minute's line (when anything was refused), and the counts start again.</summary>
    internal void Flush()
    {
        var n = new long[_counts.Length];
        for (var i = 0; i < n.Length; i++) n[i] = Interlocked.Exchange(ref _counts[i], 0);
        if (n.All(c => c == 0)) return;
        _log.LogInformation("refused in the last minute: {GraphPosts} Graph post(s) over the per-address limit; socket connects: {Connects} over the per-address limit, {RefusedCap} over the cap on refused connects, {SignIn} without a good sign-in, {KeysUnreadable} unchecked (Microsoft's keys unreadable)",
            n[(int)Refusal.GraphPosts], n[(int)Refusal.Connects], n[(int)Refusal.RefusedCap], n[(int)Refusal.SignIn], n[(int)Refusal.KeysUnreadable]);
    }

    public void Dispose() => _timer.Dispose();
}

/// <summary>
/// The cap on refused socket connects from all addresses together (<see cref="RelayOptions.RefusedConnectsPerMinute"/>),
/// beside the per-address limit. Each connect refused for its sign-in takes one of the minute's (<see cref="Refused"/>);
/// once they are spent, every socket connect is answered 429 with Retry-After until the minute ends, before its token is
/// read and before the per-address limiter (it runs as the rate limiter's global limiter, which goes first), so a flood
/// from many addresses (the /64s of a routed IPv6 /48) can't make a per-address partition, a token check or a log line
/// each. Signed-in connects never take from it, so a relay restart that brings every Crew back at once doesn't touch it.
/// Everything else (Graph's posts, /health) passes untouched.
/// </summary>
public sealed class ConnectGate(RelayOptions options, TimeProvider time) : PartitionedRateLimiter<HttpContext>
{
    /// <summary>Set on a request the gate turned away (the rejection's handler counts it as <see cref="Refusal.RefusedCap"/>).</summary>
    public const string Turned = "ChatRelay.RefusedCap";

    private readonly object _lock = new();
    private DateTimeOffset _window = DateTimeOffset.MinValue;
    private int _refused;

    /// <summary>A connect refused for its sign-in: one of the minute's refused connects.</summary>
    public void Refused()
    {
        lock (_lock)
        {
            Roll(time.GetUtcNow());
            _refused++;
        }
    }

    /// <summary>The wait until the minute ends when its refused connects are spent, else null.</summary>
    public TimeSpan? Closed()
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            Roll(now);
            return _refused >= options.RefusedConnectsPerMinute ? _window + RelayTally.Every - now : null;
        }
    }

    private void Roll(DateTimeOffset now)
    {
        if (now - _window < RelayTally.Every) return;
        _window = now;
        _refused = 0;
    }

    protected override RateLimitLease AttemptAcquireCore(HttpContext resource, int permitCount)
    {
        var policy = resource.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        if (policy != RelayApp.ConnectLimit || Closed() is not { } wait) return Lease.Granted;
        resource.Items[Turned] = true;
        return new Lease(false, wait);
    }

    protected override ValueTask<RateLimitLease> AcquireAsyncCore(HttpContext resource, int permitCount, CancellationToken cancellationToken) =>
        ValueTask.FromResult(AttemptAcquireCore(resource, permitCount));

    public override RateLimiterStatistics? GetStatistics(HttpContext resource) => null;

    private sealed class Lease(bool acquired, TimeSpan? retryAfter) : RateLimitLease
    {
        public static readonly Lease Granted = new(true, null);

        public override bool IsAcquired => acquired;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = retryAfter is { } wait && metadataName == MetadataName.RetryAfter.Name ? wait : null;
            return metadata is not null;
        }
    }
}
