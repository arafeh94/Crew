using System.Text;

namespace Crew.Core.Git;

/// <summary>
/// A file of the repo's folder, as the Git tab's Files lists it: its path from the top ("/"-separated) and its git
/// status letter, as the changed-file rows show them: M changed, A new (added or not tracked yet), D deleted from the
/// folder (git still has it), R renamed, C in conflict; "" unchanged.
/// </summary>
public sealed record RepoFile(string Path, string Status);

/// <summary>The Git tab's Files: what the folder holds (from git) and a file's text to show, read only.</summary>
public static class RepoFiles
{
    /// <summary>The largest file Files shows; a bigger one gets a note instead.</summary>
    public const long MaxShown = 2 * 1024 * 1024;

    /// <summary>How far a file is looked into for a zero byte, the mark of a binary file (as git does).</summary>
    private const int BinaryProbe = 8000;

    /// <summary>
    /// The files from <c>git ls-files -z --cached --others --exclude-standard</c> (tracked, and new ones not ignored), each
    /// once, with its letter from <c>git status --porcelain=v1 -z --untracked-files=all</c>.
    /// </summary>
    public static IReadOnlyList<RepoFile> Parse(string listed, string status)
    {
        var letters = Letters(status);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<RepoFile>();
        foreach (var path in listed.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            if (seen.Add(path)) files.Add(new RepoFile(path, letters.GetValueOrDefault(path, "")));
        return files;
    }

    /// <summary>Each changed path's letter, from porcelain v1 with -z: "XY path", a rename's old path as the next entry.</summary>
    private static Dictionary<string, string> Letters(string status)
    {
        var letters = new Dictionary<string, string>(StringComparer.Ordinal);
        var entries = status.Split('\0');
        for (var i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.Length < 4) continue;
            var (x, y, path) = (e[0], e[1], e[3..]);
            if (x is 'R' or 'C') i++; // the old path follows: not a file of its own
            letters[path] = Letter(x, y);
        }
        return letters;
    }

    private static string Letter(char x, char y)
    {
        if (x == '?' && y == '?') return "A"; // not tracked yet: new, as far as the folder goes
        if (x == 'U' || y == 'U' || (x == y && x is 'A' or 'D')) return "C"; // unmerged
        if (x == 'D' || y == 'D') return "D"; // gone from the folder
        if (x == 'A') return "A"; // new, edited since or not
        if (x is 'R' or 'C') return "R"; // renamed (or copied), edited since or not
        return "M"; // M, T (type changed)
    }

    /// <summary>
    /// A file's text to show (null with a note when it can't be): a missing file, one over <see cref="MaxShown"/>, or a
    /// binary one (a zero byte near its start) gets a note. Text is read as UTF-8 unless it starts with another BOM.
    /// </summary>
    public static (string? Text, string? Note) ReadForView(string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists) return (null, "This file isn't in the folder now: git still has it, as it was last committed.");
        if (info.Length > MaxShown) return (null, $"Too big to show here ({info.Length / (1024.0 * 1024.0):0.#} MB). Open it in your editor.");
        var bytes = File.ReadAllBytes(fullPath);
        if (Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, BinaryProbe)) >= 0) return (null, "A binary file: not shown here.");
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return (reader.ReadToEnd(), null);
    }
}
