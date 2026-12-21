using System.Globalization;

namespace Crew.Core.Teams;

/// <summary>
/// What the calendar's views and the header say about the events they have (no Graph here): the order they show in,
/// the meeting the header marks ("Standup in 6 min"), when Join shows, which reminders are due, where the now-line
/// goes, and the words for a time range.
/// </summary>
public static class CalendarAgenda
{
    /// <summary>The header marks a meeting from this long before it starts until it ends.</summary>
    public static readonly TimeSpan MarkBefore = TimeSpan.FromMinutes(10);

    /// <summary>Join shows on an online meeting from this long before it starts until it ends.</summary>
    public static readonly TimeSpan JoinBefore = TimeSpan.FromMinutes(10);

    /// <summary>A reminder still shows this long after its time (Crew was busy, the PC woke up), never after the start.</summary>
    public static readonly TimeSpan ReminderGrace = TimeSpan.FromMinutes(2);

    /// <summary>Settings' "Remind before" choices, in minutes (0: Off).</summary>
    public static readonly IReadOnlyList<int> RemindChoices = [0, 1, 5, 10];

    /// <summary>Crew in front but nobody has touched the PC this long: a reminder goes to Windows (<see cref="ReminderWay"/>).</summary>
    public static readonly TimeSpan ReminderIdle = TimeSpan.FromMinutes(1);

    /// <summary>All-day events first, then by start, then the shorter first, then by subject (a stable order).</summary>
    public static IReadOnlyList<CalendarEvent> Ordered(IEnumerable<CalendarEvent> events) =>
        events.OrderByDescending(e => e.IsAllDay).ThenBy(e => e.Start).ThenBy(e => e.End).ThenBy(e => e.Subject, StringComparer.CurrentCultureIgnoreCase).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();

    /// <summary>A meeting the header and the reminders care about: timed, still on, not declined.</summary>
    public static bool Counts(CalendarEvent e) =>
        e.IsMeeting && !e.IsAllDay && !e.IsCancelled && e.MyResponse != MeetingResponse.Declined;

    /// <summary>
    /// The meeting the header marks at <paramref name="now"/>: the next one starting within <see cref="MarkBefore"/>,
    /// else one going on (the latest started). Null when none.
    /// </summary>
    public static CalendarEvent? Soon(IEnumerable<CalendarEvent> events, DateTimeOffset now)
    {
        var counting = events.Where(Counts).ToList();
        return counting.Where(e => e.Start > now && e.Start - now <= MarkBefore).OrderBy(e => e.Start).FirstOrDefault()
            ?? counting.Where(e => e.InProgress(now)).OrderByDescending(e => e.Start).FirstOrDefault();
    }

    /// <summary>The header's words for it: "Standup in 6 min", "Standup now" (starting, or going on).</summary>
    public static string Hint(CalendarEvent e, DateTimeOffset now)
    {
        var name = Short(e.Title);
        var minutes = (int)Math.Ceiling((e.Start - now).TotalMinutes);
        return minutes >= 1 ? $"{name} in {minutes} min" : $"{name} now";
    }

    /// <summary>Join shows: an online meeting with a link, still on, from <see cref="JoinBefore"/> before it until it ends.</summary>
    public static bool CanJoin(CalendarEvent e, DateTimeOffset now) =>
        e.JoinUrl is not null && !e.IsCancelled && now >= e.Start - JoinBefore && now < e.End;

    /// <summary>
    /// The meetings whose reminder is due at <paramref name="now"/> (<paramref name="before"/> their start, up to
    /// <see cref="ReminderGrace"/> late and never once started), not yet in <paramref name="told"/>; each is added to it.
    /// Every meeting that <see cref="Counts"/>, online or in a room: accepted, tentative, the user's own or not yet
    /// answered; never a declined or cancelled one, an all-day event or a block of the user's own time. A moved meeting
    /// reminds again (its key has the start). Off (<paramref name="before"/> zero): none.
    /// </summary>
    public static IReadOnlyList<CalendarEvent> RemindersDue(IEnumerable<CalendarEvent> events, DateTimeOffset now, TimeSpan before, ISet<string> told)
    {
        if (before <= TimeSpan.Zero) return [];
        var due = new List<CalendarEvent>();
        foreach (var e in events.Where(Counts).OrderBy(e => e.Start))
        {
            var at = e.Start - before;
            if (now < at || now >= e.Start || now - at > ReminderGrace) continue;
            if (told.Add(ReminderKey(e))) due.Add(e);
        }
        return due;
    }

    /// <summary>A reminder's key: the occurrence and its start.</summary>
    public static string ReminderKey(CalendarEvent e) => e.Id + "|" + e.Start.UtcTicks;

    /// <summary>The reminder's words: "Standup in 5 min" (the minutes as they are now).</summary>
    public static string Reminder(CalendarEvent e, DateTimeOffset now) => Hint(e, now);

    /// <summary>
    /// Where a meeting's reminder shows, one way only: Crew's own toast while Crew is the window in front and in use
    /// (input in the last <see cref="ReminderIdle"/>); else a Windows notification, which stays in Action Center. A
    /// reminder is about a time, not a backlog: it never waits for the user to come back, and is never dropped.
    /// </summary>
    public static ChatNoticeWay ReminderWay(bool crewInFront, TimeSpan idle) =>
        crewInFront && idle < ReminderIdle ? ChatNoticeWay.InWindow : ChatNoticeWay.Windows;

    /// <summary>
    /// A meeting's reminder as shown, <see cref="ReminderWay"/>'s one way: in Crew, "Standup in 5 min"; on Windows the
    /// name, then when and where ("09:00–09:15 · Room 4"). <see cref="MeetingReminder.Join"/> is the meeting's link, or
    /// null for one in a room: no Join then. Where is <see cref="CalendarEvent.Where"/>. A link that isn't Teams' says its
    /// host on the meeting's line ("Standup in 5 min · zoom.us", "09:00–09:15 · zoom.us", after the room when there is
    /// one: <see cref="TeamsApp.JoinHost"/>), as a notification's Join has no hover to say where it goes.
    /// </summary>
    public static MeetingReminder ReminderOf(CalendarEvent e, DateTimeOffset now, TimeZoneInfo zone, bool crewInFront, TimeSpan idle)
    {
        var way = ReminderWay(crewInFront, idle);
        var join = e.JoinUrl is { Length: > 0 } link ? link : null;
        var host = TeamsApp.JoinHost(join);
        var where = e.Where;
        static string Line(params string[] parts) => string.Join(" · ", parts.Where(p => p.Length > 0));
        return way == ChatNoticeWay.InWindow
            ? new(way, Line(Reminder(e, now), host), "", join)
            : new(way, Short(e.Title), Line(TimeRange(e, zone), where, host == where ? "" : host), join);
    }

    /// <summary>
    /// The issue keys a meeting's text names that become links: the user's projects' when Settings names some; with
    /// none named, only the keys Crew <paramref name="known"/> (its issue cache), as meeting titles are full of words
    /// shaped like keys ("COVID-19", "UTF-8", "SHA-256", "Q4-2026").
    /// </summary>
    public static IReadOnlyList<string> IssueKeys(string? text, IEnumerable<string>? projects, Func<string, bool> known)
    {
        var only = projects?.Where(p => p.Trim().Length > 0).ToList() ?? [];
        var keys = ChatText.IssueKeys(text, only);
        return only.Count > 0 ? keys : keys.Where(known).ToList();
    }

    /// <summary>
    /// Where the now-line goes in a day's ordered list: before the first timed event that hasn't ended (past ones above
    /// it, the one going on and the next below); the list's length when all are over. All-day events stay on top.
    /// </summary>
    public static int NowIndex(IReadOnlyList<CalendarEvent> ordered, DateTimeOffset now)
    {
        for (var i = 0; i < ordered.Count; i++)
            if (!ordered[i].IsAllDay && !ordered[i].Ended(now)) return i;
        return ordered.Count;
    }

    /// <summary>"09:00–09:30" in <paramref name="zone"/>, "All day", or with the days when it spans more than one.</summary>
    public static string TimeRange(CalendarEvent e, TimeZoneInfo zone, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var start = TimeZoneInfo.ConvertTime(e.Start, zone);
        var end = TimeZoneInfo.ConvertTime(e.End, zone);
        if (e.IsAllDay)
        {
            var days = (DateOnly.FromDateTime(end.DateTime).DayNumber - DateOnly.FromDateTime(start.DateTime).DayNumber);
            return days <= 1 ? "All day" : $"All day · {start.ToString("ddd d", culture)}–{end.AddDays(-1).ToString("ddd d", culture)}";
        }
        var from = start.ToString("HH:mm", CultureInfo.InvariantCulture);
        var to = end.ToString("HH:mm", CultureInfo.InvariantCulture);
        return start.Date == end.Date || end.TimeOfDay == TimeSpan.Zero && end.Date == start.Date.AddDays(1)
            ? $"{from}–{to}"
            : $"{start.ToString("ddd", culture)} {from}–{end.ToString("ddd", culture)} {to}";
    }

    /// <summary>
    /// A long subject cut to <paramref name="max"/> characters with "…", counted as the eye does (text elements): an
    /// emoji or an accented letter is never cut in half.
    /// </summary>
    public static string Short(string text, int max = 40)
    {
        text = text.Trim();
        var letters = new StringInfo(text);
        return letters.LengthInTextElements <= max ? text : letters.SubstringByTextElements(0, max - 1).TrimEnd() + "…";
    }

    /// <summary>
    /// What a read changed against the copy on screen, by event id: new events, events that are different
    /// (<see cref="CalendarEvent.SameAs"/>), and ids that went. A view changes only those.
    /// </summary>
    public static CalendarChanges Diff(IEnumerable<CalendarEvent> before, IEnumerable<CalendarEvent> after)
    {
        var old = before.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        var now = after.GroupBy(e => e.Id).Select(g => g.First()).ToList();
        var added = now.Where(e => !old.ContainsKey(e.Id)).ToList();
        var changed = now.Where(e => old.TryGetValue(e.Id, out var was) && !was.SameAs(e)).ToList();
        var ids = now.Select(e => e.Id).ToHashSet();
        var removed = old.Keys.Where(id => !ids.Contains(id)).ToList();
        return new CalendarChanges(added, changed, removed);
    }
}

/// <summary>A read's changes against what a view shows.</summary>
public sealed record CalendarChanges(IReadOnlyList<CalendarEvent> Added, IReadOnlyList<CalendarEvent> Changed, IReadOnlyList<string> Removed)
{
    public bool Any => Added.Count + Changed.Count + Removed.Count > 0;
}

/// <summary>
/// A meeting's reminder: where it shows (<see cref="CalendarAgenda.ReminderWay"/>), its words (Crew's toast has only
/// <see cref="Title"/>), and the link Join opens; null: no Join (a meeting in a room).
/// </summary>
public sealed record MeetingReminder(ChatNoticeWay Way, string Title, string Body, string? Join);
