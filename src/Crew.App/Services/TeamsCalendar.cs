using System.Diagnostics;
using Crew.Core.Teams;
using Microsoft.Identity.Client;

namespace Crew.App.Services;

/// <summary>
/// The user's Teams meetings (their Outlook calendar, <see cref="CalendarClient"/> over Graph) for the title bar's
/// calendar: the events of a range on screen, the next few hours for the header's mark and the reminders, and answers to
/// invitations. Reading has its own token (<see cref="TeamsClock.CalendarScopes"/>), asked for only when the user
/// connects the calendar (<see cref="ConnectAsync"/>); answering another (<see cref="TeamsClock.CalendarAnswerScopes"/>),
/// the first time the user answers.
/// <para>
/// What runs on its own, only while Settings.CalendarOn and the calendar is connected: every 30 s a look at the next
/// hours Crew has (no Graph) for reminders, and a read of the next <see cref="CalendarPace.Ahead"/> every
/// <see cref="CalendarPace.Every"/>. A range on screen is read when its view opens and at most every
/// <see cref="CalendarPace.Every"/> while it shows (<see cref="ReadAsync"/>). A 429 waits and slows everything down
/// (<see cref="CalendarPace"/>). Events come on a background thread. The log has timings and counts, never a meeting's
/// words.
/// </para>
/// </summary>
public sealed class TeamsCalendar
{
    public static TeamsCalendar Instance { get; } = new();

    /// <summary>How often the background look runs (reminders from what Crew has; a read only when it's due).</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    /// <summary>Ranges kept read (the dropdown's three, the tab's days and weeks gone through).</summary>
    private const int KeepRanges = 16;

    public enum CalendarState
    {
        /// <summary>Nothing asked yet.</summary>
        Idle,
        /// <summary>The calendar works.</summary>
        Ready,
        /// <summary>No Microsoft account connected (Settings → Microsoft).</summary>
        NoAccount,
        /// <summary>Not connected yet, or the permission went: the user connects once (<see cref="ConnectAsync"/>).</summary>
        NeedsConsent,
        /// <summary>Outlook refused the read (403): the organisation doesn't allow Crew's calendar permission.</summary>
        Refused,
        /// <summary>Outlook refused the token (401): sign in to Microsoft again.</summary>
        SignedOut,
    }

    private static Crew.Core.Settings.CrewSettings S => AppHost.Instance.Settings;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly CalendarPace _pace = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTimeOffset At, IReadOnlyList<CalendarEvent> Events)> _ranges = [];
    private readonly HashSet<string> _told = [];
    private IReadOnlyList<CalendarEvent> _upcoming = [];
    private DateTimeOffset? _upcomingAt;
    private Timer? _timer;
    private int _ticking;

    public CalendarState State { get; private set; }

    /// <summary>What went wrong last, in words for the user; null when all is well.</summary>
    public string? Error { get; private set; }

    /// <summary>The user's time zone: the views draw in it, and all-day events take its midnights (Graph gives times in UTC).</summary>
    public static TimeZoneInfo Zone => TimeZoneInfo.Local;

    /// <summary>The calendar is on in Settings (its button shows).</summary>
    public static bool On => S.CalendarOn;

    /// <summary>Connected: a Microsoft account, and the user allowed the calendar once.</summary>
    public static bool Connected => TeamsClock.Connected && S.CalendarConnected;

    /// <summary>The calendar can't show until the user does something (Connect, Settings).</summary>
    public bool Blocked => !Connected || State is CalendarState.NeedsConsent or CalendarState.NoAccount or CalendarState.Refused or CalendarState.SignedOut;

    /// <summary>The next hours' meetings as last read (the header's mark, the reminders).</summary>
    public IReadOnlyList<CalendarEvent> Upcoming { get { lock (_gate) return _upcoming; } }

    /// <summary>The state changed, or the next hours did (the header's mark follows).</summary>
    public event Action? Changed;

    /// <summary>An answer changed an event (each view changes that one element).</summary>
    public event Action<CalendarEvent>? Patched;

    /// <summary>A meeting's reminder is due, online or in a room (Settings → Microsoft → Calendar → Remind before).</summary>
    public event Action<CalendarEvent>? ReminderDue;

    /// <summary>
    /// Follows Settings: the background look runs while the calendar is on and connected, else it stops. Called when
    /// Crew starts and after Settings are saved; nothing reads Outlook until the user connected the calendar.
    /// </summary>
    public void Start()
    {
        if (On && Connected)
        {
            if (_timer is not null) return;
            _timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(5), Tick);
            Log.Write("teams calendar: on (the next hours every 5 min)");
        }
        else Stop();
        Changed?.Invoke();
    }

    private void Stop()
    {
        if (Interlocked.Exchange(ref _timer, null) is not { } timer) return;
        timer.Dispose();
        Log.Write("teams calendar: off");
    }

    /// <summary>Forgets everything (Microsoft disconnected): the look stops, the copies go, Connect again next time.</summary>
    public void Reset()
    {
        Stop();
        lock (_gate)
        {
            _ranges.Clear();
            _upcoming = [];
            _upcomingAt = null;
            _told.Clear();
        }
        _pace.Reset();
        if (S.CalendarConnected) SaveConnected(false);
        SetState(CalendarState.Idle, null);
        Changed?.Invoke();
    }

    /// <summary>
    /// Connect, from the user's click: Microsoft's window when Crew may not read the calendar yet (a one-time
    /// consent), then remembered and read. Returns whether the calendar works.
    /// </summary>
    public async Task<bool> ConnectAsync()
    {
        if (!TeamsClock.Connected)
        {
            SetState(CalendarState.NoAccount, "Connect your Microsoft account in Settings → Microsoft first.");
            return false;
        }
        try
        {
            await TeamsClock.Instance.CalendarTokenAsync(true, CancellationToken.None);
        }
        catch (MsalException ex)
        {
            Log.Write($"teams calendar: connect: {ex.GetType().Name} {ex.ErrorCode}");
            SetState(CalendarState.NeedsConsent, ex.ErrorCode == MsalError.AuthenticationCanceledError ? "Cancelled." : "Microsoft didn't allow the calendar: " + ex.Message);
            return false;
        }
        SaveConnected(true);
        SetState(CalendarState.Ready, null);
        Start();
        var first = await ReadUpcomingAsync(CancellationToken.None);
        return first.Ok || first.Problem == ChatProblem.Throttled;
    }

    /// <summary>The copy of a range, and when it was read; null when Crew hasn't read it.</summary>
    public (DateTimeOffset At, IReadOnlyList<CalendarEvent> Events)? Cached(CalendarRange range)
    {
        lock (_gate) return _ranges.TryGetValue(range.Key, out var had) ? had : null;
    }

    /// <summary>A view's refresh would read Outlook now (5 minutes since the range was read; slower after a 429).</summary>
    public bool Due(CalendarRange range) => Cached(range) is { } had && _pace.Due(had.At, DateTimeOffset.UtcNow, CalendarPace.Every);

    /// <summary>
    /// A range's events: read from Outlook when it's due (a view <paramref name="opening"/>: unless read in the last
    /// minute; a view's refresh: every 5 minutes at most, slower after a 429), else the copy Crew has. Not connected:
    /// NeedsSignIn and nothing read.
    /// </summary>
    public async Task<ChatResult<IReadOnlyList<CalendarEvent>>> ReadAsync(CalendarRange range, bool opening, CancellationToken ct = default)
    {
        var had = Cached(range);
        var now = DateTimeOffset.UtcNow;
        var due = opening ? _pace.DueOnOpen(had?.At, now) : _pace.Due(had?.At, now, CalendarPace.Every);
        if (!due && had is { } copy) return ChatResult<IReadOnlyList<CalendarEvent>>.Of(copy.Events);
        if (!due) return new(null, ChatProblem.Throttled, "Outlook asked Crew to wait; it reads again soon.", _pace.QuietUntil - now);
        var result = await RunAsync(range.Span == CalendarSpan.Week ? "week" : "day", (c, t) => c.EventsAsync(range, t), ct);
        if (!result.Ok) return had is { } old && result.Problem == ChatProblem.Throttled ? ChatResult<IReadOnlyList<CalendarEvent>>.Of(old.Events) : result;
        lock (_gate)
        {
            _ranges[range.Key] = (DateTimeOffset.UtcNow, result.Value!);
            if (_ranges.Count > KeepRanges)
                foreach (var key in _ranges.OrderBy(r => r.Value.At).Take(_ranges.Count - KeepRanges).Select(r => r.Key).ToList()) _ranges.Remove(key);
        }
        return result;
    }

    /// <summary>
    /// Answers an invitation (accept, tentative, decline, with a short message; the organizer is told). The first time,
    /// Microsoft's window asks to allow Crew to answer (Calendars.ReadWrite). The answer shows at once in every view
    /// (<see cref="Patched"/>), without reading Outlook again.
    /// </summary>
    public async Task<ChatResult<bool>> AnswerAsync(CalendarEvent e, MeetingAnswer answer, string? comment)
    {
        var done = await RunAsync("answer", (c, t) => c.AnswerAsync(e.Id, answer, comment, t), CancellationToken.None, answering: true);
        if (!done.Ok) return done;
        var patched = e with { MyResponse = MeetingResponses.Of(answer) };
        lock (_gate)
        {
            foreach (var key in _ranges.Keys.ToList())
            {
                var (at, events) = _ranges[key];
                if (events.Any(x => x.Id == e.Id)) _ranges[key] = (at, events.Select(x => x.Id == e.Id ? patched : x).ToList());
            }
            _upcoming = _upcoming.Select(x => x.Id == e.Id ? patched : x).ToList();
        }
        Log.Write($"teams calendar: answered {answer}");
        Patched?.Invoke(patched);
        Changed?.Invoke(); // a declined meeting is no longer the header's
        return done;
    }

    /// <summary>The background look: reminders from the next hours Crew has; a read of them when it's due.</summary>
    private async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            if (!On || !Connected) return;
            if (_pace.Due(_upcomingAt, DateTimeOffset.UtcNow, CalendarPace.Every)) await ReadUpcomingAsync(CancellationToken.None);
            var before = TimeSpan.FromMinutes(Math.Max(0, S.CalendarRemindMinutes));
            IReadOnlyList<CalendarEvent> due;
            lock (_gate) due = CalendarAgenda.RemindersDue(_upcoming, DateTimeOffset.Now, before, _told);
            foreach (var e in due) ReminderDue?.Invoke(e);
        }
        catch (Exception ex) { Log.Write("teams calendar: " + ex.Message); }
        finally { Volatile.Write(ref _ticking, 0); }
    }

    /// <summary>Reads the next hours now (Connect, and the background look when it's due).</summary>
    private async Task<ChatResult<IReadOnlyList<CalendarEvent>>> ReadUpcomingAsync(CancellationToken ct)
    {
        var range = CalendarRange.Upcoming(DateTimeOffset.Now, CalendarPace.Ahead, Zone);
        var result = await RunAsync("next hours", (c, t) => c.EventsAsync(range, t), ct);
        if (!result.Ok) return result;
        bool changed;
        lock (_gate)
        {
            changed = _upcomingAt is null || CalendarAgenda.Diff(_upcoming, result.Value!).Any;
            _upcoming = result.Value!;
            _upcomingAt = DateTimeOffset.UtcNow;
        }
        if (changed) Changed?.Invoke();
        return result;
    }

    private void SaveConnected(bool on)
    {
        var store = AppHost.Instance.SettingsStore;
        var saved = store.Load();
        saved.CalendarConnected = S.CalendarConnected = on;
        store.Save(saved);
    }

    private void SetState(CalendarState state, string? error)
    {
        if (State == state && Error == error) return;
        State = state;
        Error = error;
        Changed?.Invoke();
    }

    /// <summary>
    /// One Graph call: the token problems as results (no calendar token: NeedsSignIn), a 429's wait noted, a timing
    /// line in the log (a count, never a meeting's words or a token).
    /// </summary>
    private async Task<ChatResult<T>> RunAsync<T>(string what, Func<CalendarClient, CancellationToken, Task<ChatResult<T>>> call, CancellationToken ct, bool answering = false)
    {
        if (!TeamsClock.Connected)
        {
            SetState(CalendarState.NoAccount, "Connect your Microsoft account in Settings → Microsoft first.");
            return new(default, ChatProblem.NeedsSignIn, Error);
        }
        if (!S.CalendarConnected && !answering)
        {
            SetState(CalendarState.NeedsConsent, null);
            return new(default, ChatProblem.NeedsSignIn, "Connect the calendar first.");
        }
        var client = new CalendarClient(_http,
            t => TeamsClock.Instance.CalendarTokenAsync(false, t),
            t => TeamsClock.Instance.CalendarAnswerTokenAsync(true, t),
            Zone);
        var watch = Stopwatch.StartNew();
        ChatResult<T> result;
        try
        {
            result = await call(client, ct);
        }
        catch (MsalException ex) when (answering)
        {
            // The answer permission, asked the first time the user answers: refused or cancelled. Reading goes on.
            Log.Write($"teams calendar: {what}: no answer token ({ex.GetType().Name} {ex.ErrorCode})");
            return new(default, ChatProblem.NeedsSignIn, ex.ErrorCode == MsalError.AuthenticationCanceledError
                ? "Cancelled." : "Microsoft didn't allow Crew to answer invitations.");
        }
        catch (MsalException ex)
        {
            Log.Write($"teams calendar: {what}: no calendar token ({ex.GetType().Name} {ex.ErrorCode})");
            SetState(CalendarState.NeedsConsent, "Connect the calendar again.");
            return new(default, ChatProblem.NeedsSignIn, Error);
        }
        var count = result.Value is IReadOnlyList<CalendarEvent> list ? $", {list.Count} events" : "";
        Log.Write($"timing: teams calendar {what} in {watch.ElapsedMilliseconds} ms{count}{(result.Ok ? "" : $" ({result.Problem})")}");
        if (result.Value is CalendarEvents { Cut: true } cut)
            Log.Write($"teams calendar: {what}: cut at {CalendarClient.MaxPages} pages, Outlook has more than these {cut.Count} events");
        switch (result.Problem)
        {
            case ChatProblem.None:
                SetState(CalendarState.Ready, null);
                break;
            case ChatProblem.Throttled:
                _pace.Throttled(result.RetryAfter, DateTimeOffset.UtcNow);
                Log.Write($"teams calendar: Outlook asks to slow down; waiting {(result.RetryAfter ?? ChatClient.DefaultRetry).TotalSeconds:0} s, then reading {_pace.Slow(DateTimeOffset.UtcNow)}× less often for a while");
                break;
            case ChatProblem.SignedOut:
                SetState(CalendarState.SignedOut, result.Error);
                break;
            case ChatProblem.Forbidden when !answering:
                SetState(CalendarState.Refused, result.Error);
                break;
            default:
                Log.Write($"teams calendar: {what}: {result.Problem}");
                break;
        }
        return result;
    }
}
