using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>
/// The board's filters: who (everyone / me / one member, in <see cref="CrewSettings"/>), one exact Jira status and
/// issue type. The team's in-progress status uses the poller's snapshot; anything else is a Jira search.
/// </summary>
public static class BoardFilter
{
    /// <summary>The status shown when none is chosen: the team's in-progress status (the live snapshot).</summary>
    public const string DefaultStatus = "In Progress";

    /// <summary>Keys the old category-style filter saved ("working", "todo", …): read as no choice.</summary>
    private static readonly HashSet<string> OldKeys = new(StringComparer.OrdinalIgnoreCase) { "working", "todo", "inprogress", "open", "done" };

    /// <summary>The filter value for every status (no status condition).</summary>
    public const string All = "all:";

    /// <summary>Prefix of a custom filter's value: "custom:" + its name (Settings → Jira → Status filters).</summary>
    public const string CustomTag = "custom:";

    /// <summary>
    /// The chosen filter: an exact Jira status name, <see cref="All"/>, or <see cref="CustomTag"/> + a custom filter's
    /// name; <see cref="DefaultStatus"/> when none is chosen (or the custom filter is gone).
    /// </summary>
    public static string Status(CrewSettings s)
    {
        var v = s.BoardStatus?.Trim();
        if (string.IsNullOrEmpty(v) || OldKeys.Contains(v)) return DefaultStatus;
        if (v.StartsWith(CustomTag, StringComparison.Ordinal)) return Custom(s) is not null ? v : DefaultStatus;
        return v;
    }

    /// <summary>The chosen custom filter, if a custom one is chosen.</summary>
    public static StatusFilter? Custom(CrewSettings s) =>
        s.BoardStatus is { } v && v.StartsWith(CustomTag, StringComparison.Ordinal)
            ? s.CustomStatusFilters.FirstOrDefault(f => f.Name.Equals(v[CustomTag.Length..], StringComparison.OrdinalIgnoreCase) && f.Statuses.Count > 0)
            : null;

    /// <summary>The exact statuses the filter shows; empty for <see cref="All"/>.</summary>
    public static IReadOnlyList<string> StatusesShown(CrewSettings s) =>
        Status(s) == All ? [] : Custom(s)?.Statuses ?? [Status(s)];

    /// <summary>"Line: Status, Status" per line → filters (blank lines and lines without statuses are skipped).</summary>
    public static List<StatusFilter> ParseCustom(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(':', 2))
            .Where(p => p.Length == 2 && p[0].Trim().Length > 0)
            .Select(p => new StatusFilter(p[0].Trim(), p[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .Where(f => f.Statuses.Count > 0)
            .DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Filters back to text, one per line.</summary>
    public static string FormatCustom(IEnumerable<StatusFilter> filters) =>
        string.Join("\r", filters.Select(f => $"{f.Name}: {string.Join(", ", f.Statuses)}"));

    /// <summary>The "Unassigned" view ("Assigned to me" wins if both are set).</summary>
    public static bool Unassigned(CrewSettings s) => s.BoardUnassigned && !s.BoardMineOnly;

    /// <summary>True when the board can't come from the poller's snapshot (the team's issues in the in-progress status).</summary>
    public static bool NeedsSearch(CrewSettings s) =>
        s.BoardMineOnly || Unassigned(s) || StatusesShown(s) is not { Count: > 0 } shown
        || !shown.All(x => s.InProgressStatuses.Contains(x, StringComparer.OrdinalIgnoreCase));

    /// <summary>The statuses to offer, once each, in workflow order (to do → in progress → review → … → done).</summary>
    public static IReadOnlyList<JiraStatus> Ordered(IEnumerable<JiraStatus> statuses) =>
        statuses.DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => Issues.Workflow.Stage(x.Name, x.Category)).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static string Jql(CrewSettings s)
    {
        var who = s.BoardMineOnly ? "assignee = currentUser()"
            : Unassigned(s) ? "assignee is EMPTY"
            : s.BoardMember is { } m ? $"assignee = {Quote(m)}"
            : $"assignee in ({List(Shown(s).Select(t => t.AccountId))})";
        var status = StatusesShown(s) switch
        {
            { Count: 0 } => "",
            { Count: 1 } one => $" AND status = {Quote(one[0])}",
            var many => $" AND status in ({List(many)})",
        };
        return $"project in ({List(s.ProjectKeys)}) AND {who}{status} ORDER BY updated DESC";
    }

    /// <summary>The members the board shows: one member, the chosen group (if it still has anyone), or the whole team.</summary>
    public static IReadOnlyList<TeamMember> Shown(CrewSettings s)
    {
        if (s.BoardMember is { } id && s.Team.FirstOrDefault(m => m.AccountId == id) is { } one) return [one];
        if (s.BoardGroup is { } g && TeamGroups.Members(s.Team, g) is { Count: > 0 } group) return group;
        return s.Team;
    }

    /// <summary>
    /// Drops search results that no longer match the filters. Jira's search index lags a moment behind a change, so
    /// an issue just moved to Done (or just assigned) can still come back for "In Review" (or "Unassigned"), with its
    /// new status and assignee already in its fields.
    /// </summary>
    public static IReadOnlyList<JiraIssue> StillMatching(IReadOnlyList<JiraIssue> issues, CrewSettings s)
    {
        var statuses = StatusesShown(s);
        var unassigned = !s.BoardMineOnly && Unassigned(s);
        return issues.Where(i =>
            (statuses.Count == 0 || statuses.Contains(i.Status, StringComparer.OrdinalIgnoreCase))
            && (!unassigned || i.Assignee is null)).ToList();
    }

    /// <summary>The longest an edit made in Crew is shown over Jira's copy (Jira's copy catches up within seconds).</summary>
    public static readonly TimeSpan EditShownFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Edits made in Crew (key → the fields changed, the issue's update time when it was edited, when), shown over the
    /// board's copies at once: a copy from Jira older than the edit (a poll or search that ran before Jira's index had
    /// it) takes the edit; a newer one has it already, or a later change, and shows as Jira has it.
    /// </summary>
    public static IReadOnlyList<JiraIssue> WithEdits(IReadOnlyList<JiraIssue> issues, IReadOnlyDictionary<string, BoardEdit> edits, DateTimeOffset now) =>
        edits.Count == 0 ? issues : issues.Select(i =>
            edits.TryGetValue(i.Key, out var e) && i.Updated <= e.Before && now - e.At < EditShownFor ? e.Patch.ApplyTo(i) : i).ToList();

    /// <summary>Keeps issues of the chosen type (all when none is chosen).</summary>
    /// <summary>The issues without those of a retired type ("Disable": old issues parked under an old workflow).</summary>
    public static IReadOnlyList<JiraIssue> Live(IReadOnlyList<JiraIssue> issues) =>
        issues.Any(i => JiraClient.Retired(i.Type)) ? issues.Where(i => !JiraClient.Retired(i.Type)).ToList() : issues;

    public static IReadOnlyList<JiraIssue> ByType(IReadOnlyList<JiraIssue> issues, string? type) =>
        string.IsNullOrEmpty(type) ? issues : issues.Where(i => string.Equals(i.Type, type, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// The board search: keeps issues where every word of <paramref name="query"/> is in the key, summary, type,
    /// status, priority or assignee (any case). An empty query keeps everything.
    /// </summary>
    public static IReadOnlyList<JiraIssue> BySearch(IReadOnlyList<JiraIssue> issues, string? query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return issues;
        return issues.Where(i =>
        {
            var text = $"{i.Key} {i.Summary} {i.Type} {i.Status} {i.Priority} {i.Assignee?.DisplayName}";
            return words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        }).ToList();
    }

    /// <summary>The types to offer: those present, plus the chosen one so it stays selectable.</summary>
    public static IReadOnlyList<string> Types(IEnumerable<JiraIssue> issues, string? chosen) =>
        issues.Select(i => i.Type).OfType<string>()
            .Append(chosen).OfType<string>().Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    private static string List(IEnumerable<string> values) => string.Join(",", values.Select(Quote));

    private static string Quote(string v) => "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}

/// <summary>An edit made in Crew, held over the board's copies: what changed, the copy's update time then, and when.</summary>
public sealed record BoardEdit(IssuePatch Patch, DateTimeOffset Before, DateTimeOffset At);
