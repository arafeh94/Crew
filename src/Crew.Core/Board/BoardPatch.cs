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
