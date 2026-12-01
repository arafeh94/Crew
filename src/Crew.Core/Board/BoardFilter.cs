using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>
/// The board's filters: who (everyone / me / one member, in <see cref="CrewSettings"/>), status and issue type.
/// The default status on the team board uses the poller's snapshot; anything else is a Jira search.
/// </summary>
public static class BoardFilter
{
    public const string Working = "working";
    public const string ToDo = "todo";
    public const string InProgress = "inprogress";
    public const string Open = "open";
    public const string Done = "done";
    public const int DoneDays = 7;

    public static readonly IReadOnlyList<(string Key, string Label)> Statuses =
    [
        (Working, "Working on"),
        (ToDo, "To do"),
        (InProgress, "In progress"),
        (Open, "All open"),
        (Done, $"Done ({DoneDays} days)"),
    ];

    /// <summary>The saved status, or the default: all open for "Assigned to me" (as before), else "Working on".</summary>
    public static string Status(CrewSettings s) =>
        Statuses.Any(x => x.Key == s.BoardStatus) ? s.BoardStatus! : s.BoardMineOnly || Unassigned(s) ? Open : Working;

    /// <summary>The "Unassigned" view ("Assigned to me" wins if both are set).</summary>
    public static bool Unassigned(CrewSettings s) => s.BoardUnassigned && !s.BoardMineOnly;

    /// <summary>True when the board can't come from the poller's snapshot (which only holds the team's working issues).</summary>
    public static bool NeedsSearch(CrewSettings s) => s.BoardMineOnly || Unassigned(s) || Status(s) != Working;

    public static string Jql(CrewSettings s)
    {
        var who = s.BoardMineOnly ? "assignee = currentUser()"
            : Unassigned(s) ? "assignee is EMPTY"
            : s.BoardMember is { } m ? $"assignee = {Quote(m)}"
            : $"assignee in ({List(Shown(s).Select(t => t.AccountId))})";
        var status = Status(s) switch
        {
            ToDo => "statusCategory = \"To Do\"",
            InProgress => "status = \"In Progress\"", // the status itself, not Jira's category (which adds review/QA)
            Open => "statusCategory != Done",
            Done => $"statusCategory = Done AND statusCategoryChangedDate >= -{DoneDays}d",
            _ => $"status in ({List(s.InProgressStatuses)})",
        };
        return $"project in ({List(s.ProjectKeys)}) AND {who} AND {status} ORDER BY updated DESC";
    }

    /// <summary>The members the board shows: one member, the chosen group (if it still has anyone), or the whole team.</summary>
    public static IReadOnlyList<TeamMember> Shown(CrewSettings s)
    {
        if (s.BoardMember is { } id && s.Team.FirstOrDefault(m => m.AccountId == id) is { } one) return [one];
        if (s.BoardGroup is { } g && TeamGroups.Members(s.Team, g) is { Count: > 0 } group) return group;
        return s.Team;
    }

    /// <summary>Keeps issues of the chosen type (all when none is chosen).</summary>
    public static IReadOnlyList<JiraIssue> ByType(IReadOnlyList<JiraIssue> issues, string? type) =>
        string.IsNullOrEmpty(type) ? issues : issues.Where(i => string.Equals(i.Type, type, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>The types to offer: those present, plus the chosen one so it stays selectable.</summary>
    public static IReadOnlyList<string> Types(IEnumerable<JiraIssue> issues, string? chosen) =>
        issues.Select(i => i.Type).OfType<string>()
            .Append(chosen).OfType<string>().Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    private static string List(IEnumerable<string> values) => string.Join(",", values.Select(Quote));

    private static string Quote(string v) => "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
