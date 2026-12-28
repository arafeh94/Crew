using System.Text.RegularExpressions;

namespace Crew.Core.Git;

public enum SymbolKind { Class, Function, Variable }

/// <summary>A class, function or variable defined in the repo: its name, kind, file, 1-based line, the line's text and where the name starts in it (1-based).</summary>
public sealed record RepoSymbol(string Name, SymbolKind Kind, string Path, int Line, string Text, int Column);

/// <summary>
/// The Files tab's search popup (Ctrl+Shift+F, double Shift) and Ctrl+Space: the repo's classes, functions and
/// variables, read from their definition lines with one <c>git grep</c> (def, class, function, interface …; a variable
/// is one at a file's top level, as PyCharm's symbols are: <c>ROUTER = …</c>, <c>export const api = …</c>, Go's and
/// Rust's const), in code files, and how well a name or
/// a file matches what's typed, ranked as PyCharm's Search Everywhere does: the whole name, its start, its words'
/// first letters (STR finds SttTokenResponse, gtu get_token_usage), then anywhere in it.
/// </summary>
public static partial class RepoSymbols
{
    /// <summary>Definitions read at most (a huge repo's rest is left out).</summary>
    public const int MaxSymbols = 50_000;

    private const string Modifiers = "export|default|async|public|private|protected|internal|static|sealed|abstract|partial|final|override|virtual|readonly|pub|pub[(][^)]*[)]|open|data|inline|unsafe|extern|extern \"[^\"]*\"|const";
    private const string Classes = "class|interface|enum|struct|record|trait|object|type|union|macro_rules!";

    /// <summary>Words that define something in Rust only (elsewhere `type` and `union` start other lines too).</summary>
    private static readonly HashSet<string> RustOnly = new(StringComparer.Ordinal) { "type", "union", "macro_rules!" };
    private const string Functions = "def|function|fn|func|fun";

    /// <summary>The code files looked in: prose (Markdown, text) has lines that start with "class" or "def" too.</summary>
    public static readonly IReadOnlyList<string> CodeFiles =
    [
        "*.py", "*.pyi", "*.js", "*.jsx", "*.ts", "*.tsx", "*.mjs", "*.cjs", "*.vue", "*.svelte", "*.cs", "*.java", "*.kt",
        "*.kts", "*.scala", "*.go", "*.rs", "*.swift", "*.dart", "*.rb", "*.php", "*.gd", "*.lua", "*.c", "*.h", "*.cpp",
        "*.hpp", "*.cc", "*.m", "*.mm",
    ];

    /// <summary>The definition lines git grep looks for (extended regular expression).</summary>
    public static string Pattern =>
        $"^[[:space:]]*(({Modifiers})[[:space:]]+)*({Classes}|{Functions})[[:space:]]+[A-Za-z_][A-Za-z0-9_]*";

    /// <summary>
    /// The variable lines git grep looks for: a declaration at the line's start (export / pub const, let, var, val,
    /// static), or a name assigned there (Python, Ruby, Lua: <c>NAME = …</c>, <c>name: Type = …</c>).
    /// </summary>
    public static IReadOnlyList<string> VariablePatterns =>
    [
        "^((export|pub|pub[(][^)]*[)])[[:space:]]+)?(const|let|var|val|static|static[[:space:]]+mut)[[:space:]]+[A-Za-z_$][A-Za-z0-9_$]*",
        "^[A-Za-z_][A-Za-z0-9_]*[[:space:]]*(:[^=]*)?=[^=>]",
    ];

    /// <summary>git grep's arguments: -z with line and column (as <see cref="RepoSearch.Parse"/> reads), new files too.</summary>
    public static IReadOnlyList<string> Args() =>
        ["grep", "-z", "-n", "--column", "-I", "--untracked", "--no-color", "-E", "-e", Pattern, .. VariablePatterns.SelectMany(p => new[] { "-e", p }), "--", .. CodeFiles];

    [GeneratedRegex(@"^(?:(?:export|pub(?:\([^)]*\))?)\s+)?(?:const|let|var|val|static(?:\s+mut)?)\s+(?<name>[A-Za-z_$][\w$]*)(?<rest>.*)$")]
    private static partial Regex DeclarationRx();

    [GeneratedRegex(@"^(?<name>[A-Za-z_]\w*)(?<rest>\s*(?::[^=]*)?=(?![=>]).*)$")]
    private static partial Regex AssignmentRx();

    /// <summary>Words a line can start with that aren't a variable's name (`else: x = 1`, `mut` in static mut).</summary>
    private static readonly HashSet<string> NotNames = new(StringComparer.Ordinal)
    {
        "if", "elif", "else", "for", "while", "try", "except", "finally", "with", "return", "lambda", "not", "and", "or",
        "in", "is", "case", "match", "default", "async", "await", "yield", "del", "global", "nonlocal", "assert", "raise",
        "pass", "import", "from", "mut", "type", "const", "let", "var", "self", "this",
    };

    [GeneratedRegex($@"^\s*(?:(?:{Modifiers})\s+)*(?<kw>{Classes}|{Functions})\s+(?<name>[A-Za-z_]\w*)(?<rest>.*)$")]
    private static partial Regex DefinitionRx();

    /// <summary>
    /// The definitions among grep's lines. What follows the name must read as code ("(", ":", "{", "&lt;", "=", extends …,
    /// or nothing): a comment's "class names are" isn't one.
    /// </summary>
    public static IReadOnlyList<RepoSymbol> Parse(IEnumerable<SearchHit> lines)
    {
        var found = new List<RepoSymbol>();
        foreach (var h in lines)
        {
            var m = DefinitionRx().Match(h.Text);
            if (!m.Success)
            {
                if (Variable(h) is { } v) found.Add(v);
                continue;
            }
            var word = m.Groups["kw"].Value;
            if (RustOnly.Contains(word) && !CodeLookup.IsRust(h.Path)) continue;
            var rest = m.Groups["rest"].Value.TrimStart();
            if (rest.Length > 0 && !"(:{<=[;".Contains(rest[0]) && !Regex.IsMatch(rest, @"^(extends|implements|where|with|of)\b")) continue;
            var kind = word is "def" or "function" or "fn" or "func" or "fun" or "macro_rules!" ? SymbolKind.Function : SymbolKind.Class;
            found.Add(new RepoSymbol(m.Groups["name"].Value, kind, h.Path, h.Line, h.Text.Trim(), m.Groups["name"].Index + 1));
        }
        return found;
    }

    /// <summary>
    /// A variable at the line's start, or null: what follows the name must be its type or value (`= …`, `: T = …`,
    /// `;`): `const int x` (C) and `var x int` (Go) aren't read, and `==`, `=>` aren't an assignment.
    /// </summary>
    private static RepoSymbol? Variable(SearchHit h)
    {
        var text = h.Text.TrimEnd();
        var m = DeclarationRx().Match(text);
        if (!m.Success) m = AssignmentRx().Match(text);
        if (!m.Success) return null;
        var name = m.Groups["name"].Value;
        var rest = m.Groups["rest"].Value.TrimStart();
        if (NotNames.Contains(name) || name.StartsWith('$')) return null;
        if (rest.Length > 0 && rest[0] is not ('=' or ':' or ';' or ',')) return null;
        if (rest.StartsWith("==", StringComparison.Ordinal) || rest.StartsWith("=>", StringComparison.Ordinal)) return null;
        return new RepoSymbol(name, SymbolKind.Variable, h.Path, h.Line, h.Text.Trim(), m.Groups["name"].Index + 1);
    }

    /// <summary>The symbols matching <paramref name="query"/>, best first (of one kind when given), at most <paramref name="max"/>.</summary>
    public static IReadOnlyList<RepoSymbol> Find(IEnumerable<RepoSymbol> all, string query, SymbolKind? kind = null, int max = 100)
    {
        query = query.Trim();
        if (query.Length == 0) return [];
        return all.Where(s => kind is null || s.Kind == kind)
            .Select(s => (s, score: Score(s.Name, query)))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.s.Name.Length)
            .ThenBy(x => x.s.Path.Length)
            .ThenBy(x => x.s.Path, StringComparer.Ordinal)
            .ThenBy(x => x.s.Line)
            .Take(max)
            .Select(x => x.s)
            .ToList();
    }

    /// <summary>
    /// A module's top-level names, for <c>module.</c> in the code editor (an imported project module): the symbols at a
    /// line's start in the first of <paramref name="files"/> the repo has, as a path from the top or, when none is, the
    /// end of one (<c>app/db.py</c> finds <c>src/app/db.py</c>; the shortest such path). In a JS or TS file only the
    /// exported ones, when it exports any. In the file's order, each name once, at most <paramref name="max"/>.
    /// </summary>
    public static IReadOnlyList<RepoSymbol> ModuleNames(IEnumerable<RepoSymbol> all, IReadOnlyList<string> files, int max = 300)
    {
        var byPath = all.GroupBy(s => s.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var wanted = files.Select(f => f.Replace('\\', '/').TrimStart('/')).Where(f => f.Length > 0).ToList();
        var path = wanted.FirstOrDefault(byPath.ContainsKey)
            ?? wanted.Select(f => byPath.Keys.Where(p => p.EndsWith("/" + f, StringComparison.Ordinal)).OrderBy(p => p.Length).FirstOrDefault())
                .FirstOrDefault(p => p is not null);
        if (path is null) return [];
        var top = byPath[path].Where(IsTopLevel).OrderBy(s => s.Line).ToList();
        if (path.EndsWith(".js") || path.EndsWith(".ts") || path.EndsWith(".jsx") || path.EndsWith(".tsx") || path.EndsWith(".mjs") || path.EndsWith(".cjs"))
        {
            var exported = top.Where(s => s.Text.StartsWith("export ", StringComparison.Ordinal)).ToList();
            if (exported.Count > 0) top = exported;
        }
        return top.DistinctBy(s => s.Name).Take(max).ToList();
    }

    /// <summary>A symbol at its line's start (not a method in a class, nor a function in a function): its name sits where the trimmed line has it.</summary>
    private static bool IsTopLevel(RepoSymbol s)
    {
        var at = Regex.Match(s.Text, $@"(?<![\w$]){Regex.Escape(s.Name)}(?![\w$])");
        return at.Success && at.Index + 1 == s.Column;
    }

    /// <summary>The files matching <paramref name="query"/> by name (or by path, when it has a /), best first.</summary>
    public static IReadOnlyList<string> Files(IEnumerable<string> paths, string query, int max = 100)
    {
        query = query.Trim().Replace('\\', '/');
        if (query.Length == 0) return [];
        int Of(string path)
        {
            if (query.Contains('/')) return path.Contains(query, StringComparison.OrdinalIgnoreCase) ? 150 : 0;
            var name = path[(path.LastIndexOf('/') + 1)..];
            var dot = name.LastIndexOf('.');
            var best = Math.Max(Score(name, query), dot > 0 ? Score(name[..dot], query) : 0);
            return best > 0 ? best : path.Contains(query, StringComparison.OrdinalIgnoreCase) ? 50 : 0;
        }
        return paths.Select(p => (p, score: Of(p)))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.p.Length)
            .ThenBy(x => x.p, StringComparer.Ordinal)
            .Take(max)
            .Select(x => x.p)
            .ToList();
    }

    /// <summary>
    /// How well a name matches what's typed (0: not at all), case aside: the whole name 400, its start 300, its words'
    /// first letters in order 200 (170 when they start after its first word), a word's start 150, anywhere 100.
    /// </summary>
    public static int Score(string name, string query)
    {
        if (query.Length == 0 || name.Length == 0) return 0;
        if (name.Equals(query, StringComparison.OrdinalIgnoreCase)) return 400;
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 300;
        var words = Words(name);
        var q = query.Replace("_", "").Replace("-", "").Replace(" ", "");
        if (q.Length > 0)
            for (var w = 0; w < words.Count; w++)
                if (Humps(words, w, 0, q, 0)) return w == 0 ? 200 : 170;
        var at = name.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return 0;
        return words.Any(w => w.Start == at) ? 150 : 100;
    }

    /// <summary>The query read as the starts of words, from word <paramref name="w"/> on (words may be skipped).</summary>
    private static bool Humps(IReadOnlyList<(int Start, string Text)> words, int w, int inWord, string q, int qi)
    {
        if (qi == q.Length) return true;
        var c = char.ToLowerInvariant(q[qi]);
        var word = words[w].Text;
        // Go on in this word…
        if (inWord > 0 && inWord < word.Length && char.ToLowerInvariant(word[inWord]) == c && Humps(words, w, inWord + 1, q, qi + 1)) return true;
        if (inWord == 0) return char.ToLowerInvariant(word[0]) == c && Humps(words, w, 1, q, qi + 1);
        // …or start a later one.
        for (var next = w + 1; next < words.Count; next++)
            if (char.ToLowerInvariant(words[next].Text[0]) == c && Humps(words, next, 1, q, qi + 1)) return true;
        return false;
    }

    /// <summary>A name's words: split at _ and -, before a capital after a small letter, and between letters and digits.</summary>
    public static IReadOnlyList<(int Start, string Text)> Words(string name)
    {
        var words = new List<(int, string)>();
        var start = -1;
        for (var i = 0; i <= name.Length; i++)
        {
            var c = i < name.Length ? name[i] : '_';
            var cut = c is '_' or '-' or '.' or ' ';
            var boundary = !cut && start >= 0 && i > start && (
                (char.IsUpper(c) && char.IsLower(name[i - 1])) ||
                (char.IsUpper(c) && i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1])) ||
                (char.IsDigit(c) != char.IsDigit(name[i - 1])));
            if ((cut || boundary) && start >= 0)
            {
                words.Add((start, name[start..i]));
                start = -1;
            }
            if (!cut && start < 0) start = i;
        }
        return words;
    }
}
