using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// A place in a file as an answer names it: `app/main.py`, `app/main.py:42`, `app/main.py:42:7`, `app/main.py#L42`,
/// `app/main.py line 42`. Ask Claude's answers turn the ones that name a file of the repo into links that open it in
/// Files at that line. Line and column are 0 when not given.
/// </summary>
public sealed partial record CodeRef(string Path, int Line, int Col)
{
    [GeneratedRegex(@"^(?<path>(?:[A-Za-z]:[\\/])?(?:[\w.\-]+[\\/])*(?:[\w\-][\w.\-]*\.[A-Za-z0-9]{1,10}|\.[\w\-][\w.\-]*))(?:(?::|#L|,? line )(?<line>\d+)(?:[:,](?<col>\d+))?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    /// <summary>The place <paramref name="text"/> names, or null when it isn't one (code, a web address, a sentence).</summary>
    public static CodeRef? Parse(string text)
    {
        text = text.Trim().Trim('`', '"', '\'');
        if (text.Length is 0 or > 260 || text.Contains("://", StringComparison.Ordinal)) return null;
        var m = Pattern().Match(text);
        if (!m.Success) return null;
        var path = m.Groups["path"].Value;
        return new CodeRef(path, Number(m.Groups["line"].Value), Number(m.Groups["col"].Value));

        static int Number(string s) => int.TryParse(s, out var n) ? n : 0;
    }

    /// <summary>
    /// The repo-relative path ("/") of the file this names in <paramref name="repo"/>: as written (relative to the
    /// repo, or a full path inside it), else beside <paramref name="near"/> (the file on screen). Null when no such file.
    /// </summary>
    public string? In(string repo, string? near, Func<string, bool> exists)
    {
        var path = Path.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        var root = repo.Replace('\\', '/').TrimEnd('/') + "/";
        if (System.IO.Path.IsPathRooted(path))
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
            path = path[root.Length..];
        }
        var tries = new List<string> { path };
        if (near is { Length: > 0 } && near.LastIndexOf('/') is var cut and > 0) tries.Add(near[..cut] + "/" + path);
        foreach (var rel in tries)
        {
            if (rel.Split('/').Contains("..")) continue;
            if (exists(System.IO.Path.Combine(repo, rel.Replace('/', System.IO.Path.DirectorySeparatorChar)))) return rel;
        }
        return null;
    }
}
