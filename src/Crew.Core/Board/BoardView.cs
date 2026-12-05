using System.Globalization;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

public record TaskRow(string Key, string Summary, string Status, string? Priority, TimeSpan InStatus, int SubtasksTotal, int SubtasksDone, bool Stale, string Url, string? Type = null);

public record MemberRow(TeamMember Member, IReadOnlyList<TaskRow> Tasks);

public static class BoardView
{
    public static IReadOnlyList<MemberRow> Build(IReadOnlyList<JiraIssue> board, CrewSettings s, DateTimeOffset now) =>
        s.Team.Select(m => new MemberRow(m, Rows(board.Where(i => i.Assignee?.AccountId == m.AccountId), s, now)))
            .ToList();

    /// <summary>Board rows for any set of issues, in the board's sort order (newest update first by default).</summary>
    public static IReadOnlyList<TaskRow> Rows(IEnumerable<JiraIssue> issues, CrewSettings s, DateTimeOffset now) =>
        BoardSort.Apply(issues, s.BoardSort)
            .Select(i => new TaskRow(
                i.Key, i.Summary, i.Status, i.Priority,
                now - (i.StatusCategoryChanged ?? i.Updated),
                i.SubtasksTotal, i.SubtasksDone,
                now - i.Updated > TimeSpan.FromDays(s.StaleDays),
                s.IssueUrl(i.Key),
                i.Type))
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
