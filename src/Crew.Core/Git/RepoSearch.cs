using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>A line that matched: the file, its 1-based line and column (of the first match), and the line's text.</summary>
public sealed record SearchHit(string Path, int Line, int Column, string Text);

/// <summary>Search in files' switches (VS Code's Aa, ab and .*).</summary>
public sealed record SearchOptions(bool MatchCase = false, bool WholeWord = false, bool Regex = false);

/// <summary>What a search found: the lines (at most <see cref="RepoSearch.MaxHits"/>), whether there were more.</summary>
public sealed record SearchResult(IReadOnlyList<SearchHit> Hits, bool More);

/// <summary>
/// The Files tab's search in files: <c>git grep</c> over the folder as Files lists it (tracked files and new ones git
/// doesn't ignore, text only), optionally under one folder.
/// </summary>
public static class RepoSearch
{
    public const int MaxHits = 2000;

    /// <summary>The longest line text kept: a minified file's one long line is cut around its match.</summary>
    public const int MaxText = 400;

    /// <summary>git grep's arguments: -z output with line and column, text files, new files too.</summary>
    public static IReadOnlyList<string> Args(string query, SearchOptions o, string? folder, bool perl = true, IReadOnlyCollection<string>? exclude = null)
    {
        var args = new List<string> { "grep", "-z", "-n", "--column", "-I", "--untracked", "--no-color" };
        if (!o.MatchCase) args.Add("-i");
        if (o.WholeWord) args.Add("-w");
        args.Add(o.Regex ? (perl ? "-P" : "-E") : "-F");
        args.Add("-e");
        args.Add(query);
        var skip = (exclude ?? []).Where(e => e.Trim().Length > 0).ToList();
        if (folder is { Length: > 0 } || skip.Count > 0)
        {
            args.Add("--");
            args.Add(folder is { Length: > 0 } ? folder : ".");
            foreach (var e in skip) args.Add(":(exclude)" + e.Trim().Trim('/'));
        }
        return args;
    }

    /// <summary>"path\0line\0column\0text\n" lines into hits, at most <paramref name="max"/>.</summary>
    public static SearchResult Parse(string output, int max = MaxHits)
    {
        var hits = new List<SearchHit>();
        foreach (var line in output.Split('\n'))
        {
            if (line.Length == 0) continue;
            var parts = line.Split('\0', 4);
            if (parts.Length < 4 || !int.TryParse(parts[1], out var n) || !int.TryParse(parts[2], out var col)) continue;
            if (hits.Count == max) return new(hits, true);
            hits.Add(new SearchHit(parts[0], n, col, parts[3].TrimEnd('\r')));
        }
        return new(hits, false);
    }

    /// <summary>
    /// Where the query matches in a line, for the result's highlight: start and length of each match (none when a
    /// regular expression .NET can't read).
    /// </summary>
    public static IReadOnlyList<(int Start, int Length)> Marks(string text, string query, SearchOptions o)
    {
        if (query.Length == 0) return [];
        var pattern = o.Regex ? query : Regex.Escape(query);
        if (o.WholeWord) pattern = @"\b" + pattern + @"\b";
        try
        {
            var re = new Regex(pattern, (o.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            return re.Matches(text).Where(m => m.Length > 0).Select(m => (m.Index, m.Length)).Take(50).ToList();
        }
        catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException) { return []; }
    }

    /// <summary>A line as a result shows it: trimmed, and cut around its first match when it's long.</summary>
    public static (string Text, int Shift) Excerpt(string text, int firstMatch)
    {
        var start = 0;
        while (start < text.Length && start < firstMatch && char.IsWhiteSpace(text[start])) start++;
        if (text.Length - start > MaxText && firstMatch - start > 60) start = Math.Max(start, firstMatch - 40);
        var end = Math.Min(text.Length, start + MaxText);
        return (text[start..end].TrimEnd(), start);
    }
}
