using Crew.Core.Phone;
using MyAppsSdk;

namespace Crew.App.Services;

/// <summary>
/// The account in My Apps, through its SDK (MyAppsCloud.cs: the file of github.com/arafeh94/myapps-sdk, branch crew-sync at
/// 2b00ab1, unchanged; a newer one only replaces it). The only place that knows the SDK.
/// </summary>
internal sealed class MyAppsPhoneCloud : IPhoneCloud
{
    /// <summary>Where My Apps is downloaded.</summary>
    public static string GetIt => new CloudOptions().Server + "/";

    private readonly Cloud _cloud;
    private readonly string _folder;

    public MyAppsPhoneCloud(string folder) : this(Options(folder)) { }

    private static CloudOptions Options(string folder) =>
        new() { Package = "com.arafeh.crew", Folder = folder, Log = ex => Log.Write("phone: My Apps: " + ex.GetType().Name + ": " + PhoneText.Error(ex.Message)) };

#if CREW_TEST
    /// <summary>The joint test's (JointTest): only the test copy can have another server.</summary>
    public MyAppsPhoneCloud(string folder, Action<CloudOptions> set) : this(With(Options(folder), set)) { }
    private static CloudOptions With(CloudOptions o, Action<CloudOptions> set) { set(o); return o; }
#endif

    private MyAppsPhoneCloud(CloudOptions options)
    {
        _folder = options.Folder;
        _cloud = new(options);
        _cloud.Changed += list => Changed?.Invoke([.. list.Select(c => new PhoneChange(c.Id, c.Text))]);
        _cloud.SendEverything += () => SendEverything?.Invoke();
        _cloud.SignedOut += () => SignedOut?.Invoke();
        _cloud.StatusChanged += _ => StatusChanged?.Invoke();
    }

    public bool IsSignedIn => _cloud.IsSignedIn;
    public string? Name => _cloud.Name;
    public string? Email => _cloud.Email;
    public PhoneCloudStatus Status => _cloud.Status switch
    {
        CloudStatus.SignedOut => PhoneCloudStatus.SignedOut, CloudStatus.Connecting => PhoneCloudStatus.Connecting,
        CloudStatus.Offline => PhoneCloudStatus.Offline, CloudStatus.Full => PhoneCloudStatus.Full, _ => PhoneCloudStatus.UpToDate,
    };
    public int MaxItemBytes => _cloud.ItemLimit;
    public int NotSent => _cloud.NotSent;
    public bool HasMyApps => _cloud.HasMyApps;

    public void Start() => _cloud.Start();
    public void Save(IReadOnlyList<PhoneChange> changes)
    {
        try { _cloud.Save(changes.Select(One)); }
        catch (ArgumentException) // the server's limit went down since they were trimmed: the ones that still fit
        {
            foreach (var c in changes)
                try { _cloud.Save([One(c)]); }
                catch (ArgumentException) { Log.Write("phone: an item is too big for My Apps"); }
        }

        static CloudChange One(PhoneChange c) => new() { Id = c.Id, Text = c.Text };
    }

    public void ReceiveEverything() => _cloud.ReceiveEverything();
    public Task SignInAsync(CancellationToken ct) => HasMyApps ? _cloud.SignIn(ct) : throw new NoMyAppsException();
    public Task SignOutAsync() => _cloud.SignOut();
    public Task OpenMyAppsAsync() => _cloud.OpenMyApps();
    /// <summary>Stops it. Nobody signed in: its folder goes too, so nothing of it stays on the PC.</summary>
    public void Dispose()
    {
        var none = !IsSignedIn;
        _cloud.Dispose();
        if (!none) return;
        try { Directory.Delete(_folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public event Action<IReadOnlyList<PhoneChange>>? Changed;
    public event Action? SendEverything;
    public event Action? SignedOut;
    public event Action? StatusChanged;
}
