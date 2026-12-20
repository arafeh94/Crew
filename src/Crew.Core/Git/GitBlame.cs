using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// A commit a blamed line comes from: who made it and when, its title, the file's name in it, and the commit before
/// with the file's name there (to show what it changed; null for the first commit).
/// </summary>
public sealed record BlameCommit(string Hash, string Author, DateTimeOffset When, string Summary, string Path, string? Previous, string? PreviousPath);

/// <summary>Each line's commit (by hash; null: not committed yet), line 1 first, and the commits by hash.</summary>
public sealed record Blame(IReadOnlyList<string?> Lines, IReadOnlyDictionary<string, BlameCommit> Commits)
{
    public static readonly Blame None = new([], new Dictionary<string, BlameCommit>());
}

/// <summary>
/// git blame for the editor's F10 (PyCharm's Annotate with Git Blame): who last changed each line of a file, read from
/// <c>git blame --porcelain</c> (a commit's details come once, with its first line).
/// </summary>
public static partial class GitBlame
{
    /// <summary>The hash git gives lines not committed yet.</summary>
    public const string NotCommitted = "0000000000000000000000000000000000000000";

    public static IReadOnlyList<string> Args(string path) => ["blame", "--porcelain", "--", path];

    [GeneratedRegex(@"^(?<sha>[0-9a-f]{40}) \d+ (?<line>\d+)(?: \d+)?$")]
    private static partial Regex HeaderRx();

    public static Blame Parse(string porcelain)
    {
        var lines = new List<string?>();
        var fields = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        string? sha = null;
        var at = 0;
        foreach (var raw in porcelain.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith('\t'))
            {
                if (sha is null || at < 1) continue;
                while (lines.Count < at) lines.Add(null);
                lines[at - 1] = sha == NotCommitted ? null : sha;
                continue;
            }
            var head = HeaderRx().Match(line);
            if (head.Success)
            {
                sha = head.Groups["sha"].Value;
                at = int.Parse(head.Groups["line"].Value);
                if (!fields.ContainsKey(sha)) fields[sha] = new Dictionary<string, string>(StringComparer.Ordinal);
                continue;
            }
            if (sha is null) continue;
            var space = line.IndexOf(' ');
            var (key, value) = space < 0 ? (line, "") : (line[..space], line[(space + 1)..]);
            fields[sha].TryAdd(key, value);
        }
        var commits = new Dictionary<string, BlameCommit>(StringComparer.Ordinal);
        foreach (var (hash, f) in fields)
        {
            if (hash == NotCommitted) continue;
            var when = long.TryParse(f.GetValueOrDefault("author-time"), out var t) ? DateTimeOffset.FromUnixTimeSeconds(t) : default;
            string? previous = null, previousPath = null;
            if (f.GetValueOrDefault("previous") is { Length: > 41 } p) (previous, previousPath) = (p[..40], p[41..]);
            commits[hash] = new BlameCommit(hash, f.GetValueOrDefault("author", ""), when, f.GetValueOrDefault("summary", ""), f.GetValueOrDefault("filename", ""), previous, previousPath);
        }
        return new Blame(lines, commits);
    }
}
