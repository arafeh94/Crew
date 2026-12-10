using System.Text.RegularExpressions;
using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// The Home search box: finds issues of every status, type and person in the user's projects, whatever the board's
/// filters. What Crew already holds answers at once (<see cref="BoardFilter.BySearch"/>); this is the Jira search that
/// finds the rest. As there, every word must match: the title, the key, or a status, type, priority or person's name.
/// </summary>
public static partial class BoardSearch
{
    /// <summary>The most issues one search shows.</summary>
    public const int Max = 100;

    /// <summary>What a word can name besides words of the title: Jira's own lists, and the team (account id, name).</summary>
    public sealed record Names(IReadOnlyList<string> Statuses, IReadOnlyList<string> Types, IReadOnlyList<string> Priorities,
        IReadOnlyList<(string Id, string Name)> People);

    /// <summary>Words Jira doesn't index: asking for one finds nothing, so they're left out when there are others.</summary>
    private static readonly HashSet<string> Unindexed = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "but", "by", "for", "if", "in", "into", "is", "it", "no", "not", "of",
        "on", "or", "such", "that", "the", "their", "then", "there", "these", "they", "this", "to", "was", "will", "with",
    };

    [GeneratedRegex(@"[^\p{L}\p{N}_]+")]
    private static partial Regex Between();

    /// <summary>The Jira search for the box's text; null when it holds nothing to search for.</summary>
    public static string? Jql(string? text, IReadOnlyList<string> projects, Names names)
    {
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(w => w.Any(char.IsLetterOrDigit)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (words.Where(w => !Unindexed.Contains(w)).ToList() is { Count: > 0 } indexed) words = indexed;
        if (words.Count == 0 || projects.Count == 0) return null;
        return $"project in ({List(projects)}) AND {string.Join(" AND ", words.Select(w => Word(w, projects, names)))} ORDER BY updated DESC";
    }

    private static string Word(string word, IReadOnlyList<string> projects, Names names)
    {
        var any = new List<string>();
        // The word itself finds its other forms ("actions" → "action"); with * it finds longer words while it's typed.
        var title = Between().Split(word).Where(p => p.Length > 0)
            .Select(p => $"(summary ~ {Quote(p)} OR summary ~ {Quote(p + "*")})").ToList();
        any.Add(title.Count == 1 ? title[0] : $"({string.Join(" AND ", title)})");
        if (BoardPins.IsKey(word)) any.Add($"key = {Quote(word.ToUpperInvariant())}");
        else if (word.Length <= 9 && word.All(char.IsAsciiDigit)) any.Add($"key in ({List(projects.Select(p => $"{p}-{word}"))})");
        In("status", names.Statuses.Where(Has));
        In("issuetype", names.Types.Where(Has));
        In("priority", names.Priorities.Where(Has));
        In("assignee", names.People.Where(p => Has(p.Name)).Select(p => p.Id));
        return $"({string.Join(" OR ", any)})";

        bool Has(string name) => name.Contains(word, StringComparison.CurrentCultureIgnoreCase);
        void In(string field, IEnumerable<string> values)
        {
            if (values.Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } list) any.Add($"{field} in ({List(list)})");
        }
    }

    /// <summary>Jira's answer with the issues Crew already held that match, each once (Jira's copy first), retired types left out.</summary>
    public static IReadOnlyList<JiraIssue> Merge(IEnumerable<JiraIssue> jira, IEnumerable<JiraIssue> held) =>
        BoardFilter.Live(jira.Concat(held).DistinctBy(i => i.Key, StringComparer.OrdinalIgnoreCase).ToList());

    private static string List(IEnumerable<string> values) => string.Join(",", values.Select(Quote));

    private static string Quote(string v) => "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
