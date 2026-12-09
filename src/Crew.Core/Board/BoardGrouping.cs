using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>
/// How the board groups its issues (the Group by picker beside the filters): one card per user (the default), per
/// status, per epic, or a single card with everything.
/// </summary>
public static class BoardGrouping
{
    /// <summary>One card per team member: the board as it always was.</summary>
    public const string Users = "users";
    /// <summary>One card per status, in workflow order (to do, in progress, done).</summary>
    public const string Status = "status";
    /// <summary>One card per epic, then "No epic".</summary>
    public const string Epic = "epic";
    /// <summary>One card with every issue.</summary>
    public const string None = "none";

    /// <summary>The choices, in the picker's order: tag and label.</summary>
    public static readonly IReadOnlyList<(string Tag, string Label)> All =
    [
        (Users, "By user"),
        (Status, "By status"),
        (Epic, "By epic"),
        (None, "No grouping"),
    ];

    /// <summary>The title of the card for issues without an epic.</summary>
    public const string NoEpic = "No epic";

    /// <summary>A known tag as given, else <see cref="Users"/>.</summary>
    public static string Of(string? saved) => All.Any(a => a.Tag == saved) ? saved! : Users;

    /// <summary>The grouping the reset button goes back to (Settings → Jira → Board).</summary>
    public static string Default(CrewSettings s) => Of(s.BoardGroupByDefault);

    /// <summary>The board's grouping now: the one picked on the board, else the default from Settings.</summary>
    public static string Current(CrewSettings s) => s.BoardGroupBy is { } g ? Of(g) : Default(s);

    /// <summary>One card's issues: its key (an epic key, or "" for the rest) and title.</summary>
    public sealed record Group(string Key, string Title, IReadOnlyList<JiraIssue> Issues);

    /// <summary>
    /// The issues by epic: one group per epic, by title, then <see cref="NoEpic"/> last. Issues keep their order.
    /// </summary>
    public static IReadOnlyList<Group> ByEpic(IEnumerable<JiraIssue> issues)
    {
        var groups = issues.GroupBy(i => i.EpicKey ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(g => new Group(g.Key, g.Key.Length == 0 ? NoEpic : Title(g.First()), g.ToList()))
            .ToList();
        return groups.Where(g => g.Key.Length > 0).OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Concat(groups.Where(g => g.Key.Length == 0))
            .ToList();
    }

    /// <summary>
    /// The issues by status: one group per status (its key and title the status name), to do first, then in progress,
    /// then done (a status of unknown category with in progress), by name within each. Issues keep their order.
    /// </summary>
    public static IReadOnlyList<Group> ByStatus(IEnumerable<JiraIssue> issues) =>
        issues.GroupBy(i => i.Status.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => (Rank: Rank(g.First().StatusCategory), Group: new Group(g.Key, g.Key, g.ToList())))
            .OrderBy(g => g.Rank)
            .ThenBy(g => g.Group.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.Group)
            .ToList();

    private static int Rank(string? category) => category?.ToLowerInvariant() switch
    {
        "new" => 0,
        "done" => 2,
        _ => 1,
    };

    /// <summary>An epic card's title: its summary and key ("Login revamp · PROJ-12"), the key alone without a summary.</summary>
    private static string Title(JiraIssue i) =>
        string.IsNullOrWhiteSpace(i.EpicSummary) ? i.EpicKey! : $"{i.EpicSummary.Trim()} · {i.EpicKey}";
}
