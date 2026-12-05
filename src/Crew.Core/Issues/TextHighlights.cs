using System.Text.RegularExpressions;

namespace Crew.Core.Issues;

/// <summary>
/// The parts of a description worth seeing at a glance, coloured on the issue page: upper-case phrases ("UPDATE FROM
/// AHMAD."), requirement and warning words ("do not", "must", "missing"), and issue keys. Plain rules, no AI.
/// </summary>
public static partial class TextHighlights
{
    public enum Kind { Caps, Warn, Key }

    public sealed record Span(int Start, int Length, Kind Kind);

    /// <summary>The highlights in <paramref name="text"/>, in order, never overlapping.</summary>
    public static IReadOnlyList<Span> Find(string text)
    {
        var found = new List<Span>();
        if (string.IsNullOrEmpty(text)) return found;
        void Add(Regex rx, Kind kind)
        {
            foreach (Match m in rx.Matches(text))
                if (!found.Any(f => m.Index < f.Start + f.Length && f.Start < m.Index + m.Length))
                    found.Add(new Span(m.Index, m.Length, kind));
        }
        Add(Caps(), Kind.Caps);
        Add(IssueKey(), Kind.Key);
        Add(Warn(), Kind.Warn);
        return found.OrderBy(f => f.Start).ToList();
    }

    /// <summary>Two or more upper-case words (letters only, at least 5 letters in all): "UPDATE FROM AHMAD".</summary>
    [GeneratedRegex(@"\b[A-Z]{2,}(?:[ \t]+[A-Z]{2,})+\b(?<=[A-Z]{3})")]
    private static partial Regex Caps();

    [GeneratedRegex(@"\b[A-Z][A-Z0-9]+-\d+\b")]
    private static partial Regex IssueKey();

    [GeneratedRegex(@"\b(?:do not|don't|does not|must not|should not|shouldn't|cannot|can't|must|never|at least|required|requires|mandatory|missing|blocked|blocker|blocking|urgent|asap|deadline|breaking)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Warn();
}
