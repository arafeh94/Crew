using System.IO;
using System.Text.Json;
using Crew.App.Views;
using Crew.Core.Ai;
using Crew.Core.Cloud;
using Crew.Core.State;
using Crew.Core.Teams;
using Crew.Core.Widgets;
using Microsoft.Web.WebView2.Core;

namespace Crew.App.Services;

/// <summary>
/// Everything widgets share: their folders, the one WebView2 environment, the round runner, and the bridge. Crew's
/// events go to every live widget (always awake, also while their tab is hidden); calls from a widget are answered
/// here with the user's Jira login and Relay key, which never reach the page.
/// </summary>
public sealed class WidgetHost
{
    public static WidgetHost Instance { get; } = new();

    public WidgetStore Store { get; } = new(Path.Combine(Paths.LocalState, "Widgets"));

    /// <summary>crew.files: each widget's own folder of files.</summary>
    public WidgetFileStore Files => _files ??= new WidgetFileStore(Store);
    private WidgetFileStore? _files;

    /// <summary>crew.reminders: notifications widgets asked for at a time, kept by Crew so they fire while a widget sleeps.</summary>
    public WidgetReminders Reminders { get; } = new(Path.Combine(Paths.LocalState, "widget-reminders.json"));
    private Timer? _reminderTimer;

    /// <summary>The context snapshot: set by the main window, which knows the board, the side panel and the window.</summary>
    public Func<WidgetContext>? Snapshot { get; set; }

    /// <summary>A widget's page went into full screen or came out of it (<see cref="WidgetView.IsFullScreen"/>).</summary>
    public Action<WidgetView>? FullScreenChanged { get; set; }

    /// <summary>Shows an issue in Home's side panel: set by the main window.</summary>
    public Action<string>? FocusIssue { get; set; }

    private readonly List<WidgetView> _views = [];

    private readonly Queue<Func<Task>> _toLoad = new();
    private bool _mayLoad, _loading;

    /// <summary>
    /// Loads a widget's page in its turn: one at a time, and none before the main window is drawn
    /// (<see cref="StartLoading"/>). All of them at once (over twenty browser pages) blocked the UI thread for seconds
    /// just as the window opened, so it stayed black. UI thread only.
    /// </summary>
    public void LoadLater(Func<Task> load)
    {
        _toLoad.Enqueue(load);
        if (_mayLoad) _ = LoadNextAsync();
    }

    /// <summary>The window is drawn (or stays in the tray): the waiting widgets load now.</summary>
    public void StartLoading()
    {
        if (_mayLoad) return;
        _mayLoad = true;
        _ = LoadNextAsync();
    }

    private async Task LoadNextAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            while (_toLoad.TryDequeue(out var load))
            {
                try { await load(); }
                catch (Exception ex) { Log.Write($"widgets: load: {ex.Message}"); }
                await Task.Delay(100); // room for clicks and drawing between two
            }
        }
        finally { _loading = false; }
    }

    /// <summary>crew.jiraProjects' names: read from Jira once each while Crew runs.</summary>
    private readonly Crew.Core.Jira.ProjectNames _projects = new(() => AppHost.Instance.Jira);

    /// <summary>crew.git: at most four commands at a time, so a widget reading many projects leaves the rest of Crew room.</summary>
    private readonly WidgetGit _git = new(new Crew.Core.Git.LimitedRunner(new Crew.Core.Git.ProcessGitRunner(), 4));

    private Task<CoreWebView2Environment>? _env;
    private ClockState? _clock;
    private long _lastNotification;
    private ContextHours? _hours;
    private DateTimeOffset _hoursAt;

    public JsonElement? Actions { get; private set; }
    public ContextHours? WorkHours => _hours;

    private WidgetHost()
    {
        var host = AppHost.Instance;
        _clock = ClockOf(TeamsClock.Instance);
        _lastNotification = host.Notifications().Select(n => n.Id).DefaultIfEmpty().Max();
        TeamsClock.Instance.Changed += () => App.RunOnUi(ClockChanged);
        host.Polled += r => App.RunOnUi(() => Polled(r));
        host.IssueChanged += (key, status) => App.RunOnUi(() => Raise("issueChanged", new { key, status, from = (string?)null, to = status, by = (string?)null }));
        host.IssueCreated += c => App.RunOnUi(() => Raise("issueCreated", new { key = c.Key, url = c.Url }));
        host.NotificationsChanged += () => App.RunOnUi(NotificationsChanged);
        // Due reminders every 15 s; one missed while Crew was closed fires a few seconds after it starts.
        _reminderTimer = new Timer(_ => FireReminders(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));
        host.BriefChanged += o => App.RunOnUi(() =>
        {
            if (o.Brief is null) return;
            Actions = JsonSerializer.SerializeToElement(o.Brief, WidgetContext.Json);
            Raise("actionsChanged", Actions);
        });
    }

    public WidgetBuilder Builder()
    {
        var tasks = AppHost.Instance.RelayTasks ?? throw new RelayTaskException("Relay key not set — open Settings → Relay");
        return new WidgetBuilder(Store, tasks, () => AppHost.Instance.Settings.WidgetBuilder);
    }

    /// <summary>A widget's conversation with the builder agent (the same agent as <see cref="Builder"/>).</summary>
    public WidgetChat Chat() => new(Store, AppHost.Instance.Relay, () => AppHost.Instance.Settings.WidgetBuilder);

    // Widgets that connect directly to a teammate's Crew (Bug Hop's race rooms, over WebRTC) offer their real local
    // address too: Chromium hides it behind a .local name by default, which doesn't resolve across a VPN. (Players on
    // different networks connect through their public address, which a STUN server tells them.)
    public Task<CoreWebView2Environment> EnvironmentAsync() =>
        _env ??= CoreWebView2Environment.CreateWithOptionsAsync("", Path.Combine(Paths.LocalState, "WidgetsWebView"),
            new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--disable-features=WebRtcHideLocalIpsWithMdns" }).AsTask();

    public void Register(WidgetView v)
    {
        if (_views.Contains(v)) return;
        _views.Add(v);
        _ = RefreshHoursAsync(); // hours are read only while a widget is open (at most every 15 minutes)
    }

    public void Unregister(WidgetView v)
    {
        StopKvWatches(v);
        if (_views.Remove(v) && v.Buttons.Count > 0) RaiseButtonsChanged();
    }

    /// <summary>A widget added, changed or removed buttons (crew.buttons), in any place.</summary>
    public event Action? ButtonsChanged;

    public void RaiseButtonsChanged() => ButtonsChanged?.Invoke();

    /// <summary>
    /// The widgets' buttons for one place: the running widgets', in tab order, then those of installed widgets that
    /// aren't running now (no tab open, asleep, Crew just started) as their pages last put them. <paramref name="only"/>
    /// keeps one running widget's.
    /// </summary>
    public IReadOnlyList<PlacedButton> Buttons(string place, WidgetView? only = null)
    {
        var live = _views.Where(v => only is null || ReferenceEquals(v, only))
            .SelectMany(v => v.Buttons.Where(b => b.Place == place).Select(b => new PlacedButton(v.Id, v, b))).ToList();
        if (only is not null) return live;
        var running = _views.Where(v => v.Buttons.Count > 0).Select(v => v.Id).ToHashSet();
        foreach (var (id, buttons) in Kept())
            if (!running.Contains(id))
                live.AddRange(buttons.Where(b => b.Place == place).Select(b => new PlacedButton(id, null, b)));
        return live;
    }

    /// <summary>A widget's button where Crew shows it: the running page's, or one kept from before (no page now).</summary>
    public sealed record PlacedButton(string Widget, WidgetView? View, WidgetButton Button)
    {
        /// <summary>Tells the widget: at once when its page runs, else once it has opened and its page is back.</summary>
        public void Click(object payload) => Instance.Click(this, payload);
    }

    private Dictionary<string, IReadOnlyList<WidgetButton>>? _kept;
    private readonly Dictionary<string, (WidgetButton Button, object Payload)> _pendingClicks = [];

    /// <summary>The installed, unpaused widgets' kept buttons (read from their widget.json once).</summary>
    private Dictionary<string, IReadOnlyList<WidgetButton>> Kept()
    {
        if (_kept is { } kept) return kept;
        try { return _kept = Store.Saved().Where(w => !w.Paused && w.Buttons is { Count: > 0 }).ToDictionary(w => w.Id, w => w.Buttons!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("widget buttons: " + ex.Message);
            return _kept = [];
        }
    }

    /// <summary>
    /// The page set its buttons: kept for when it isn't running (written only when they changed), and a click that was
    /// waiting for this page is handed over now that it is back.
    /// </summary>
    private void KeepButtons(WidgetView view)
    {
        var kept = Kept();
        if (view.Buttons.Count > 0) kept[view.Id] = view.Buttons; else kept.Remove(view.Id);
        try { Store.SetButtons(view.Id, view.Buttons); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"widget {view.Id}: keep buttons: {ex.Message}"); }
        if (_pendingClicks.Remove(view.Id, out var waiting) && view.Buttons.Contains(waiting.Button))
        {
            Log.Write($"widget {view.Id}: button {waiting.Button.Id} ({waiting.Button.Place}) handed over");
            view.ClickButton(waiting.Button, waiting.Payload);
        }
    }

    /// <summary>A paused or uninstalled widget's kept buttons leave Crew's components (a resumed one puts them back).</summary>
    public void DropKeptButtons(string id)
    {
        _pendingClicks.Remove(id);
        if (Kept().Remove(id)) RaiseButtonsChanged();
    }

    private void Click(PlacedButton p, object payload)
    {
        if (p.View is { } view && _views.Contains(view)) { view.ClickButton(p.Button, payload); return; }
        // Not running: open (or wake) its tab; its page takes the click once it has put its buttons back.
        _pendingClicks[p.Widget] = (p.Button, payload);
        Log.Write($"widget {p.Widget}: button {p.Button.Id} ({p.Button.Place}) clicked while not running: opening it");
        App.ShowInstalledWidget(p.Widget);
    }

    public void Raise(string name, object? payload)
    {
        var json = Bridge.Event(name, payload);
        foreach (var v in _views.ToList()) v.Post(json);
    }

    /// <summary>An event for one widget's page (when it's running).</summary>
    public void RaiseTo(string widgetId, string name, object? payload)
    {
        var json = Bridge.Event(name, payload);
        foreach (var v in _views.Where(v => v.Id == widgetId).ToList()) v.Post(json);
    }

    /// <summary>
    /// Shows the reminders whose time has come: a notification each (a click opens the widget), and the `reminder`
    /// event to the widget's page if it's running. A reminder of a widget uninstalled since is dropped.
    /// </summary>
    private void FireReminders()
    {
        IReadOnlyList<WidgetReminder> due;
        try { due = Reminders.TakeDue(DateTimeOffset.Now); }
        catch (Exception ex) { Log.Write("widget reminders: " + ex.Message); return; }
        if (due.Count == 0) return;
        var installed = Store.Saved().Select(w => w.Id).ToHashSet();
        App.RunOnUi(() =>
        {
            foreach (var r in due.Where(r => r.Widget == Views.ChatMessageMenu.Reminders)) Toasts.ShowChatReminder(r.Title, r.Text, r.Id.Split('|')[0]);
            foreach (var r in due.Where(r => installed.Contains(r.Widget)))
            {
                Log.Write($"widget {r.Widget}: reminder {r.Id} at {r.At:yyyy-MM-dd HH:mm}");
                Toasts.ShowWidgetReminder(r);
                RaiseTo(r.Widget, "reminder", new { id = r.Id, title = r.Title, text = r.Text, at = r.At.ToUnixTimeMilliseconds() });
            }
        });
    }

    /// <summary>crew.reminders.set's times: milliseconds since 1970 (Date.now(), date.getTime()) or an ISO date string.</summary>
    private static DateTimeOffset ReminderTime(JsonElement at) => at.ValueKind switch
    {
        JsonValueKind.Number => DateTimeOffset.FromUnixTimeMilliseconds(at.GetInt64()),
        JsonValueKind.String when DateTimeOffset.TryParse(at.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var t) => t,
        _ => throw new ArgumentException("a reminder's at and until are times: Date.now() + ms, date.getTime() or an ISO date"),
    };

    private static object ReminderReply(WidgetReminder r) => new { id = r.Id, at = r.At.ToUnixTimeMilliseconds(), title = r.Title, text = r.Text, until = r.Until?.ToUnixTimeMilliseconds(), stay = r.Stay };

    public static ContextTheme CurrentTheme()
    {
        var p = Theme.Current;
        var colors = typeof(Palette).GetProperties()
            .Where(x => x.PropertyType == typeof(string) && x.Name != nameof(Palette.Name))
            .ToDictionary(x => x.Name, x => (string)x.GetValue(p)!);
        return new ContextTheme(p.Name, p.Dark, colors);
    }

    public static ContextClock? Clock()
    {
        var c = TeamsClock.Instance;
        if (!TeamsClock.Configured || !c.Known) return null;
        var today = Math.Round(c.TodayWorked(DateTimeOffset.Now).TotalHours, 2);
        return c.Card switch
        {
            null => new ContextClock("out", null, today),
            { OnBreak: true } card => new ContextClock("break", card.BreakSince, today),
            var card => new ContextClock("in", card.ClockedInAt, today),
        };
    }

    private static ClockState? ClockOf(TeamsClock c) =>
        !c.Known ? null : c.Card is null ? ClockState.Out : c.Card.OnBreak ? ClockState.Break : ClockState.In;

    private void ClockChanged()
    {
        var now = ClockOf(TeamsClock.Instance);
        if (now is null || now == _clock) return;
        _clock = now;
        Raise(now switch { ClockState.In => "clockIn", ClockState.Out => "clockOut", _ => "break" }, Clock());
    }

    private void Polled(Crew.Core.Polling.PollResult r)
    {
        if (!r.Ok) return;
        var s = AppHost.Instance.Settings;
        foreach (var e in r.NewEvents)
        {
            switch (e.Kind)
            {
                case EventKind.Assigned when e.Member.AccountId == s.MyAccountId:
                    var issue = r.Board.FirstOrDefault(i => i.Key == e.IssueKey);
                    Raise("issueAssigned", new { issue = issue is null ? Issue(e.IssueKey, e.Summary, e.To ?? "", null, null, null) : Issue(issue) });
                    Raise("issueChanged", Changed(e));
                    break;
                case EventKind.Assigned or EventKind.Unassigned or EventKind.StatusChanged or EventKind.Started:
                    Raise("issueChanged", Changed(e));
                    break;
                case EventKind.Commented or EventKind.Replied:
                    Raise("comment", new { key = e.IssueKey, author = e.Actor?.DisplayName, text = e.To, mentionsMe = e.Kind == EventKind.Replied });
                    break;
            }
        }
        Raise("polled", new { at = r.At });
        _ = RefreshHoursAsync();
    }

    private static object Changed(CrewEvent e) => new { key = e.IssueKey, status = e.Kind == EventKind.StatusChanged ? e.To : null, from = e.From, to = e.To, by = e.Actor?.DisplayName };

    public static ContextIssue Issue(Crew.Core.Jira.JiraIssue i) =>
        Issue(i.Key, i.Summary, i.Status, i.Assignee?.DisplayName, i.Priority, i.Type);

    public static ContextIssue Issue(string key, string summary, string status, string? assignee, string? priority, string? type) =>
        new(key, summary, status, assignee, priority, type, AppHost.Instance.Settings.IssueUrl(key));

    /// <summary>
    /// An issue as widgets see it, from the best Crew has: the issue as last loaded, the polled board, else what the
    /// caller already shows (a board row's preview) or the key alone.
    /// </summary>
    public static ContextIssue IssueOf(string key, IssuePreview? preview = null)
    {
        var host = AppHost.Instance;
        if (host.CachedIssue(key) is { } ctx)
        {
            var d = ctx.Issue;
            return Issue(d.Key, d.Summary, d.Status, d.Assignee?.DisplayName, d.Priority, d.Type);
        }
        if (host.Last?.Board.FirstOrDefault(i => string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase)) is { } polled) return Issue(polled);
        return Issue(key, preview?.Summary ?? "", preview?.Status ?? "", preview?.Assignee, preview?.Priority, preview?.Type);
    }

    private void NotificationsChanged()
    {
        var newest = AppHost.Instance.Notifications().OrderByDescending(n => n.Id).FirstOrDefault();
        if (newest is null || newest.Id <= _lastNotification) return;
        _lastNotification = newest.Id;
        Raise("notification", Notification(newest));
    }

    public static ContextNotification Notification(StateStore.Notification n) => new(n.Id, n.Title, n.Body, null, n.At);

    private async Task RefreshHoursAsync()
    {
        var s = AppHost.Instance.Settings;
        if (!TeamsClock.Configured || s.MyAccountId is null || DateTimeOffset.Now - _hoursAt < TimeSpan.FromMinutes(15)) return;
        // Only for widgets that are open, and not while nobody is at the PC: it read Teams every poll, all night.
        // Coming back, the next poll (or the next widget opened) reads them again.
        if (_views.Count == 0 || UserIdle.Away()) return;
        _hoursAt = DateTimeOffset.Now;
        try
        {
            var now = DateTime.Now;
            var work = await TeamsClock.Instance.MonthWorkAsync(now.Year, now.Month, [(s.MyAccountId, s.MyDisplayName ?? "")], CancellationToken.None);
            if (work is not null && work.TryGetValue(s.MyAccountId, out var w)) _hours = new ContextHours(now.ToString("yyyy-MM"), w.Hours);
        }
        catch (Exception ex) { Log.Write("widgets: work hours: " + ex.Message); }
    }

    private static string? Sniff(byte[] b) =>
        b.Length >= 4 && b[0] == 0x89 && b[1] == 0x50 ? "image/png"
        : b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 ? "image/jpeg"
        : b.Length >= 4 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 ? "image/gif"
        : b.Length >= 12 && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50 ? "image/webp"
        : null;

    /// <summary>
    /// crew.download: streams a Jira attachment into Downloads (a free name, like a browser), sending the page
    /// downloadProgress events {id, received, total} at most ~8 times a second, then opens it. A failed download
    /// leaves no half file behind.
    /// </summary>
    private static async Task<object> DownloadAsync(WidgetView view, string id, string name)
    {
        if (id.Length == 0) throw new ArgumentException("no attachment id");
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(folder);
        var path = DownloadName.Free(folder, name.Length > 0 ? name : "attachment-" + id);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sent = -1.0;
        // Progress<T> reports on the UI thread (the bridge call came from it), where the page can be posted to.
        var progress = new Progress<(long Received, long? Total)>(p =>
        {
            var done = p.Total is { } t && p.Received >= t;
            if (!done && clock.Elapsed.TotalMilliseconds - sent < 120) return;
            sent = clock.Elapsed.TotalMilliseconds;
            view.Post(Bridge.Event("downloadProgress", new { id, received = p.Received, total = p.Total }));
        });
        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await AppHost.Instance.Jira.DownloadAttachmentToAsync(id, file, progress, CancellationToken.None);
        }
        catch
        {
            try { File.Delete(path); } catch { }
            throw;
        }
        _ = view.DownloadedAsync(path);
        return new { path, name = Path.GetFileName(path) };
    }

    /// <summary>A stored file as the page sees it: its name, size, when it was written, and a URL that loads it.</summary>
    private object FileReply(WidgetView view, StoredFile f) => new
    {
        f.Name, f.Size, modified = f.Modified,
        url = $"https://{view.FilesHost}/" + string.Join("/", f.Name.Split('/').Select(Uri.EscapeDataString)) + "?v=" + f.Modified.ToUnixTimeMilliseconds(),
    };

    /// <summary>The largest file a widget saves to cloud storage in one call (it crosses the page bridge as base64).</summary>
    private const int MaxCloudFile = 100 * 1024 * 1024;

    /// <summary>
    /// crew.cloud: the widget's own folder in the user's cloud storage, widgets/&lt;gallery name&gt; (else its id), so the same
    /// gallery widget finds its files on every PC the user signs in on.
    /// </summary>
    private CloudStorage CloudOf(WidgetView view) =>
        TeamsClock.Instance.Cloud().In("widgets/" + (Store.Get(view.Id).Gallery ?? view.Id));

    /// <summary>crew.kv: the widget's part of the team's store, by its gallery name (else its id).</summary>
    private Crew.Core.Kv.WidgetKv KvOf(WidgetView view) =>
        new(AppHost.Instance.Kv, Store.Get(view.Id).Gallery is { } g && g != WidgetStore.Unpacked ? g : view.Id);

    /// <summary>The most listeners one page keeps open: each holds a connection to the store.</summary>
    private const int MaxKvWatches = 8;

    /// <summary>The pages' open listeners (crew.kv.watch), by the page's name for each. UI thread only.</summary>
    private readonly Dictionary<WidgetView, Dictionary<string, CancellationTokenSource>> _kvWatches = [];

    private void StartKvWatch(WidgetView view, string id, string prefix)
    {
        if (id.Length == 0) throw new ArgumentException("kv.watch(prefix, fn)");
        if (!AppHost.Instance.Kv.Configured) throw new InvalidOperationException(KvNotReady);
        if (!_kvWatches.TryGetValue(view, out var mine)) _kvWatches[view] = mine = [];
        if (mine.Count >= MaxKvWatches) throw new InvalidOperationException($"at most {MaxKvWatches} crew.kv.watch at once: stop one first");
        var stop = new CancellationTokenSource();
        if (!mine.TryAdd(id, stop)) throw new ArgumentException("this kv.watch is already running");
        var kv = KvOf(view);
        var watch = kv.Watch(prefix);
        watch.Changed += e => view.DispatcherQueue.TryEnqueue(() =>
        {
            if (!stop.IsCancellationRequested) view.Post(Bridge.Event("kv", kv.Change(id, e)));
        });
        _ = Task.Run(async () =>
        {
            try { await watch.RunAsync(stop.Token); }
            catch (Exception ex) { Log.Write($"widget {view.Id}: kv.watch stopped: {ex.Message}"); }
        });
    }

    private void StopKvWatch(WidgetView view, string id)
    {
        if (_kvWatches.TryGetValue(view, out var mine) && mine.Remove(id, out var stop)) stop.Cancel();
    }

    /// <summary>Ends a page's listeners: it closed, or is loading again.</summary>
    public void StopKvWatches(WidgetView view)
    {
        if (!_kvWatches.Remove(view, out var mine)) return;
        foreach (var stop in mine.Values) stop.Cancel();
    }

    private const string KvNotReady = "Set up the team store in Crew's Settings → Jira first.";

    private static object CloudReply(CloudItem i) =>
        new { name = i.Name, size = i.Size, modified = i.Modified, type = i.Type, etag = i.ETag, folder = i.Folder };

    /// <summary>crew.cloud.save's data and its type: a data URL as its bytes and type, other text as UTF-8 text, any other
    /// JSON value (an object, a list) as JSON.</summary>
    private static (byte[] Data, string Type) CloudData(JsonElement data)
    {
        if (data.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            return (System.Text.Encoding.UTF8.GetBytes(data.GetRawText()), "application/json");
        var s = data.ValueKind == JsonValueKind.String ? data.GetString()! : "";
        var type = "text/plain; charset=utf-8";
        if (s.StartsWith("data:", StringComparison.Ordinal) && s.IndexOf(',') is var comma and > 0)
        {
            var mime = s[5..comma].Split(';')[0];
            type = mime.Length > 0 ? mime : "application/octet-stream";
        }
        var bytes = FileBytes(data);
        if (bytes.Length > MaxCloudFile) throw new ArgumentException($"too big for crew.cloud.save: {bytes.Length / 1048576} MB (at most {MaxCloudFile / 1048576} MB)");
        return (bytes, type);
    }

    /// <summary>crew.files.save's data: text as it is, or a data URL ("data:…;base64,…") as its bytes.</summary>
    private static byte[] FileBytes(JsonElement data)
    {
        var s = data.ValueKind == JsonValueKind.String ? data.GetString()! : data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? "" : data.GetRawText();
        if (s.StartsWith("data:", StringComparison.Ordinal) && s.IndexOf(',') is var comma and > 0)
            return s[..comma].EndsWith(";base64", StringComparison.Ordinal)
                ? Convert.FromBase64String(s[(comma + 1)..])
                : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(s[(comma + 1)..]));
        return System.Text.Encoding.UTF8.GetBytes(s);
    }

    /// <summary>
    /// crew.files.download: streams a Jira attachment into the widget's own files (not Downloads), with the same
    /// downloadProgress events {id, received, total} as crew.download. It doesn't open it: the page calls crew.files.open.
    /// </summary>
    private async Task<object> DownloadToFilesAsync(WidgetView view, string id, string name)
    {
        if (id.Length == 0) throw new ArgumentException("no attachment id");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sent = -1.0;
        var progress = new Progress<(long Received, long? Total)>(p =>
        {
            var done = p.Total is { } t && p.Received >= t;
            if (!done && clock.Elapsed.TotalMilliseconds - sent < 120) return;
            sent = clock.Elapsed.TotalMilliseconds;
            view.Post(Bridge.Event("downloadProgress", new { id, received = p.Received, total = p.Total }));
        });
        var file = await Files.SaveAsync(view.Id, name, s => AppHost.Instance.Jira.DownloadAttachmentToAsync(id, s, progress, CancellationToken.None));
        return FileReply(view, file);
    }

    /// <summary>
    /// crew.reportBug: the bug in Home's New issue panel, Crew in front. Nothing is created until the user presses
    /// Create there; the reply is {key, url}, or null when they drop it.
    /// </summary>
    private async Task<object?> ReportBugAsync(WidgetView view, JsonElement report)
    {
        if (!AppHost.Instance.IsConfigured) throw new InvalidOperationException("Crew isn't connected to Jira yet");
        var (draft, files) = WidgetBugReport.Read(report, AppHost.Instance.Settings.ProjectKeys);
        // A report while another is still open replaces it (that one ends with null): clicking Report again brings the
        // form back with the newest bug, instead of a refusal the user can't act on.
        var created = await App.ReportBug(draft, files, Store.Get(view.Id).Name);
        return created is null ? null : new { key = created.Key, url = created.Url };
    }

    /// <summary>crew.terminal: which widget started each terminal (its id). UI thread only.</summary>
    private readonly Dictionary<string, string> _widgetTerminals = [];
    private bool _askingCommand;

    /// <summary>
    /// crew.terminal.run: the command in a Terminal tab. Crew asks the user first, showing the exact command, unless
    /// they already let this widget run it in this folder. Null when they say no.
    /// </summary>
    private async Task<object?> RunTerminalAsync(WidgetView view, JsonElement args)
    {
        var command = WidgetCommand.Read(args, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (command.Id is { } again && OwnTerminal(view, again) is null) throw new ArgumentException($"no terminal {again}");
        var name = Store.Get(view.Id).Name;
        if (!Store.CommandAllowed(view.Id, command))
        {
            if (_askingCommand) throw new InvalidOperationException("Crew is already asking about a command");
            _askingCommand = true;
            try
            {
                App.ShowWidget(view.Id); // the question shows over the widget that asks it
                if (view.XamlRoot is not { } root) throw new InvalidOperationException("the widget isn't on screen");
                if (!await WindowHelpers.AllowCommandAsync(root, name, command)) return null;
            }
            finally { _askingCommand = false; }
            Store.AllowCommand(view.Id, command);
        }
        var id = command.Id ?? Terminals.NewId();
        var (widget, title) = (view.Id, command.Title ?? name);
        _widgetTerminals[id] = widget;
        Log.Write($"widget {widget}: runs a command in terminal {id}");
        // Not on the UI thread: running it again waits for the old run to end.
        var error = await Task.Run(() => Terminals.OpenProfile(
            new Crew.Core.Settings.TerminalProfile { Name = title, Command = command.Command, Folder = command.Folder }, id: id,
            ended: code => App.RunOnUi(() => RaiseTo(widget, "terminalEnded", new { id, exitCode = code })), show: command.Show));
        if (error is not null)
        {
            if (command.Id is null) _widgetTerminals.Remove(id);
            throw new InvalidOperationException(error);
        }
        if (command.Show && command.Id is not null) App.OpenTerminal(Terminals.Find(id)!);
        return Terminals.Find(id) is { } session ? TerminalReply(session) : null;
    }

    /// <summary>The widget's own terminal with this id, or null (another's, or its tab was closed).</summary>
    private TerminalSession? OwnTerminal(WidgetView view, string id) =>
        _widgetTerminals.GetValueOrDefault(id) == view.Id ? Terminals.Find(id) : null;

    private static object TerminalReply(TerminalSession s) => new { id = s.Id, title = s.Title, running = s.Running, exitCode = s.ExitCode };

    /// <summary>Answers one call from a widget page.</summary>
    public async Task<string> DispatchAsync(WidgetView view, string message)
    {
        var call = Bridge.Parse(message, out var error);
        if (call is null) return Bridge.Error("", error ?? "bad call");
        try
        {
            var a = call.Args;
            string Arg(int i) => a.GetArrayLength() > i && a[i].ValueKind == JsonValueKind.String ? a[i].GetString()! : "";
            // A request body: a string as it is, an object or array as its JSON, none when null.
            string? Body(int i) => a.GetArrayLength() > i ? a[i].ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.String => a[i].GetString(),
                _ => a[i].GetRawText(),
            } : null;
            // A response body: parsed when it is JSON, else the text.
            static object Parsed(string text)
            {
                try { if (text.Length > 0) return JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
                return text;
            }
            switch (call.Method)
            {
                case "context":
                    var ctx = Snapshot?.Invoke() ?? throw new InvalidOperationException("Crew isn't ready yet");
                    return Bridge.Reply(call.Id, JsonSerializer.SerializeToElement(ctx, WidgetContext.Json));
                case "jira":
                    var body = Body(2);
                    var (status, text) = await AppHost.Instance.Jira.RawAsync(Arg(0).Length > 0 ? Arg(0) : "GET", Arg(1), body, CancellationToken.None);
                    return Bridge.Reply(call.Id, new { status, body = Parsed(text) });
                case "microsoft":
                    // As the user, with the Microsoft account Crew signed in with (no window: Settings connects it).
                    if (!TeamsClock.Configured) throw new InvalidOperationException("Connect a Microsoft account in Crew's Settings first");
                    // {scope: "chat" | "files"}: Crew's Teams-chat or OneDrive token instead of the sign-in's.
                    var graphScope = a.GetArrayLength() > 3 && a[3].ValueKind == JsonValueKind.Object && a[3].TryGetProperty("scope", out var gs)
                        && gs.ValueKind == JsonValueKind.String ? gs.GetString() : null;
                    var (graphStatus, graphText) = await TeamsClock.Instance.ClientFor(graphScope).RawAsync(Arg(0).Length > 0 ? Arg(0) : "GET", Arg(1), Body(2), CancellationToken.None);
                    return Bridge.Reply(call.Id, new { status = graphStatus, body = Parsed(graphText) });
                case "shareFile":
                    if (!TeamsClock.Configured) throw new InvalidOperationException("Connect a Microsoft account in Crew's Settings first");
                    if (Arg(0).Length == 0 || Arg(1).Length == 0) throw new ArgumentException("shareFile(name, text, userIds)");
                    var readers = a.GetArrayLength() > 2 && a[2].ValueKind == JsonValueKind.Array
                        ? a[2].EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!).Where(p => p.Length > 0).ToList() : [];
                    var sharedFile = await TeamsChat.Instance.ShareTextAsync(Arg(0), Arg(1), readers);
                    return Bridge.Reply(call.Id, new { id = sharedFile.Id, url = sharedFile.Url, name = sharedFile.Name });
                case "remindersSet":
                    var reminder = a.GetArrayLength() > 1 && a[1].ValueKind == JsonValueKind.Object ? a[1] : throw new ArgumentException("reminders.set(id, {at, title, text, until, stay})");
                    string? Field(string n) => reminder.TryGetProperty(n, out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
                    return Bridge.Reply(call.Id, ReminderReply(Reminders.Set(view.Id, Arg(0),
                        ReminderTime(reminder.TryGetProperty("at", out var at) ? at : default), Field("title") ?? Store.Get(view.Id).Name, Field("text"),
                        reminder.TryGetProperty("until", out var until) && until.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? ReminderTime(until) : null,
                        reminder.TryGetProperty("stay", out var stay) && stay.ValueKind == JsonValueKind.True)));
                case "remindersRemove":
                    return Bridge.Reply(call.Id, Reminders.Remove(view.Id, Arg(0)));
                case "remindersList":
                    return Bridge.Reply(call.Id, Reminders.List(view.Id).Select(ReminderReply));
                case "cloudStatus":
                    var (cloudAt, cloudWhy) = await TeamsClock.Instance.StorageCheckAsync(false, CancellationToken.None);
                    return Bridge.Reply(call.Id, cloudAt is null
                        ? new { ready = false, folder = (string?)null, error = (string?)(cloudWhy ?? "Allow OneDrive storage in Crew's Settings → Microsoft first.") }
                        : new { ready = true, folder = (string?)(cloudAt + "/" + CloudOf(view).Root), error = (string?)null });
                case "cloudList":
                    return Bridge.Reply(call.Id, (await CloudOf(view).ListAsync(Arg(0), CancellationToken.None)).Select(CloudReply));
                case "cloudGet":
                    return Bridge.Reply(call.Id, await CloudOf(view).GetAsync(Arg(0), CancellationToken.None) is { } cloudItem ? CloudReply(cloudItem) : null);
                case "cloudRead":
                    if (await CloudOf(view).ReadAsync(Arg(0), CancellationToken.None) is not { } cloudFile) return Bridge.Reply(call.Id, null);
                    return Bridge.Reply(call.Id, new { file = CloudReply(cloudFile.Item), data = WidgetComment.DataUrl(cloudFile.Data, cloudFile.Item.Type ?? Sniff(cloudFile.Data) ?? "application/octet-stream") });
                case "cloudSave":
                    var (cloudBytes, cloudType) = CloudData(a.GetArrayLength() > 1 ? a[1] : default);
                    var cloudMatch = a.GetArrayLength() > 2 && a[2].ValueKind == JsonValueKind.Object && a[2].TryGetProperty("etag", out var etag) && etag.ValueKind == JsonValueKind.String ? etag.GetString() : null;
                    return Bridge.Reply(call.Id, CloudReply(await CloudOf(view).WriteAsync(Arg(0), cloudBytes, cloudType, CancellationToken.None, cloudMatch)));
                case "cloudRemove":
                    return Bridge.Reply(call.Id, await CloudOf(view).DeleteAsync(Arg(0), CancellationToken.None));
                case "kvStatus":
                    var kvReady = AppHost.Instance.Kv.Configured;
                    return Bridge.Reply(call.Id, new { ready = kvReady, error = kvReady ? null : KvNotReady });
                case "kvGet":
                    if (await KvOf(view).GetAsync(Arg(0)) is not { } kvValue) return Bridge.Reply(call.Id, null);
                    return Bridge.Reply(call.Id, new { file = new { type = kvValue.ContentType }, data = WidgetComment.DataUrl(kvValue.Bytes, kvValue.ContentType) });
                case "kvSet":
                    var (kvBytes, kvType) = CloudData(a.GetArrayLength() > 1 ? a[1] : default);
                    TimeSpan? kvTtl = a.GetArrayLength() > 2 && a[2].ValueKind == JsonValueKind.Object && a[2].TryGetProperty("ttl", out var ttl)
                        && ttl.ValueKind == JsonValueKind.Number && ttl.GetDouble() is > 0 and < 1e9 and var seconds ? TimeSpan.FromSeconds(seconds) : null;
                    await KvOf(view).SetAsync(Arg(0), kvBytes, kvType, kvTtl);
                    return Bridge.Reply(call.Id, null);
                case "kvRemove":
                    return Bridge.Reply(call.Id, await KvOf(view).RemoveAsync(Arg(0)));
                case "kvList":
                    return Bridge.Reply(call.Id, await KvOf(view).ListAsync(Arg(0)));
                case "kvWatch":
                    StartKvWatch(view, Arg(0), Arg(1));
                    return Bridge.Reply(call.Id, null);
                case "kvUnwatch":
                    StopKvWatch(view, Arg(0));
                    return Bridge.Reply(call.Id, null);
                case "ask":
                    var options = a.GetArrayLength() > 1 && a[1].ValueKind == JsonValueKind.Object ? a[1] : default;
                    string? Opt(string n) => options.ValueKind == JsonValueKind.Object && options.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    JsonElement? schema = options.ValueKind == JsonValueKind.Object && options.TryGetProperty("schema", out var sc) && sc.ValueKind == JsonValueKind.Object ? sc.Clone() : null;
                    var (provider, model) = (Opt("provider"), Opt("model"));
                    AskResult asked;
                    if (provider is null)
                    {
                        // Crew's own AI models (Settings → Relay), as its other AI features ask them: the same
                        // order, and models that are rate-limited or failing are skipped.
                        var host = AppHost.Instance;
                        var (ok, failed) = await RelayTargets.AskFirstAsync(host.Relay, Arg(0), schema, host.Settings,
                            (AskResult r, out AskResult? p) => { p = r; return true; }, CancellationToken.None, host.Health, tools: true);
                        asked = ok?.Result ?? new AskResult(null, null, null, null, failed, 0);
                    }
                    else asked = await AppHost.Instance.Relay.AskAsync(new AskRequest(Arg(0), null, provider, model, BriefService.Mode, schema), CancellationToken.None);
                    Log.Write($"timing: widget {view.Id} ask in {asked.DurationMs / 1000.0:0.0} s by {asked.Provider}/{asked.Model}{(asked.Error is null ? "" : ": " + asked.Error)}");
                    return Bridge.Reply(call.Id, new { answer = asked.Answer, json = asked.Json, error = asked.Error });
                case "openIssue":
                    App.OpenIssue(Arg(0));
                    return Bridge.Reply(call.Id, null);
                case "focusIssue":
                    FocusIssue?.Invoke(Arg(0));
                    return Bridge.Reply(call.Id, null);
                case "clock":
                    var clock = TeamsClock.Instance;
                    await (Arg(0) switch
                    {
                        "in" => clock.ClockInAsync(),
                        "out" => clock.ClockOutAsync(),
                        "break" => clock.BreakAsync(),
                        var other => throw new ArgumentException($"clock takes \"in\", \"out\" or \"break\", not \"{other}\""),
                    });
                    return Bridge.Reply(call.Id, null);
                case "notify":
                    Toasts.ShowText(Arg(0), Arg(1));
                    return Bridge.Reply(call.Id, null);
                case "ready":
                    view.MarkReady();
                    return Bridge.Reply(call.Id, null);
                case "show":
                    App.ShowWidget(view.Id);
                    return Bridge.Reply(call.Id, null);
                case "pickFolder":
                    var picker = new Windows.Storage.Pickers.FolderPicker();
                    picker.FileTypeFilter.Add("*");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                    var picked = await picker.PickSingleFolderAsync();
                    if (picked is null) return Bridge.Reply(call.Id, null);
                    var folder = Store.AddFolder(view.Id, picked.Path);
                    view.MapFolders();
                    return Bridge.Reply(call.Id, folder);
                case "folders":
                    return Bridge.Reply(call.Id, Store.Get(view.Id).Folders ?? []);
                case "listFiles":
                    var given = (Store.Get(view.Id).Folders ?? []).FirstOrDefault(f => f.Id == Arg(0))
                        ?? throw new ArgumentException($"no folder {Arg(0)}: ask for one with crew.pickFolder()");
                    var list = a.GetArrayLength() > 1 && a[1].ValueKind == JsonValueKind.Object && a[1].TryGetProperty("extensions", out var ext) && ext.ValueKind == JsonValueKind.Array
                        ? ext.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                        : null;
                    var files = await Task.Run(() => WidgetFiles.List(given.Path, list));
                    var root = $"https://{view.FolderHost(given.Id)}/";
                    return Bridge.Reply(call.Id, files.Select(f => new
                    {
                        f.Path, f.Folder, f.Name, f.Size,
                        url = root + string.Join("/", f.Path.Split('/').Select(Uri.EscapeDataString)),
                    }));
                case "forgetFolder":
                    view.UnmapFolder(Arg(0));
                    return Bridge.Reply(call.Id, Store.ForgetFolder(view.Id, Arg(0)));
                case "storageGet":
                    return Bridge.Reply(call.Id, Store.DataGet(view.Id, Arg(0)));
                case "storageSet":
                    if (Arg(0).Length == 0) throw new ArgumentException("storage.set needs a key");
                    Store.DataSet(view.Id, Arg(0), a.GetArrayLength() > 1 ? a[1] : JsonDocument.Parse("null").RootElement);
                    return Bridge.Reply(call.Id, null);
                case "storageRemove":
                    return Bridge.Reply(call.Id, Store.DataRemove(view.Id, Arg(0)));
                case "storageKeys":
                    return Bridge.Reply(call.Id, Store.DataKeys(view.Id));
                case "comment":
                    var (attached, mentions) = WidgetComment.Read(a.GetArrayLength() > 2 ? a[2] : default);
                    var posted = await AppHost.Instance.PostCommentAsync(Arg(0), Arg(1), CancellationToken.None, attached, mentions);
                    return Bridge.Reply(call.Id, new { posted.IssueKey, posted.Url });
                case "attachment":
                    var bytes = await AppHost.Instance.Jira.DownloadAttachmentAsync(Arg(0), CancellationToken.None);
                    return Bridge.Reply(call.Id, WidgetComment.DataUrl(bytes, a.GetArrayLength() > 1 && a[1].ValueKind == JsonValueKind.String ? a[1].GetString() : Sniff(bytes)));
                case "download":
                    return Bridge.Reply(call.Id, await DownloadAsync(view, Arg(0), Arg(1)));
                case "gitBranches":
                {
                    var repo = WidgetGit.Repo(AppHost.Instance.Settings.ProjectPaths, Arg(0));
                    var fetched = false;
                    if (a.GetArrayLength() > 1 && a[1].ValueKind == JsonValueKind.Object && a[1].TryGetProperty("fetch", out var ask) && ask.ValueKind == JsonValueKind.True)
                    {
                        try { await AppHost.Instance.Git.FetchNowAsync(repo, CancellationToken.None); fetched = true; }
                        catch (Exception ex) when (ex is not OperationCanceledException) { /* offline: the branches as last fetched */ }
                    }
                    return Bridge.Reply(call.Id, new { fetched, branches = await _git.BranchesAsync(repo, CancellationToken.None) });
                }
                case "gitLog":
                {
                    var o = a.GetArrayLength() > 1 && a[1].ValueKind == JsonValueKind.Object ? a[1] : default;
                    string? Text(string n) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    var limit = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("limit", out var l) && l.TryGetInt32(out var most) ? most : 300;
                    return Bridge.Reply(call.Id, await _git.LogAsync(WidgetGit.Repo(AppHost.Instance.Settings.ProjectPaths, Arg(0)), Text("on") ?? "", Text("missingFrom"), limit, CancellationToken.None));
                }
                case "terminalRun":
                    return Bridge.Reply(call.Id, await RunTerminalAsync(view, a));
                case "terminalList":
                    return Bridge.Reply(call.Id, Terminals.All.Where(s => _widgetTerminals.GetValueOrDefault(s.Id) == view.Id).Select(TerminalReply));
                case "terminalShow":
                    var terminal = OwnTerminal(view, Arg(0));
                    if (terminal is not null) App.OpenTerminal(terminal);
                    return Bridge.Reply(call.Id, terminal is not null);
                case "jiraProjects":
                    return Bridge.Reply(call.Id, await _projects.ForAsync(AppHost.Instance.Settings.ProjectKeys, CancellationToken.None));
                case "reportBug":
                    return Bridge.Reply(call.Id, await ReportBugAsync(view, a.GetArrayLength() > 0 ? a[0] : default));
                case "filesList":
                    return Bridge.Reply(call.Id, Files.List(view.Id, Arg(0)).Select(f => FileReply(view, f)));
                case "filesGet":
                    return Bridge.Reply(call.Id, Files.Get(view.Id, Arg(0)) is { } got ? FileReply(view, got) : null);
                case "filesSave":
                    return Bridge.Reply(call.Id, FileReply(view, Files.Save(view.Id, Arg(0), FileBytes(a.GetArrayLength() > 1 ? a[1] : default))));
                case "filesRemove":
                    return Bridge.Reply(call.Id, Files.Remove(view.Id, Arg(0)));
                case "filesDownload":
                    return Bridge.Reply(call.Id, await DownloadToFilesAsync(view, Arg(0), Arg(1)));
                case "filesOpen":
                    await view.OpenFileAsync(Files.Get(view.Id, Arg(0)) is not null ? Files.PathOf(view.Id, Arg(0)) : throw new FileNotFoundException($"no file {Arg(0)}"));
                    return Bridge.Reply(call.Id, null);
                case "filesReveal":
                    var shown = Files.Get(view.Id, Arg(0)) is not null ? Files.PathOf(view.Id, Arg(0)) : throw new FileNotFoundException($"no file {Arg(0)}");
                    System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{shown}\"");
                    return Bridge.Reply(call.Id, null);
                case "filesExport":
                    var from = Files.Get(view.Id, Arg(0)) is not null ? Files.PathOf(view.Id, Arg(0)) : throw new FileNotFoundException($"no file {Arg(0)}");
                    var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                    Directory.CreateDirectory(downloads);
                    var to = DownloadName.Free(downloads, Path.GetFileName(from));
                    await Task.Run(() => File.Copy(from, to));
                    view.Saved(to);
                    return Bridge.Reply(call.Id, new { path = to, name = Path.GetFileName(to) });
                case "buttons":
                    view.SetButtons(WidgetButtons.Read(a.GetArrayLength() > 0 ? a[0] : default));
                    KeepButtons(view);
                    return Bridge.Reply(call.Id, null);
                case "tabButtons":
                    view.SetTabButtons(WidgetButtons.Read(a.GetArrayLength() > 0 ? a[0] : default, ButtonPlaces.Tab));
                    KeepButtons(view);
                    return Bridge.Reply(call.Id, null);
                default:
                    return Bridge.Error(call.Id, $"unknown method {call.Method}");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"widget {view.Id}: {call.Method}: {ex.Message}");
            return Bridge.Error(call.Id, ex.Message);
        }
    }
}
