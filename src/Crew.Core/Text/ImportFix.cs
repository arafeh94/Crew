using System.Text.RegularExpressions;

namespace Crew.Core.Text;

/// <summary>
/// An import Alt+Enter offers for a name used in a file but defined in another: <see cref="Line"/> (1-based) gets
/// <see cref="Text"/>, inserted before it, or in its place when <see cref="Replace"/> (a name added to an import that's
/// there already).
/// </summary>
public sealed record ImportEdit(string Label, int Line, string Text, bool Replace);

/// <summary>
/// "Add import" for Python and JavaScript/TypeScript: the statement that brings a name in from the file that defines
/// it, written the way the file writes its own imports, and where it goes (after the file's last top-level import).
/// </summary>
public static partial class ImportFix
{
    private static readonly string[] Script = [".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx", ".mts", ".cts"];

    /// <summary>Whether imports are offered for files with this path's language.</summary>
    public static bool Handles(string path) => IsPython(path) || IsScript(path);

    /// <summary>
    /// The import of <paramref name="name"/>, defined in <paramref name="definedIn"/> on a line reading
    /// <paramref name="definitionLine"/>, into <paramref name="sourcePath"/> whose text is <paramref name="sourceText"/>.
    /// Null when it's already imported or defined there, or for another language.
    /// </summary>
    public static ImportEdit? For(string name, string definedIn, string definitionLine, string sourcePath, string sourceText)
    {
        if (definedIn == sourcePath || !Handles(sourcePath)) return null;
        var lines = sourceText.Replace("\r\n", "\n").Split('\n');
        if (IsPython(sourcePath) && IsPython(definedIn)) return Python(name, definedIn, sourcePath, lines);
        if (IsScript(sourcePath) && IsScript(definedIn)) return JavaScript(name, definedIn, definitionLine, sourcePath, lines);
        return null;
    }

    // ---------------------------------------------------------------------------------------------- Python

    private static ImportEdit? Python(string name, string definedIn, string sourcePath, string[] lines)
    {
        if (PyStatements(lines).Any(l => PyImportsName(l, name))) return null;
        var module = PyModule(definedIn, sourcePath, lines);
        if (module.Length == 0) return null;
        // `from module import a, b` already there (on one line): the name joins it.
        for (var i = 0; i < lines.Length; i++)
        {
            var m = PyFromRx().Match(lines[i]);
            if (!m.Success || m.Groups["module"].Value != module) continue;
            var names = m.Groups["names"].Value.TrimEnd();
            if (names.Contains('(') || names.EndsWith('\\') || names.Contains('*')) break; // a block or a star: a line of its own
            var joined = $"{lines[i].TrimEnd()}, {name}";
            return new ImportEdit($"Import {name} from {module}", i + 1, joined, true);
        }
        var statement = $"from {module} import {name}";
        return new ImportEdit(statement, PyInsertLine(lines), statement, false);
    }

    /// <summary>The file's lines with each parenthesised import block joined into one (<c>from x import (a, b)</c>).</summary>
    private static IEnumerable<string> PyStatements(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (PyFromRx().IsMatch(line) && line.Contains('(') && !line.Contains(')'))
                while (i + 1 < lines.Length && !line.Contains(')')) line += " " + lines[++i].Trim();
            yield return line;
        }
    }

    /// <summary>Whether this statement already brings the name in (<c>from x import name</c>, <c>import x as name</c>).</summary>
    private static bool PyImportsName(string line, string name)
    {
        var m = PyFromRx().Match(line);
        if (m.Success) return m.Groups["names"].Value.Split(',', '(', ')').Select(n => n.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Any(p => p.Length > 0 && p[^1] == name);
        var i = PyImportRx().Match(line);
        return i.Success && i.Groups["names"].Value.Split(',').Select(n => n.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Any(p => p.Length > 0 && (p[^1] == name || p[0].Split('.')[0] == name));
    }

    /// <summary>
    /// The module path of a .py file as this file's imports write them: app/core/tenant.py is app.core.tenant, and
    /// under a folder the imports leave out (backend/app/... when the file imports app.*) without that folder.
    /// </summary>
    public static string PyModule(string definedIn, string sourcePath, IEnumerable<string> sourceLines)
    {
        var path = definedIn[..^3]; // .py
        if (path.EndsWith("/__init__", StringComparison.Ordinal)) path = path[..^"/__init__".Length];
        var parts = path.Split('/').ToList();
        // The folder the file's own absolute imports start below: the part of its path before their first package.
        var mine = sourcePath.Split('/');
        var roots = sourceLines.Select(l => PyFromRx().Match(l) is { Success: true } m ? m.Groups["module"].Value : PyImportRx().Match(l) is { Success: true } i ? i.Groups["names"].Value.Split(',')[0].Trim() : "")
            .Where(mod => mod.Length > 0 && !mod.StartsWith('.')).Select(mod => mod.Split('.')[0]);
        foreach (var root in roots)
        {
            var at = Array.IndexOf(mine, root);
            if (at <= 0) continue;
            var prefix = mine[..at];
            if (parts.Count > prefix.Length && parts.Take(prefix.Length).SequenceEqual(prefix)) parts = parts.Skip(prefix.Length).ToList();
            break;
        }
        return string.Join('.', parts);
    }

    /// <summary>After the last top-level import of the file's head (a docstring, comments and __future__ come first).</summary>
    private static int PyInsertLine(string[] lines)
    {
        var after = 0; // lines before the insert
        var i = 0;
        var inDoc = false;
        string? quote = null;
        for (; i < lines.Length; i++)
        {
            var t = lines[i].Trim();
            if (inDoc) { if (t.Contains(quote!)) { inDoc = false; if (after == 0 || after == i) after = i + 1; } continue; }
            if (t.Length == 0 || t.StartsWith('#')) continue;
            if (i == FirstCode(lines) && (t.StartsWith("\"\"\"") || t.StartsWith("'''")))
            {
                quote = t[..3];
                if (t.Length >= 6 && t.EndsWith(quote)) after = i + 1; else inDoc = true;
                continue;
            }
            if (PyFromRx().IsMatch(lines[i]) || PyImportRx().IsMatch(lines[i]))
            {
                // A parenthesised import ends at its ")".
                var end = i;
                if (lines[i].Contains('(') && !lines[i].Contains(')'))
                    while (end + 1 < lines.Length && !lines[end].Contains(')')) end++;
                after = end + 1;
                i = end;
                continue;
            }
            if (lines[i].Length > 0 && !char.IsWhiteSpace(lines[i][0]) && (t.StartsWith("try:") || t.StartsWith("if TYPE_CHECKING"))) continue;
            if (char.IsWhiteSpace(lines[i][0])) continue; // inside a try: of imports
            break;
        }
        return after + 1;
    }

    private static int FirstCode(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i].Trim();
            if (t.Length > 0 && !t.StartsWith('#')) return i;
        }
        return -1;
    }

    [GeneratedRegex(@"^from[ \t]+(?<module>\.*[\w.]*)[ \t]+import[ \t]+(?<names>.*)$")]
    private static partial Regex PyFromRx();

    [GeneratedRegex(@"^import[ \t]+(?<names>[\w., \t]+)$")]
    private static partial Regex PyImportRx();

    private static bool IsPython(string path) => path.EndsWith(".py", StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------------------------------------- JavaScript / TypeScript

    private static ImportEdit? JavaScript(string name, string definedIn, string definitionLine, string sourcePath, string[] lines)
    {
        var text = string.Join('\n', lines);
        if (Regex.IsMatch(text, $@"\bimport\b[^;]*?\b{Regex.Escape(name)}\b[^;]*?\bfrom\b") || Regex.IsMatch(text, $@"\b(const|let|var)\s+\{{?[^=]*\b{Regex.Escape(name)}\b[^=]*\}}?\s*=\s*require\(")) return null;
        var from = Relative(sourcePath, definedIn);
        var style = lines.FirstOrDefault(l => JsFromRx().IsMatch(l));
        var q = style is not null && style.Contains('"') && !style.Contains('\'') ? '"' : '\'';
        var semi = style is null || style.TrimEnd().EndsWith(';') ? ";" : "";
        var isDefault = Regex.IsMatch(definitionLine, @"\bexport\s+default\b");
        var statement = isDefault ? $"import {name} from {q}{from}{q}{semi}" : $"import {{ {name} }} from {q}{from}{q}{semi}";
        return new ImportEdit(statement, JsInsertLine(lines), statement, false);
    }

    /// <summary>The import path from one file to another: ./x, ../a/x, without the extension (or /index).</summary>
    public static string Relative(string sourcePath, string definedIn)
    {
        var target = definedIn;
        var dot = target.LastIndexOf('.');
        if (dot > target.LastIndexOf('/')) target = target[..dot];
        if (target.EndsWith("/index", StringComparison.Ordinal)) target = target[..^"/index".Length];
        var from = sourcePath.Split('/').SkipLast(1).ToList();
        var to = target.Split('/').ToList();
        var same = 0;
        while (same < from.Count && same < to.Count - 1 && from[same] == to[same]) same++;
        var up = from.Count - same;
        var rest = string.Join('/', to.Skip(same));
        return (up == 0 ? "./" : string.Concat(Enumerable.Repeat("../", up))) + rest;
    }

    private static int JsInsertLine(string[] lines)
    {
        var after = 0;
        var inImport = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i].Trim();
            if (inImport)
            {
                if (JsFromRx().IsMatch(lines[i]) || t.EndsWith(';')) { inImport = false; after = i + 1; }
                continue;
            }
            if (t.Length == 0 || t.StartsWith("//") || t.StartsWith("/*") || t.StartsWith('*')) continue;
            if (Regex.IsMatch(t, @"^['""]use (strict|client|server)['""];?$")) { if (after == 0) after = i + 1; continue; }
            if (t.StartsWith("import ") || t.StartsWith("import{") || t == "import")
            {
                if (JsFromRx().IsMatch(lines[i]) || Regex.IsMatch(t, @"^import\s+['""]") || t.EndsWith(';')) after = i + 1;
                else inImport = true;
                continue;
            }
            break;
        }
        return after + 1;
    }

    [GeneratedRegex(@"\bfrom\s+['""][^'""]+['""]\s*;?\s*$")]
    private static partial Regex JsFromRx();

    private static bool IsScript(string path) => Script.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));
}
