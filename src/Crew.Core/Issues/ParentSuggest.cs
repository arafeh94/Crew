using System.Text.RegularExpressions;
using Crew.Core.Jira;

namespace Crew.Core.Issues;

/// <summary>
/// Which issue is most likely the parent of a task, from its title (and description): the open issues ranked by how
/// alike their titles are. Alike = the words they share (a word matches one with the same first letters, so
/// "export" finds "exports" and "exporting") plus how many three-letter pieces the two texts share, so a typo or a
/// joined word still counts. Small words (the, and, to…) don't count. Epics and stories rank a little higher: they
/// are usually what a task belongs to.
/// </summary>
public static partial class ParentSuggest
{
    /// <summary>Below this a title isn't alike enough to suggest.</summary>
    public const double Threshold = 0.22;

    private static readonly HashSet<string> Small = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "and", "or", "of", "to", "in", "on", "for", "with", "at", "by", "from", "is", "be", "it", "as",
        "this", "that", "into", "when", "not", "no", "add", "fix", "make", "new", "update", "use", "can", "should",
    };

    /// <summary>The candidates with a score from 0 to 1, best first; <paramref name="self"/> (the issue itself) left out.</summary>
    public static IReadOnlyList<(JiraIssue Issue, double Score)> Rank(string text, IEnumerable<JiraIssue> candidates, string? self = null)
    {
        var words = Words(text);
        if (words.Count == 0) return [];
        var grams = Grams(string.Join(' ', words));
        return candidates
            .Where(c => self is null || !c.Key.Equals(self, StringComparison.OrdinalIgnoreCase))
            .Select(c => (Issue: c, Score: Score(words, grams, c)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Issue.Updated)
            .ToList();
    }

    /// <summary>The most alike issue, or null when none is alike enough.</summary>
    public static JiraIssue? Best(string text, IEnumerable<JiraIssue> candidates, string? self = null) =>
        Rank(text, candidates, self) is [var top, ..] && top.Score >= Threshold ? top.Issue : null;

    private static double Score(List<string> words, HashSet<string> grams, JiraIssue c)
    {
        var theirs = Words(c.Summary);
        if (theirs.Count == 0) return 0;
        // Words: each of ours that one of theirs matches (same word, or the same first 5 letters), over both lengths.
        var shared = words.Count(w => theirs.Any(t => Alike(w, t)));
        var wordScore = 2.0 * shared / (words.Count + theirs.Count);
        // Letters: Dice on three-letter pieces.
        var g = Grams(string.Join(' ', theirs));
        var gramScore = grams.Count + g.Count == 0 ? 0 : 2.0 * grams.Count(g.Contains) / (grams.Count + g.Count);
        var score = 0.65 * wordScore + 0.35 * gramScore;
        if (shared == 0 && gramScore < 0.3) return 0; // a few common letters alone aren't a match
        var level = c.Type?.ToLowerInvariant() switch { "epic" => 0.06, "story" => 0.03, _ => 0 };
        return Math.Min(1, score + (score > 0 ? level : 0));
    }

    private static bool Alike(string a, string b) =>
        a == b || (a.Length >= 5 && b.Length >= 5 && string.CompareOrdinal(a, 0, b, 0, 5) == 0);

    /// <summary>Lower-case words of two letters or more, small words left out, a trailing plural "s" dropped.</summary>
    public static List<string> Words(string text) =>
        Word().Matches(text.ToLowerInvariant())
            .Select(m => m.Value)
            .Where(w => w.Length >= 2 && !Small.Contains(w))
            .Select(w => w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss") ? w[..^1] : w)
            .Distinct()
            .ToList();

    private static HashSet<string> Grams(string s)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var padded = " " + s + " ";
        for (var i = 0; i + 3 <= padded.Length; i++) set.Add(padded.Substring(i, 3));
        return set;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
