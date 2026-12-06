using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// One issue changed from Crew (moved, assigned, renamed…): the board is patched with that issue alone, read from Jira
/// with the board's own query narrowed to its key, instead of polling every issue again.
/// </summary>
public static class BoardPatch
{
    /// <summary>The board's query (or a board search's), narrowed to one issue: it comes back only if it still belongs.</summary>
    public static string OneIssue(string jql, string key)
    {
        var order = jql.IndexOf(" ORDER BY ", StringComparison.OrdinalIgnoreCase);
        var where = order < 0 ? jql : jql[..order];
        return $"({where}) AND key = \"{key.Trim().ToUpperInvariant().Replace("\"", "")}\"";
    }

    /// <summary>
    /// A move made in Crew, applied to a board without asking Jira: Crew knows the new status from the move. The issue
    /// takes it (and "0m in status"); on the in-progress board (<paramref name="inProgress"/> given) it leaves when the
    /// status isn't one of those. Ask is true only when the issue moved onto that board and Crew has no copy of it.
    /// </summary>
    public static (IReadOnlyList<JiraIssue> Board, bool Ask) Moved(IReadOnlyList<JiraIssue> board, string key, Transition move,
        DateTimeOffset at, IReadOnlyCollection<string>? inProgress = null)
    {
        var stays = inProgress is null || inProgress.Contains(move.ToStatus, StringComparer.OrdinalIgnoreCase);
        var list = board.ToList();
        var i = list.FindIndex(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return (board, stays && inProgress is not null);
        if (stays) list[i] = list[i] with { Status = move.ToStatus, StatusCategory = move.ToCategory ?? list[i].StatusCategory, StatusCategoryChanged = at };
        else list.RemoveAt(i);
        return (list, false);
    }

    /// <summary>
    /// The board with the issue's fresh copy in its place, added at the end when it is new, or taken off when Jira no
    /// longer returns it for the board's query (null). The other issues stay as they are, in their order.
    /// </summary>
    public static IReadOnlyList<JiraIssue> With(IReadOnlyList<JiraIssue> board, string key, JiraIssue? fresh)
    {
        var list = board.ToList();
        var at = list.FindIndex(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (fresh is null) { if (at >= 0) list.RemoveAt(at); }
        else if (at >= 0) list[at] = fresh;
        else list.Add(fresh);
        return list;
    }
}
