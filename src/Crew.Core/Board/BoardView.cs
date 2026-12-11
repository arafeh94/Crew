using System.Globalization;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>A board row. Reporter and Assignee are display names; Assignee is null when no one is assigned.</summary>
public record TaskRow(string Key, string Summary, string Status, string? Priority, TimeSpan InStatus, int SubtasksTotal, int SubtasksDone, bool Stale, string Url, string? Type = null,
    string? Reporter = null, string? Assignee = null, DateOnly? Due = null)
{
    /// <summary>The row's second line: "Bug · New · 4h in status · Reporter · Assignee" (then subtasks when it has any).</summary>
    public string Meta() => string.Concat(MetaBefore, Status, MetaAfter());

    /// <summary>The second line before the status ("Bug · "), which the app writes in the status's own colour.</summary>
    public string MetaBefore => Type is { } type ? type + " · " : "";

    /// <summary>The second line after the status (" · 4h in status · …").</summary>
    public string MetaAfter()
    {
        var meta = new List<string> { "" };
        meta.Add(BoardView.FormatDuration(InStatus) + " in status");
        if (Due is { } due) meta.Add("Due " + Deadline.Short(due));
        if (Reporter is { Length: > 0 } reporter) meta.Add(reporter);
        meta.Add(Assignee is { Length: > 0 } assignee ? assignee : "Unassigned");
        if (SubtasksTotal > 0) meta.Add($"subtasks {SubtasksDone}/{SubtasksTotal}");
        return string.Join(" · ", meta);
    }
}

public record MemberRow(TeamMember Member, IReadOnlyList<TaskRow> Tasks);

public static class BoardView
{
    /// <summary>A row per team member: the people with issues first, then those without, each in the team's order.</summary>
    /// <param name="name">How a person is named on the rows (the app's Teams names); their Jira name without it.</param>
    public static IReadOnlyList<MemberRow> Build(IReadOnlyList<JiraIssue> board, CrewSettings s, DateTimeOffset now, Func<JiraUser, string>? name = null) =>
        s.Team.Select(m => new MemberRow(m, Rows(board.Where(i => i.Assignee?.AccountId == m.AccountId), s, now, name)))
            .OrderBy(r => r.Tasks.Count == 0) // stable: the team's order within each
            .ToList();

    /// <summary>Board rows for any set of issues, in the board's sort order (newest update first by default).</summary>
    public static IReadOnlyList<TaskRow> Rows(IEnumerable<JiraIssue> issues, CrewSettings s, DateTimeOffset now, Func<JiraUser, string>? name = null) =>
        BoardSort.Apply(issues, s.BoardSort)
            .Select(i => new TaskRow(
                i.Key, i.Summary, i.Status, i.Priority,
                now - (i.StatusCategoryChanged ?? i.Updated),
                i.SubtasksTotal, i.SubtasksDone,
                Staleness.IsStale(i, s.StaleDays, now),
                s.IssueUrl(i.Key),
                i.Type,
                i.Reporter is { } r ? name?.Invoke(r) ?? r.DisplayName : null,
                i.Assignee is { } a ? name?.Invoke(a) ?? a.DisplayName : null,
                i.Due))
            .ToList();

    public static string FormatDuration(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalMinutes < 60) return ((int)t.TotalMinutes).ToString(CultureInfo.InvariantCulture) + "m";
        if (t.TotalHours < 24) return ((int)t.TotalHours).ToString(CultureInfo.InvariantCulture) + "h";
        return ((int)t.TotalDays).ToString(CultureInfo.InvariantCulture) + "d";
    }

    public static string Ago(DateTimeOffset at, DateTimeOffset now) =>
        now - at < TimeSpan.FromMinutes(1) ? "now" : FormatDuration(now - at) + " ago";
}
