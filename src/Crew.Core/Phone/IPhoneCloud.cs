namespace Crew.Core.Phone;

/// <summary>One item another device saved (<see cref="Text"/>), or deleted (null).</summary>
public sealed record PhoneChange(string Id, string? Text);

public enum PhoneCloudStatus { SignedOut, Connecting, UpToDate, Offline, Full }

/// <summary>
/// The account in My Apps as the Phone area needs it: the one place that knows its SDK is the app's MyAppsPhoneCloud, and
/// tests use a fake. Saving never waits for the internet. Events come on a background thread.
/// </summary>
public interface IPhoneCloud : IDisposable
{
    bool IsSignedIn { get; }
    string? Name { get; }
    string? Email { get; }
    PhoneCloudStatus Status { get; }
    /// <summary>The most bytes one item can have (the SDK says; never a number of ours).</summary>
    int MaxItemBytes { get; }
    /// <summary>Changes that weren't sent yet.</summary>
    int NotSent { get; }
    /// <summary>My Apps is on this PC: signing in needs it.</summary>
    bool HasMyApps { get; }

    /// <summary>Starts sending and listening. Nothing uses the network before it.</summary>
    void Start();
    /// <summary>Saves (text) and deletes (null) several items at once.</summary>
    void Save(IReadOnlyList<PhoneChange> changes);
    /// <summary>Everything the account has comes again.</summary>
    void ReceiveEverything();
    Task SignInAsync(CancellationToken ct);
    Task SignOutAsync();
    /// <summary>Opens the account in My Apps, where a device is signed out for real.</summary>
    Task OpenMyAppsAsync();

    /// <summary>Other devices changed these. If it throws, they come again.</summary>
    event Action<IReadOnlyList<PhoneChange>>? Changed;
    /// <summary>The account hasn't seen this PC's records yet.</summary>
    event Action? SendEverything;
    event Action? SignedOut;
    event Action? StatusChanged;
}

/// <summary>My Apps isn't on this PC, so nobody can sign in: Settings says so and offers to get it.</summary>
public sealed class NoMyAppsException() : Exception("My Apps isn't on this PC.");
