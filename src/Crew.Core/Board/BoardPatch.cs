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

    /// <summary>A query narrowed to some issues: those that still belong come back.</summary>
    public static string Keys(string jql, IEnumerable<string> keys)
    {
        var order = jql.IndexOf(" ORDER BY ", StringComparison.OrdinalIgnoreCase);
        var where = order < 0 ? jql : jql[..order];
        return $"({where}) AND key in ({string.Join(",", keys.Select(k => "\"" + k.Trim().ToUpperInvariant().Replace("\"", "") + "\""))})";
    }

    /// <summary>
    /// The board after asking Jira again about <paramref name="asked"/>: each one Jira returned takes its place (or
    /// joins at the end), each one it didn't return leaves. Every other issue stays as it is, in its order.
    /// </summary>
    public static IReadOnlyList<JiraIssue> WithMany(IReadOnlyList<JiraIssue> board, IEnumerable<string> asked, IReadOnlyList<JiraIssue> fresh)
    {
        var result = board;
        foreach (var key in asked.Distinct(StringComparer.OrdinalIgnoreCase))
            result = With(result, key, fresh.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)));
        return result;
    }

    /// <summary>Whether an issue belongs on the in-progress board: assigned to someone on the team, in an in-progress status.</summary>
    public static bool OnInProgressBoard(JiraIssue i, IReadOnlyCollection<string> teamIds, IReadOnlyCollection<string> inProgress) =>
        i.Assignee is { } a && teamIds.Contains(a.AccountId) && inProgress.Contains(i.Status, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The in-progress board after a poll, from the changed issues the poll read anyway (full copies): each joins,
    /// takes its place or leaves by the board's own rule. No search of the board.
    /// </summary>
    public static IReadOnlyList<JiraIssue> WithChanged(IReadOnlyList<JiraIssue> board, IEnumerable<JiraIssue> changed,
        IReadOnlyCollection<string> teamIds, IReadOnlyCollection<string> inProgress)
    {
        var result = board;
        foreach (var i in changed) result = With(result, i.Key, OnInProgressBoard(i, teamIds, inProgress) ? i : null);
        return result;
    }

    /// <summary>
    /// An edit made in Crew applied to the in-progress board without asking Jira. Ask is true only when the issue now
    /// belongs and Crew has no copy of it (it can't be drawn from the patch alone).
    /// </summary>
    public static (IReadOnlyList<JiraIssue> Board, bool Ask) Apply(IReadOnlyList<JiraIssue> board, IssuePatch patch,
        IReadOnlyCollection<string> teamIds, IReadOnlyCollection<string> inProgress)
    {
        var at = board.ToList().FindIndex(i => i.Key.Equals(patch.Key, StringComparison.OrdinalIgnoreCase));
        if (at < 0)
        {
            // Not on the board: it can only have joined through a field the patch sets.
            var joins = (patch.Status is { } st && inProgress.Contains(st, StringComparer.OrdinalIgnoreCase))
                || (patch.SetsAssignee && patch.Assignee is { } a && teamIds.Contains(a.AccountId));
            return (board, joins);
        }
        var changed = patch.ApplyTo(board[at]);
        return (With(board, patch.Key, OnInProgressBoard(changed, teamIds, inProgress) ? changed : null), false);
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
