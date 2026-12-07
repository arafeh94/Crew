using System.Text.RegularExpressions;
using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// Issues pinned on the Home board (right-click a row → Pin): they show in a Pinned card at the top whatever the
/// filters (person, status, type, search), each once: a pinned issue leaves its usual card while it's pinned.
/// </summary>
public static partial class BoardPins
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*-\d+$")]
    private static partial Regex KeyPattern();

    /// <summary>Whether this is a Jira issue key (PROJ-123): only those are kept and asked about.</summary>
    public static bool IsKey(string? key) => key is not null && KeyPattern().IsMatch(key.Trim());

    /// <summary>Whether the issue is pinned.</summary>
    public static bool Has(IEnumerable<string> pins, string key) =>
        pins.Any(p => p.Trim().Equals(key.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The pins after pinning the issue (added last) or unpinning it: keys upper-cased, each once, junk dropped.</summary>
    public static List<string> Toggle(IEnumerable<string> pins, string key)
    {
        var list = pins.Where(IsKey).Select(p => p.Trim().ToUpperInvariant()).Distinct().ToList();
        var k = key.Trim().ToUpperInvariant();
        if (!list.Remove(k) && IsKey(k)) list.Add(k);
        return list;
    }

    /// <summary>
    /// The pinned issues, in pin order, and the board without them. A pinned issue comes from the board's own copy
    /// when it's on it (edits made here included), else from <paramref name="held"/> (read for the pins); a pin with
    /// neither isn't shown yet.
    /// </summary>
    public static (IReadOnlyList<JiraIssue> Pinned, IReadOnlyList<JiraIssue> Others) Split(
        IReadOnlyList<JiraIssue> board, IReadOnlyList<string> pins, IReadOnlyDictionary<string, JiraIssue> held)
    {
        if (pins.Count == 0) return ([], board);
        var onBoard = new Dictionary<string, JiraIssue>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in board) onBoard.TryAdd(i.Key, i);
        var pinned = new List<JiraIssue>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in pins)
        {
            var key = p.Trim();
            if ((onBoard.TryGetValue(key, out var i) || held.TryGetValue(key, out i)) && keys.Add(i.Key)) pinned.Add(i);
        }
        return keys.Count == 0 ? (pinned, board) : (pinned, board.Where(i => !keys.Contains(i.Key)).ToList());
    }

    /// <summary>The pins that are neither on the board nor read yet: the ones to ask Jira for.</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<string> pins, IReadOnlyList<JiraIssue> board, IReadOnlyDictionary<string, JiraIssue> held)
    {
        var onBoard = board.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return pins.Where(IsKey).Select(p => p.Trim().ToUpperInvariant())
            .Where(k => !onBoard.Contains(k) && !held.ContainsKey(k)).Distinct().ToList();
    }

    /// <summary>The query for some pinned issues, whatever their status or person.</summary>
    public static string Jql(IEnumerable<string> keys) =>
        $"key in ({string.Join(",", keys.Where(IsKey).Select(k => "\"" + k.Trim().ToUpperInvariant() + "\""))})";
}
