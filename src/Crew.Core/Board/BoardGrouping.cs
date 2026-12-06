using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>
/// How the board groups its issues (the Group by picker beside the filters): one card per user (the default), per
/// epic, or a single card with everything.
/// </summary>
public static class BoardGrouping
{
    /// <summary>One card per team member: the board as it always was.</summary>
    public const string Users = "users";
    /// <summary>One card per epic, then "No epic".</summary>
    public const string Epic = "epic";
    /// <summary>One card with every issue.</summary>
    public const string None = "none";

    /// <summary>The choices, in the picker's order: tag and label.</summary>
    public static readonly IReadOnlyList<(string Tag, string Label)> All =
    [
        (Users, "By user"),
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

    /// <summary>An epic card's title: its summary and key ("Login revamp · PROJ-12"), the key alone without a summary.</summary>
    private static string Title(JiraIssue i) =>
        string.IsNullOrWhiteSpace(i.EpicSummary) ? i.EpicKey! : $"{i.EpicSummary.Trim()} · {i.EpicKey}";
}
