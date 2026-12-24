using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// Ctrl+click on a value: a setting or a constant (<c>Settings.TENANT_BASE_DOMAIN</c>, <c>settings.debug</c>,
/// <c>MAX_ROWS</c>) has no def or class line, so it's looked for where its class or its module sets it.
/// </summary>
public sealed partial class CodeLookup
{
    /// <summary>
    /// Where a value is set. On something (<paramref name="receiver"/>): in that class or the ones it extends, in the class
    /// the object is made from, or at the top of that module. On its own: at the top of the module it's imported from
    /// (Python), or any file's top-level const (JavaScript). Null when it can't be told: never a guess by name alone.
    /// </summary>
    public async Task<CodeHit?> ValueAsync(string repoPath, string commit, string name, string sourcePath, string sourceText, string? receiver, CancellationToken ct)
    {
        if (!IsName(name)) return null;
        if (!sourcePath.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
        {
            if (receiver is not null || !Script.Contains(Path.GetExtension(sourcePath).ToLowerInvariant())) return null;
            var hits = await GrepAsync(repoPath, commit, ["-n", "-E", "-e", @"^(export[[:space:]]+)?(const|let|var)[[:space:]]+" + name + "([^A-Za-z0-9_$]|$)"], SameLanguage(sourcePath), ct);
            return Rank(hits, name, sourcePath, sourceText).FirstOrDefault();
        }
        if (receiver is null) return await TopAsync(repoPath, commit, ImportedFrom(name, sourcePath, sourceText), name, ct);
        if (!IsName(receiver) || receiver is "self" or "cls") return null; // the page finds this file's own

        // A module: from app import config; config.NAME.
        var on = ImportedFrom(receiver, sourcePath, sourceText);
        if (await TopAsync(repoPath, commit, [.. on.Select(m => m.Length > 0 ? $"{m}/{receiver}" : receiver), .. ModulesAs(receiver, sourceText)], name, ct) is { } inModule) return inModule;

        // An object made at the top of the module it comes from: settings = Settings().
        var type = receiver;
        if (await TopAsync(repoPath, commit, on, receiver, ct) is { } made && MadeRx().Match(made.Text) is { Success: true } m) (type, sourcePath) = (m.Groups[1].Value, made.Path);

        for (var hop = 0; hop < 4 && IsName(type); hop++)
        {
            var hit = (await FindAsync(repoPath, commit, type, sourcePath, sourceText, ct)).FirstOrDefault(h => h.Text.TrimStart().StartsWith("class ", StringComparison.Ordinal));
            if (hit is null || !(await TextsAsync(repoPath, commit, [hit.Path], ct)).TryGetValue(hit.Path, out var text)) return null;
            var lines = text.Split('\n');
            if (Member(lines, hit.Line, name) is > 0 and var line) return new CodeHit(hit.Path, line, lines[line - 1].TrimEnd('\r'));
            if (BaseRx().Match(hit.Text) is not { Success: true } b) return null;
            (type, sourcePath, sourceText) = (b.Groups[1].Value, hit.Path, text);
        }
        return null;
    }

    [GeneratedRegex(@"=\s*(?:[A-Za-z_]\w*\.)*([A-Z]\w*)\(")]
    private static partial Regex MadeRx();

    [GeneratedRegex(@"^\s*class\s+\w+\s*\(\s*(?:\w+\.)*(\w+)")]
    private static partial Regex BaseRx();

    [GeneratedRegex(@"^[ \t]*import[ \t]+([\w.]+)(?:[ \t]+as[ \t]+(\w+))?", RegexOptions.Multiline)]
    private static partial Regex ImportRx();

    /// <summary>The modules a plain import names so: <c>import app.config as config</c>, <c>import settings</c>.</summary>
    private static IEnumerable<string> ModulesAs(string name, string sourceText) =>
        ImportRx().Matches(sourceText).Where(m => (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[1].Value) == name).Select(m => m.Groups[1].Value.Replace('.', '/'));

    /// <summary>A name set at the top level of one of these modules.</summary>
    private async Task<CodeHit?> TopAsync(string repoPath, string commit, IReadOnlyList<string> modules, string name, CancellationToken ct)
    {
        if (modules.Count == 0) return null;
        var files = modules.Where(m => m.Length > 0).SelectMany(m => new[] { m + ".py", m + "/__init__.py" }).Distinct().ToList();
        // A module's path may start below the repo's top (a backend folder): its end is enough.
        var paths = files.Select(f => ":(glob)**/" + f).ToList();
        var hits = await GrepAsync(repoPath, commit, ["-n", "-E", "-e", "^" + name + @"[[:space:]]*(:[^=]+)?=([^=]|$)"], paths, ct);
        return hits.OrderBy(h => h.Path.Length).ThenBy(h => h.Line).FirstOrDefault();
    }

    /// <summary>The line in the class on <paramref name="classLine"/> (1-based) that sets or declares a name; 0 when none does.</summary>
    public static int Member(IReadOnlyList<string> lines, int classLine, string name)
    {
        static int Indent(string s) => s.Length - s.TrimStart().Length;
        if (classLine < 1 || classLine > lines.Count) return 0;
        var outer = Indent(lines[classLine - 1]);
        var (inner, inSelf) = (-1, 0);
        var own = new Regex($@"^\s*{name}\s*(:[^=]+)?(=(?!=)|$)|^\s*{name}\s*:\s*\S");
        var set = new Regex($@"^\s*self\.{name}\s*(:[^=]+)?=(?!=)");
        for (var i = classLine; i < lines.Count; i++)
        {
            var s = lines[i].TrimEnd('\r');
            if (s.Trim().Length == 0 || s.TrimStart().StartsWith('#')) continue;
            var at = Indent(s);
            if (at <= outer)
            {
                if (s.TrimStart()[0] is ')' or ']' or '}') continue; // the class line's own brackets
                break;
            }
            if (inner < 0) inner = at;
            if (at == inner && own.IsMatch(s)) return i + 1;
            if (inSelf == 0 && set.IsMatch(s)) inSelf = i + 1;
        }
        return inSelf;
    }
}
