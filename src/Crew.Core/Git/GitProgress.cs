using System.Globalization;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// Where a pull is, for the Git tab's Pull block (it fills like GitHub Desktop's): git's own step and percent
/// ("Receiving objects 45%") and how far along the whole pull is, from 0 to 1.
/// </summary>
public sealed partial record GitProgress(string Text, double Fraction)
{
    [GeneratedRegex(@"^(?:remote:\s*)?(?<step>[A-Za-z][A-Za-z ]*?):\s+(?<pct>\d{1,3})%")]
    private static partial Regex ProgressLine();

    /// <summary>A progress line's step and percent ("Receiving objects", 45), or null for any other line.</summary>
    public static (string Step, int Percent)? Parse(string line)
    {
        var m = ProgressLine().Match(line.Trim());
        return m.Success ? (m.Groups["step"].Value.Trim(), Math.Min(100, int.Parse(m.Groups["pct"].Value, CultureInfo.InvariantCulture))) : null;
    }

    /// <summary>
    /// A fetch's progress line as the pull's progress: the remote counting and compressing fill the first fifth,
    /// receiving (or unpacking) objects most of it, resolving deltas the rest up to 90%; updating the branch fills the
    /// end. Null for a line that isn't one of those steps.
    /// </summary>
    public static GitProgress? OfFetch(string line)
    {
        if (Parse(line) is not { } p) return null;
        (double From, double To)? span = p.Step switch
        {
            "Enumerating objects" or "Counting objects" => (0.0, 0.1),
            "Compressing objects" => (0.1, 0.2),
            "Receiving objects" or "Unpacking objects" => (0.2, 0.8),
            "Resolving deltas" => (0.8, 0.9),
            _ => null,
        };
        return span is { } s ? new GitProgress($"{p.Step} {p.Percent}%", s.From + (s.To - s.From) * p.Percent / 100.0) : null;
    }

    /// <summary>A failed command's stderr without its progress lines: the error is what's left.</summary>
    public static string WithoutProgress(string stderr) =>
        string.Join("\n", stderr.Split('\r', '\n').Where(l => l.Trim().Length > 0 && Parse(l) is null)).Trim();
}
