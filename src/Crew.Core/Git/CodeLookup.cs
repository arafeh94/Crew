using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>A definition found in the repo: the file, the line (1-based) and the line's text.</summary>
public sealed record CodeHit(string Path, int Line, string Text);

/// <summary>
/// Ctrl+click in the diff: where a name is defined, read from the repo at the commit the clicked side shows (the
/// branch's head on the right, where it left the base on the left). Read-only: <c>git grep</c>, <c>git show</c> and
/// <c>git merge-base</c> on commits, never the working tree.
/// </summary>
public sealed partial class CodeLookup(IGitRunner git)
{
    /// <summary>Files read for a definition are cut here (Monaco shows them whole).</summary>
    public const int MaxFileChars = 2_000_000;

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex NameRx();

    /// <summary>A name worth looking up: an identifier (it goes into a git grep pattern).</summary>
    public static bool IsName(string name) => name.Length is > 0 and <= 128 && NameRx().IsMatch(name);

    /// <summary>The git grep pattern (extended regex) for a line that defines <paramref name="name"/>: def, class, function…</summary>
    public static string Pattern(string name) =>
        @"^[[:space:]]*(export[[:space:]]+)?(default[[:space:]]+)?(async[[:space:]]+)?(def|class|function|interface|enum|struct|record|type)[[:space:]]+"
        + name + "([^A-Za-z0-9_]|$)";

    /// <summary>The commit a side shows: the branch's head (right), or where it left the base (left).</summary>
    public async Task<string> CommitAsync(DiffRange range, bool left, CancellationToken ct) =>
        (await git.RunAsync(range.RepoPath, left ? ["merge-base", range.Base, range.Ref] : ["rev-parse", range.Ref], ct)).Trim();

    /// <summary>Where <paramref name="name"/> is defined at <paramref name="commit"/>, best first (see <see cref="Rank"/>).</summary>
    public async Task<IReadOnlyList<CodeHit>> FindAsync(string repoPath, string commit, string name, string sourcePath, string sourceText, CancellationToken ct)
    {
        if (!IsName(name)) return [];
        string output;
        try { output = await git.RunAsync(repoPath, ["grep", "-n", "-I", "-E", "--max-count=5", Pattern(name), commit], ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; } // no match: git grep exits 1
        return Rank(Parse(output, commit), name, sourcePath, sourceText);
    }

    /// <summary>A file's text at a commit.</summary>
    public async Task<string> ShowAsync(string repoPath, string commit, string path, CancellationToken ct)
    {
        var text = await git.RunAsync(repoPath, ["show", $"{commit}:{path}"], ct);
        return text.Length > MaxFileChars ? text[..MaxFileChars] : text;
    }

    /// <summary>Every file at a commit (paths with /).</summary>
    public async Task<IReadOnlyList<string>> FilesAsync(string repoPath, string commit, CancellationToken ct) =>
        (await git.RunAsync(repoPath, ["ls-tree", "-r", "--name-only", commit], ct))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>git grep's lines on a commit ("commit:path:line:text") as hits.</summary>
    public static IReadOnlyList<CodeHit> Parse(string grepOutput, string commit)
    {
        var hits = new List<CodeHit>();
        foreach (var raw in grepOutput.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith(commit + ":", StringComparison.Ordinal)) line = line[(commit.Length + 1)..];
            var a = line.IndexOf(':');
            if (a <= 0) continue;
            var b = line.IndexOf(':', a + 1);
            if (b < 0 || !int.TryParse(line.AsSpan(a + 1, b - a - 1), out var n)) continue;
            hits.Add(new CodeHit(line[..a], n, line[(b + 1)..]));
        }
        return hits;
    }

    [GeneratedRegex(@"^[ \t]*from[ \t]+(\.*[\w.]*)[ \t]+import[ \t]+(\([^)]*\)|[^#\n]*)", RegexOptions.Multiline)]
    private static partial Regex FromImportRx();

    /// <summary>
    /// The definitions, best first: in the module the file imports the name from (<c>from app.core.tenant import
    /// TenantGuard</c>, relative imports too), then in the file's own folder, then the shortest path.
    /// </summary>
    public static IReadOnlyList<CodeHit> Rank(IReadOnlyList<CodeHit> hits, string name, string sourcePath, string sourceText)
    {
        var modules = ImportedFrom(name, sourcePath, sourceText);
        var folder = sourcePath.Contains('/') ? sourcePath[..sourcePath.LastIndexOf('/')] : "";
        return hits
            .OrderByDescending(h => modules.Any(m => h.Path == m + ".py" || h.Path == m + "/__init__.py" || h.Path.EndsWith("/" + m + ".py", StringComparison.Ordinal)))
            .ThenByDescending(h => h.Path == sourcePath)
            .ThenByDescending(h => (h.Path.Contains('/') ? h.Path[..h.Path.LastIndexOf('/')] : "") == folder)
            .ThenBy(h => h.Path.Length)
            .ThenBy(h => h.Line)
            .ToList();
    }

    /// <summary>The module paths (a/b/c, no extension) the source imports <paramref name="name"/> from.</summary>
    public static IReadOnlyList<string> ImportedFrom(string name, string sourcePath, string sourceText)
    {
        var list = new List<string>();
        foreach (Match m in FromImportRx().Matches(sourceText))
        {
            var names = m.Groups[2].Value.Trim('(', ')', ' ', '\t', '\r', '\n');
            var imported = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } p ? p : [""]);
            if (!imported.Any(p => p[0] == name || p.Length == 3 && p[1] == "as" && p[2] == name)) continue;
            var module = m.Groups[1].Value;
            var dots = module.TakeWhile(c => c == '.').Count();
            var rest = module[dots..].Replace('.', '/');
            if (dots == 0) { list.Add(rest); continue; }
            // Relative: one dot is the file's own package, each more goes up one folder.
            var parts = sourcePath.Split('/').SkipLast(1).ToList();
            for (var i = 1; i < dots && parts.Count > 0; i++) parts.RemoveAt(parts.Count - 1);
            if (rest.Length > 0) parts.Add(rest);
            list.Add(string.Join('/', parts));
        }
        return list;
    }
}
