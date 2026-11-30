using System.Globalization;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

public record TaskRow(string Key, string Summary, string Status, string? Priority, TimeSpan InStatus, int SubtasksTotal, int SubtasksDone, bool Stale, string Url);

public record MemberRow(TeamMember Member, IReadOnlyList<TaskRow> Tasks);

public static class BoardView
{
    public static IReadOnlyList<MemberRow> Build(IReadOnlyList<JiraIssue> board, CrewSettings s, DateTimeOffset now) =>
        s.Team.Select(m => new MemberRow(m, board
                .Where(i => i.Assignee?.AccountId == m.AccountId)
                .OrderByDescending(i => i.Updated)
                .Select(i => new TaskRow(
                    i.Key, i.Summary, i.Status, i.Priority,
                    now - (i.StatusCategoryChanged ?? i.Updated),
                    i.SubtasksTotal, i.SubtasksDone,
                    now - i.Updated > TimeSpan.FromDays(s.StaleDays),
                    s.IssueUrl(i.Key)))
                .ToList()))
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
