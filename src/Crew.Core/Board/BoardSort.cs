using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// The board's sort order (the Sort picker after the filters). Each sort breaks ties by the last update, newest first.
/// </summary>
public static class BoardSort
{
    /// <summary>Last update, newest first: the default.</summary>
    public const string Updated = "updated";
    /// <summary>Highest priority first.</summary>
    public const string Priority = "priority";
    /// <summary>Workflow order: To Do, In Progress, Review, QA, Done.</summary>
    public const string Status = "status";
    /// <summary>Longest in its status first: what is stuck shows on top.</summary>
    public const string InStatus = "instatus";
    /// <summary>Newest issue first (highest key number).</summary>
    public const string Newest = "newest";

    /// <summary>The choices, in the picker's order: tag and label.</summary>
    public static readonly IReadOnlyList<(string Tag, string Label)> All =
    [
        (Updated, "Updated"),
        (Priority, "Priority"),
        (Status, "Status"),
        (InStatus, "Time in status"),
        (Newest, "Newest"),
    ];

    /// <summary>The saved sort, or the default when none (or an unknown one) is saved.</summary>
    public static string Of(string? saved) =>
        All.Any(a => a.Tag == saved) ? saved! : Updated;

    public static IEnumerable<JiraIssue> Apply(IEnumerable<JiraIssue> issues, string? sort) => Of(sort) switch
    {
        Priority => issues.OrderBy(i => PriorityRank(i.Priority)).ThenByDescending(i => i.Updated),
        Status => issues.OrderBy(i => Issues.Workflow.Stage(i.Status, i.StatusCategory)).ThenBy(i => i.Status, StringComparer.OrdinalIgnoreCase).ThenByDescending(i => i.Updated),
        InStatus => issues.OrderBy(i => i.StatusCategoryChanged ?? i.Updated).ThenByDescending(i => i.Updated),
        Newest => issues.OrderByDescending(i => KeyNumber(i.Key)).ThenByDescending(i => i.Updated),
        _ => issues.OrderByDescending(i => i.Updated),
    };

    /// <summary>Jira's usual priorities, most urgent first; unknown names in the middle, none last.</summary>
    public static int PriorityRank(string? priority) => priority?.Trim().ToLowerInvariant() switch
    {
        "blocker" or "highest" or "critical" => 0,
        "high" or "major" => 1,
        "medium" => 2,
        "low" or "minor" => 3,
        "lowest" or "trivial" => 4,
        null or "" => 6,
        _ => 2,
    };

    private static int KeyNumber(string key) =>
        key.LastIndexOf('-') is var dash and >= 0 && int.TryParse(key.AsSpan(dash + 1), out var n) ? n : 0;
}
