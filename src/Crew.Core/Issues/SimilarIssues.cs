using System.Text.RegularExpressions;
using Crew.Core.Jira;

namespace Crew.Core.Issues;

/// <summary>An existing issue that looks like the one being written, with its score and the words that matched.</summary>
public record SimilarIssue(JiraIssue Issue, double Score, IReadOnlySet<string> Matched, bool Open);

/// <summary>
/// Existing issues that look like a note being typed in New issue, so a duplicate is caught before it's created.
/// Words are compared lower-case, with small words and words under 3 letters dropped; a word matches one with the
/// same first five letters too ("report" finds "reports"). Score = the note's words found in the title, +2 when the
/// note names the issue's key, +0.5 when all of them appear in the title in the note's order. Open issues (to do, in
/// progress) come first, then done ones; each group by score, then by the latest update.
/// </summary>
public static partial class SimilarIssues
{
    /// <summary>At or above this, Step 2 warns "Looks similar to …".</summary>
    public const double WarnAt = 2;

    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "from", "into", "that", "this", "when", "not", "are", "was", "were", "has", "have",
        "but", "all", "any", "can", "should", "will", "its", "our", "your", "their", "them", "then", "than", "also",
        "add", "make", "new", "use", "get", "set", "via", "per", "out", "off", "too", "very",
    };

    /// <summary>The top <paramref name="max"/> issues that share a word (or the key) with <paramref name="text"/>.</summary>
    public static IReadOnlyList<SimilarIssue> Find(string text, IEnumerable<JiraIssue> issues, int max = 5)
    {
        var words = Words(text);
        var keys = KeyWords().Matches(text).Select(m => m.Value.ToUpperInvariant()).ToHashSet();
        if (words.Count == 0 && keys.Count == 0) return [];
        return issues
            .GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .Select(i => Score(i, words, keys))
            .Where(s => s.Score > 0)
            .OrderByDescending(s => s.Open)
            .ThenByDescending(s => s.Score)
            .ThenByDescending(s => s.Issue.Updated)
            .Take(max)
            .ToList();
    }

    /// <summary>Done, closed or Won't Do: anything in Jira's done category (or named so, in an old snapshot).</summary>
    public static bool IsOpen(JiraIssue i) =>
        i.StatusCategory is { } c ? c != "done" : !Regex.IsMatch(i.Status, @"\b(done|closed|resolved|won'?t do|cancel+ed)\b", RegexOptions.IgnoreCase);

    private static SimilarIssue Score(JiraIssue issue, List<string> words, HashSet<string> keys)
    {
        var title = Words(issue.Summary);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        var positions = new List<int>();
        foreach (var w in words)
        {
            var at = title.FindIndex(t => Alike(w, t));
            if (at < 0) continue;
            matched.Add(title[at]);
            positions.Add(at);
        }
        double score = positions.Count;
        if (keys.Contains(issue.Key.ToUpperInvariant())) score += 2;
        if (words.Count > 1 && positions.Count == words.Count && positions.Zip(positions.Skip(1)).All(p => p.First < p.Second)) score += 0.5;
        return new SimilarIssue(issue, score, matched, IsOpen(issue));
    }

    private static bool Alike(string a, string b) =>
        a == b || (a.Length >= 5 && b.Length >= 5 && string.CompareOrdinal(a, 0, b, 0, 5) == 0);

    /// <summary>The words that count: lower-case, 3 letters or more, small words left out, each once.</summary>
    public static List<string> Words(string text) =>
        Word().Matches(text.ToLowerInvariant()).Select(m => m.Value)
            .Where(w => w.Length >= 3 && !Stop.Contains(w))
            .Distinct()
            .ToList();

    /// <summary>The words of <paramref name="text"/> (in order) that matched, for bolding: true for a matched one.</summary>
    public static IEnumerable<(string Text, bool Bold)> Spans(string text, IReadOnlySet<string> matched)
    {
        var last = 0;
        foreach (Match m in Word().Matches(text))
        {
            if (!matched.Contains(m.Value.ToLowerInvariant())) continue;
            if (m.Index > last) yield return (text[last..m.Index], false);
            yield return (m.Value, true);
            last = m.Index + m.Length;
        }
        if (last < text.Length) yield return (text[last..], false);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\b[A-Za-z][A-Za-z0-9]+-\d+\b")]
    private static partial Regex KeyWords();
}
