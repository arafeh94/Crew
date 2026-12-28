using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>A definition found in the repo: the file, the line (1-based) and the line's text.</summary>
public sealed record CodeHit(string Path, int Line, string Text);

/// <summary>
/// Ctrl+click in a diff: where a name is defined, or (on the definition itself) where it is used, read from the repo at
/// the commit the clicked side shows; an empty commit is the folder's files as they are (a change not committed yet).
/// Read-only: <c>git grep</c>, <c>git show</c> and <c>git merge-base</c>.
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
    /// <param name="receiver">What the name is called on (<see cref="Receiver"/>): null for a name on its own.</param>
    public async Task<IReadOnlyList<CodeHit>> FindAsync(string repoPath, string commit, string name, string sourcePath, string sourceText, CancellationToken ct, string? receiver = null)
    {
        if (!IsName(name)) return [];
        return Rank(await GrepAsync(repoPath, commit, ["-n", "-E", "--max-count=5", "-e", Pattern(name)], [], ct), name, sourcePath, sourceText, receiver);
    }

    private async Task<IReadOnlyList<CodeHit>> GrepAsync(string repoPath, string commit, string[] options, IEnumerable<string> paths, CancellationToken ct)
    {
        string[] at = commit.Length > 0 ? [commit] : [];
        try { return Parse(await git.RunAsync(repoPath, ["grep", "-I", .. options, .. at, "--", .. paths], ct), commit); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; } // no match: git grep exits 1
    }

    /// <summary>Files' texts at a commit, by path, in one command (a file that's missing, empty or binary is left out).</summary>
    public async Task<IReadOnlyDictionary<string, string>> TextsAsync(string repoPath, string commit, IReadOnlyCollection<string> paths, CancellationToken ct)
    {
        if (paths.Count == 0) return new Dictionary<string, string>();
        string[] fresh = commit.Length == 0 ? ["--untracked"] : []; // the folder as it is: files not added to git yet too
        var lines = await GrepAsync(repoPath, commit, ["-n", .. fresh, "-e", ""], paths.Select(p => ":(literal)" + p), ct);
        return lines.GroupBy(l => l.Path).ToDictionary(g => g.Key, g =>
        {
            var text = string.Join('\n', g.Select(l => l.Text));
            return text.Length > MaxFileChars ? text[..MaxFileChars] : text;
        });
    }

    /// <summary>Usages shown at most, and the files they're in.</summary>
    public const int MaxUsages = 200, MaxUsageFiles = 40;

    /// <summary>
    /// Where <paramref name="name"/>, defined in <paramref name="sourcePath"/>, is used, in files of the same language.
    /// A method (<paramref name="owner"/>: its class) often shares its name with others' (list_all, create): then only
    /// files that name this class count, without the calls on something that reads as another file's class.
    /// </summary>
    public async Task<IReadOnlyList<CodeHit>> UsagesAsync(string repoPath, string commit, string name, string sourcePath, string owner, CancellationToken ct)
    {
        if (!IsName(name)) return [];
        var same = SameLanguage(sourcePath);
        var uses = GrepAsync(repoPath, commit, ["-n", "-w", "-F", "-e", name], same, ct);
        var defs = GrepAsync(repoPath, commit, ["-n", "-E", "-e", Pattern(name)], same, ct);
        var names = IsName(owner) ? GrepAsync(repoPath, commit, ["-n", "-w", "-F", "--max-count=1", "-e", owner], same, ct) : Task.FromResult<IReadOnlyList<CodeHit>>([]);
        await Task.WhenAll(uses, defs, names);

        var defined = defs.Result.Select(d => (d.Path, d.Line)).ToHashSet();
        var hits = uses.Result.Where(h => !defined.Contains((h.Path, h.Line)) && h.Text.TrimStart() is var t && !t.StartsWith('#') && !t.StartsWith("//", StringComparison.Ordinal)).ToList();
        // An import line says little when the file then uses the name.
        var used = hits.Where(h => !IsImport(h.Text)).Select(h => h.Path).ToHashSet();
        hits.RemoveAll(h => IsImport(h.Text) && used.Contains(h.Path));

        if (IsName(owner))
        {
            var rx = new Regex($@"\.\s*{name}\b");
            hits = hits.Where(h => rx.IsMatch(h.Text)).ToList();
            var others = defs.Result.Select(d => d.Path).Where(p => p != sourcePath).Distinct().ToList();
            if (others.Count > 0)
            {
                var naming = names.Result.Select(h => h.Path).Append(sourcePath).ToHashSet();
                hits = hits.Where(h =>
                {
                    var on = Receiver(h.Text[..rx.Match(h.Text).Index] + ".") ?? "";
                    if (on == owner) return true;
                    if (on.Length > 0 && char.IsUpper(on[0])) return false; // another class
                    return naming.Contains(h.Path) && (Fits(on, sourcePath) || Alike(on, owner) || !others.Any(o => Fits(on, o)));
                }).ToList();
            }
        }

        var folder = Folder(sourcePath);
        return hits.OrderByDescending(h => h.Path == sourcePath).ThenByDescending(h => Folder(h.Path) == folder).ThenBy(h => h.Path, StringComparer.Ordinal).ThenBy(h => h.Line)
            .GroupBy(h => h.Path).Take(MaxUsageFiles).SelectMany(g => g).Take(MaxUsages).ToList();
    }

    private static bool IsImport(string line) => line.TrimStart() is var t && (t.StartsWith("from ", StringComparison.Ordinal) || t.StartsWith("import ", StringComparison.Ordinal));

    private static string Folder(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";

    private static readonly string[] Script = [".js", ".jsx", ".ts", ".tsx", ".mjs", ".cjs", ".vue"];

    /// <summary>The git paths of the files in a file's language.</summary>
    private static IReadOnlyList<string> SameLanguage(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return Script.Contains(ext) ? Script.Select(e => "*" + e).ToList() : ext.Length > 1 ? ["*" + ext] : [];
    }

    /// <summary>
    /// What a name is called on, from the line's text before it: "FederationService" in <c>FederationService(db).list_all</c>,
    /// "repository" in <c>self.repository.list_all</c>; null when there is no dot, "" when it can't be told.
    /// </summary>
    public static string? Receiver(string before)
    {
        var s = before.TrimEnd();
        if (!s.EndsWith('.')) return null;
        s = s[..^1].TrimEnd('?', ' ', '\t');
        while (s.Length > 0 && s[^1] is ')' or ']') // a call's or an index's brackets
        {
            var (depth, i) = (0, s.Length - 1);
            for (; i >= 0; i--)
            {
                if (s[i] is ')' or ']') depth++;
                else if (s[i] is '(' or '[' && --depth == 0) break;
            }
            if (i < 0) return "";
            s = s[..i].TrimEnd();
        }
        var start = s.Length;
        while (start > 0 && (char.IsLetterOrDigit(s[start - 1]) || s[start - 1] == '_')) start--;
        return s[start..];
    }

    /// <summary>A receiver that reads as what a file holds: "repository" and repository.py, "FederationService" and service.py.</summary>
    private static bool Fits(string receiver, string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        return Alike(receiver, stem is "__init__" or "index" ? Path.GetFileName(Folder(path)) : stem);
    }

    private static bool Alike(string a, string b)
    {
        static string Plain(string x) => x.Replace("_", "").ToLowerInvariant().TrimEnd('s');
        var (x, y) = (Plain(a), Plain(b));
        return x.Length > 2 && y.Length > 2 && (x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal));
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
    /// TenantGuard</c>, relative imports too), then in the file's own folder, then the shortest path. A method called on
    /// something: first where that something is imported from, then the file that reads as it, then any module imported.
    /// </summary>
    public static IReadOnlyList<CodeHit> Rank(IReadOnlyList<CodeHit> hits, string name, string sourcePath, string sourceText, string? receiver = null)
    {
        static bool In(CodeHit h, IReadOnlyList<string> modules) =>
            modules.Any(m => h.Path == m + ".py" || h.Path == m + "/__init__.py" || h.Path.EndsWith("/" + m + ".py", StringComparison.Ordinal));
        var modules = ImportedFrom(name, sourcePath, sourceText);
        var on = receiver is { Length: > 0 } ? receiver : null;
        IReadOnlyList<string> home = on is null ? [] : ImportedFrom(on, sourcePath, sourceText) is var m ? [.. m, .. m.Select(x => $"{x}/{on}")] : [];
        IReadOnlyList<string> any = receiver is null ? [] : Imports(sourcePath, sourceText).Select(i => i.Module).ToList();
        var folder = Folder(sourcePath);
        return hits
            .OrderByDescending(h => In(h, home))
            .ThenByDescending(h => on is not null && Fits(on, h.Path))
            .ThenByDescending(h => In(h, modules))
            .ThenByDescending(h => In(h, any))
            .ThenByDescending(h => h.Path == sourcePath)
            .ThenByDescending(h => Folder(h.Path) == folder)
            .ThenBy(h => h.Path.Length)
            .ThenBy(h => h.Line)
            .ToList();
    }

    /// <summary>The module paths (a/b/c, no extension) the source imports <paramref name="name"/> from.</summary>
    public static IReadOnlyList<string> ImportedFrom(string name, string sourcePath, string sourceText) =>
        Imports(sourcePath, sourceText).Where(i => i.Names.Any(p => p[0] == name || p.Length == 3 && p[1] == "as" && p[2] == name)).Select(i => i.Module).ToList();

    /// <summary>The source's <c>from … import …</c> lines: the module's path, and each name in words ("X as Y").</summary>
    private static List<(string Module, List<string[]> Names)> Imports(string sourcePath, string sourceText)
    {
        var list = new List<(string, List<string[]>)>();
        foreach (Match m in FromImportRx().Matches(sourceText))
        {
            var names = m.Groups[2].Value.Trim('(', ')', ' ', '\t', '\r', '\n');
            var imported = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } p ? p : [""]).ToList();
            var module = m.Groups[1].Value;
            var dots = module.TakeWhile(c => c == '.').Count();
            var rest = module[dots..].Replace('.', '/');
            if (dots == 0) { list.Add((rest, imported)); continue; }
            // Relative: one dot is the file's own package, each more goes up one folder.
            var parts = sourcePath.Split('/').SkipLast(1).ToList();
            for (var i = 1; i < dots && parts.Count > 0; i++) parts.RemoveAt(parts.Count - 1);
            if (rest.Length > 0) parts.Add(rest);
            list.Add((string.Join('/', parts), imported));
        }
        return list;
    }
}
