using Crew.Core.Phone;
using Crew.Core.Settings;
using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>
/// Crew on the phone, in the app: the hub (Crew.Core) with Crew's own events and a tick a second. Optional: until the
/// person signs in with My Apps in Settings, Phone, nothing here is made or runs, and nothing suggests it.
/// </summary>
internal static class PhoneService
{
    private static string Folder => Path.Combine(Paths.LocalState, "phone");
    private static readonly object Gate = new();
    private static PhoneHub? _hub;
    private static Timer? _tick;
    private static PhoneWork? _work;

    /// <summary>The person signed in with My Apps here before (the phone on or off). Signing out takes it away.</summary>
    public static bool HasAccount => File.Exists(Path.Combine(Folder, "phone.json"));

    /// <summary>Crew is open on the phone now (or was in the last 90 seconds): what happens is seen there, so this PC stays quiet.</summary>
    public static bool PhoneOpen => Volatile.Read(ref _hub)?.SomeoneLooks == true;

    /// <summary>The phone's state changed. On any thread.</summary>
    public static event Action? Changed;

    /// <summary>The hub, made when Sign in is pressed in Settings, or at start when the phone was on. Making it reads one small file, no more.</summary>
    public static PhoneHub Hub
    {
        get
        {
            lock (Gate)
            {
                if (_hub is not null) return _hub;
                _work = new PhoneWork();
                _hub = new PhoneHub(_work, Cloud, Ids, Folder, TimeProvider.System, Log.Write);
                _work.PublishAgain = _hub.Mark;
                _hub.NewPhone += Toasts.ShowPhone;
                _hub.Changed += () => { Follow(); Changed?.Invoke(); };
                return _hub;
            }
        }
    }

    private static IPhoneCloud Cloud() =>
#if CREW_TEST
        (IPhoneCloud?)JointTest.Cloud(Path.Combine(Folder, "account")) ?? new TestPhoneCloud(Path.Combine(Folder, "account"));
#else
        new MyAppsPhoneCloud(Path.Combine(Folder, "account"));
#endif

    /// <summary>At Crew's start: goes on only when it was on.</summary>
    public static void Start()
    {
        if (!HasAccount) return;
        _ = Task.Run(() =>
        {
            try { Hub.Start(); }
            catch (Exception ex) { Log.Write("phone: didn't start: " + ex.GetType().Name + ": " + ex.Message); }
        });
    }

    /// <summary>The notification's button: the account in My Apps. Nothing when the phone was turned off since.</summary>
    public static async void OpenAccount()
    {
        if (!HasAccount) return;
        try { await Hub.OpenAccountAsync(); }
        catch (Exception ex) { Log.Write("phone: opening My Apps: " + ex.GetType().Name); App.Toast("My Apps didn't open", error: true); }
    }

    public static void Close()
    {
        PhoneHub? hub;
        lock (Gate) hub = _hub;
        if (hub is null) return;
        Unfollow();
        try { hub.Close(TimeSpan.FromSeconds(1)); }
        catch (Exception ex) { Log.Write("phone: closing: " + ex.GetType().Name); }
    }

    /// <summary>The ids' secret, made the first time the phone is turned on.</summary>
    private static PhoneIds Ids()
    {
        var secrets = AppHost.Instance.Secrets;
        if (secrets.Get(SecretNames.Phone) is { } kept)
            try { return new(Convert.FromBase64String(kept)); }
            catch (FormatException) { }
        var made = PhoneIds.NewSecret();
        secrets.Set(SecretNames.Phone, Convert.ToBase64String(made));
        return new(made);
    }

    /// <summary>Listens to Crew only while this PC serves the phone.</summary>
    private static void Follow()
    {
        if (_hub is not { } hub) return;
        if (hub.State != PhoneState.Serving) { Unfollow(); return; }
        lock (Gate)
        {
            if (_tick is not null) return;
            Listen(on: true);
            _tick = new Timer(_ =>
            {
                try { _work!.Tick(hub); hub.Tick(); }
                catch (Exception ex) { Log.Write("phone: " + ex.GetType().Name + ": " + ex.Message); }
            }, null, 1000, 1000);
        }
    }

    private static void Unfollow()
    {
        lock (Gate)
        {
            if (_tick is null) return;
            _tick.Dispose();
            _tick = null;
            Listen(on: false);
        }
    }

    private static void Listen(bool on)
    {
        var host = AppHost.Instance;
        var (clock, chat, calendar) = (TeamsClock.Instance, TeamsChat.Instance, TeamsCalendar.Instance);
        // Off first, so nothing is ever listened to twice.
        host.Polled -= Polled; host.BriefChanged -= Brief; host.ActionTaken -= Action; host.IssueChanged -= Issue; host.BoardIssueChanged -= Board; host.IssueCreated -= Created;
        host.SettingsReloaded -= Everything; host.GitThreads.Changed -= Threads;
        MergeRuns.Changed -= Merges; MergeRuns.HiddenChanged -= Hidden;
        clock.Changed -= Clock; chat.Changed -= Chats; chat.ChatRead -= ChatRead; chat.MessageArrived -= Arrived; chat.ConversationChanged -= Conversation; calendar.Changed -= Meetings;
        // Only on the UI thread: the page's class makes things of the UI's when it's first used, and stays broken when that fails.
        App.RunOnUi(() =>
        {
            Views.GitPage.ProjectRunsChanged -= Runs; Views.GitPage.AskWaitsChanged -= Waits;
            if (on) { Views.GitPage.ProjectRunsChanged += Runs; Views.GitPage.AskWaitsChanged += Waits; }
        });
        if (!on) return;
        host.Polled += Polled; host.BriefChanged += Brief; host.ActionTaken += Action; host.IssueChanged += Issue; host.BoardIssueChanged += Board; host.IssueCreated += Created;
        host.SettingsReloaded += Everything; host.GitThreads.Changed += Threads;
        MergeRuns.Changed += Merges; MergeRuns.HiddenChanged += Hidden;
        clock.Changed += Clock; chat.Changed += Chats; chat.ChatRead += ChatRead; chat.MessageArrived += Arrived; chat.ConversationChanged += Conversation; calendar.Changed += Meetings;
    }

    private static void Mark(PhoneArea area) => _hub?.Mark(area);
    private static void Polled(Crew.Core.Polling.PollResult r) => Mark(PhoneArea.Board | PhoneArea.Activity);
    private static void Brief(Crew.Core.Ai.BriefOutcome b) => Mark(PhoneArea.Cards);
    private static void Action() => Mark(PhoneArea.Cards | PhoneArea.Activity);
    private static void Issue(string key, string? status) { _work?.IssueTouched(key); Mark(PhoneArea.Board | PhoneArea.MyIssues); }
    private static void Board(string key) => Mark(PhoneArea.Board);
    private static void Created(Crew.Core.Jira.CreatedIssue i) => Mark(PhoneArea.Board | PhoneArea.MyIssues);
    private static void Everything() => Mark(PhoneArea.All);
    private static void Threads(string repo) => Mark(PhoneArea.Threads);
    private static void Waits() => Mark(PhoneArea.Threads);
    private static void Runs() => Mark(PhoneArea.Projects);
    private static void Merges() => Mark(PhoneArea.PullsHere | PhoneArea.Pulls);
    private static void Hidden() => Mark(PhoneArea.PullsHere);
    private static void Clock() => Mark(PhoneArea.People);
    private static void Chats() => Mark(PhoneArea.Chats);
    private static void ChatRead(string chat) => Mark(PhoneArea.Chats);
    private static void Arrived(ChatArrival a) => Mark(PhoneArea.Chats | PhoneArea.People);
    private static void Conversation(string chat, ConversationChange c) { _work?.ChatTouched(chat); Mark(PhoneArea.Chats); }
    private static void Meetings() => Mark(PhoneArea.Meetings);

    /// <summary>Runs on the UI thread, where the Git page and the clock live, and gives its answer back.</summary>
    public static Task<T> OnUi<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        App.RunOnUi(async () =>
        {
            try { done.SetResult(await work()); }
            catch (Exception ex) { done.SetException(ex); }
        });
        return done.Task;
    }
}
