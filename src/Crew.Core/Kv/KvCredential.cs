namespace Crew.Core.Kv;

/// <summary>
/// What proves who's asking, sent as the bearer token on each request to the store. The client and its listeners take
/// any of these, so where the token comes from can change without them: today the store's API key
/// (<see cref="KvKey"/>); later, the user's own sign-in (a Microsoft token the server checks), so nobody types a key.
/// </summary>
public abstract class KvCredential
{
    /// <summary>There is something to send (a key stored, or a sign-in): without it nothing is asked.</summary>
    public abstract bool Available { get; }

    /// <summary>The bearer token for the next request (a sign-in may refresh it here).</summary>
    public abstract ValueTask<string> TokenAsync(CancellationToken ct);
}

/// <summary>The store's API key, as typed in Settings and kept in the secret store (never in code or files).</summary>
public sealed class KvKey(string? key) : KvCredential
{
    public override bool Available => !string.IsNullOrWhiteSpace(key);

    public override ValueTask<string> TokenAsync(CancellationToken ct) => ValueTask.FromResult(key?.Trim() ?? "");
}
