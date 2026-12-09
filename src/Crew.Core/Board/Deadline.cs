using System.Globalization;
using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>How close a due date is: its colour wherever Crew shows one (red late, amber today, plain otherwise).</summary>
public enum DueTone { Later, Today, Late }

/// <summary>
/// A task's due date (Jira's Due date) as Crew writes it: the board's Due column ("Dec 11 · in 2 days"), the line under
/// an issue's title and its Details tile ("Fri, Dec 11 · in 2 days"), and Home's Your deadlines card. One wording
/// everywhere.
/// </summary>
public static class Deadline
{
    /// <summary>Today on this PC (due dates are calendar days).</summary>
    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(now.LocalDateTime);

    public static DueTone Tone(DateOnly due, DateOnly today) =>
        due < today ? DueTone.Late : due == today ? DueTone.Today : DueTone.Later;

    /// <summary>"today", "tomorrow", "in 3 days", "1d late", "5d late".</summary>
    public static string Far(DateOnly due, DateOnly today)
    {
        var days = due.DayNumber - today.DayNumber;
        return days switch
        {
            0 => "today",
            1 => "tomorrow",
            > 1 => $"in {days} days",
            _ => $"{-days}d late",
        };
    }

    /// <summary>"Dec 11".</summary>
    public static string Short(DateOnly due) => due.ToString("MMM d", CultureInfo.InvariantCulture);

    /// <summary>"Fri, Dec 11".</summary>
    public static string Long(DateOnly due) => due.ToString("ddd, MMM d", CultureInfo.InvariantCulture);

    /// <summary>
    /// The board's Due column, only how far (the date is in the row's meta line): "Today", "In 2d", "Late 5d"; past
    /// 30 days in months ("In 2m"), past a year in years ("Late 1y").
    /// </summary>
    public static string Board(DateOnly due, DateOnly today)
    {
        var days = due.DayNumber - today.DayNumber;
        if (days == 0) return "Today";
        var n = Math.Abs(days);
        var span = n < 30 ? $"{n}d" : n < 365 ? $"{n / 30}m" : $"{n / 365}y";
        return (days > 0 ? "In " : "Late ") + span;
    }

    /// <summary>After the long date ("Fri, Dec 11 · in 2 days"): how far off, or nothing for today (the date says it).</summary>
    public static string After(DateOnly due, DateOnly today) => due == today ? "· today" : "· " + Far(due, today);
}

/// <summary>An open task the user holds a role on, with the roles they hold and whether it waits on them.</summary>
/// <param name="WaitingForMe">They are its assignee now: the issue is in a step that waits on them.</param>
public record MyDeadline(JiraIssue Issue, IReadOnlyList<string> Roles, bool WaitingForMe);

/// <summary>Home's Your deadlines card: which tasks it lists, in what order, and the Jira search that finds them.</summary>
public static class MyDeadlines
{
    /// <summary>
    /// The open tasks <paramref name="me"/> holds any role on (assignee, reporter, or a people field such as QA or Lead),
    /// nearest due date first, the ones with no due date last. <paramref name="roleNames"/>: a people field's id → its
    /// name ("QA"); a field it doesn't name shows by its id. <paramref name="donePhase"/>: a status in the user's done
    /// phase (<see cref="Settings.StatusMenus.InDonePhase"/>, e.g. Ready for Release) is left out as Done is.
    /// </summary>
    public static IReadOnlyList<MyDeadline> Of(IEnumerable<JiraIssue> issues, string me, IReadOnlyDictionary<string, string>? roleNames = null,
        Func<string, bool>? donePhase = null)
    {
        var list = new List<MyDeadline>();
        foreach (var i in issues)
        {
            if (string.Equals(i.StatusCategory, "done", StringComparison.OrdinalIgnoreCase)) continue;
            if (donePhase?.Invoke(i.Status) == true) continue;
            var roles = new List<string>();
            if (i.Assignee?.AccountId == me) roles.Add("Assignee");
            if (i.Reporter?.AccountId == me) roles.Add("Reporter");
            foreach (var (field, holders) in i.Roles ?? new Dictionary<string, IReadOnlyList<string>>())
                if (holders.Contains(me))
                {
                    var name = roleNames?.GetValueOrDefault(field) ?? field;
                    if (!roles.Contains(name, StringComparer.OrdinalIgnoreCase)) roles.Add(name);
                }
            if (roles.Count > 0) list.Add(new MyDeadline(i, roles, i.Assignee?.AccountId == me));
        }
        return list
            .OrderBy(d => d.Issue.Due is null)
            .ThenBy(d => d.Issue.Due)
            .ThenBy(d => d.Issue.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The search for them: the projects' open issues where the user is the assignee, the reporter or in one of the
    /// people fields searches read (customfield_10050 → cf[10050]), nearest due date first.
    /// </summary>
    public static string Jql(IEnumerable<string> projects, IEnumerable<string> peopleFields)
    {
        var who = new List<string> { "assignee = currentUser()", "reporter = currentUser()" };
        foreach (var id in peopleFields.Order(StringComparer.Ordinal))
            if (id.StartsWith("customfield_", StringComparison.OrdinalIgnoreCase) && id[12..].All(char.IsAsciiDigit) && id.Length > 12)
                who.Add($"cf[{id[12..]}] = currentUser()");
        var keys = string.Join(", ", projects.Select(k => '"' + k + '"'));
        return $"project in ({keys}) AND statusCategory != Done AND ({string.Join(" OR ", who)}) ORDER BY duedate ASC, updated DESC";
    }
}
