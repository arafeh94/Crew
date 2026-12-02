using System.Text.RegularExpressions;

namespace Crew.App.Services;

/// <summary>
/// Code colouring for the diff view, in PyCharm's dark theme colours (Darcula, new UI): keywords orange, strings
/// green, numbers teal, comments grey, function names blue, built-in types lilac, self/this purple, decorators
/// olive, constants purple, JSX tags gold. Line by line, carrying an open docstring, template string or block
/// comment on to the next line.
/// </summary>
public static partial class Syntax
{
    public const string Keyword = "#CF8E6D", Str = "#6AAB73", Number = "#2AACB8", Comment = "#7A7E85",
        Function = "#56A8F5", Builtin = "#8888C6", Self = "#94558D", Decorator = "#B3AE60", Constant = "#C77DBB",
        Tag = "#D5B778", Plain = "#BCBEC4";

    public enum Lang { None, Python, CLike, Json, Css, Sql, Shell, Yaml }

    public static Lang For(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".py" or ".pyi" => Lang.Python,
        ".ts" or ".tsx" or ".js" or ".jsx" or ".mjs" or ".cjs" or ".cs" or ".java" or ".kt" or ".kts" or ".go" or ".rs"
            or ".c" or ".h" or ".cpp" or ".hpp" or ".swift" or ".dart" or ".php" or ".scala" => Lang.CLike,
        ".json" or ".jsonc" => Lang.Json,
        ".css" or ".scss" or ".less" => Lang.Css,
        ".sql" => Lang.Sql,
        ".sh" or ".bash" or ".ps1" or ".bat" or ".cmd" => Lang.Shell,
        ".yml" or ".yaml" or ".toml" or ".ini" => Lang.Yaml,
        _ => Lang.None,
    };

    private static readonly HashSet<string> PyKeywords =
    [
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del",
        "elif", "else", "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "nonlocal",
        "not", "or", "pass", "raise", "return", "try", "while", "with", "yield", "match", "case",
    ];

    private static readonly HashSet<string> PyBuiltins =
    [
        "str", "int", "float", "bool", "bytes", "list", "dict", "set", "tuple", "object", "type", "len", "print",
        "range", "enumerate", "zip", "map", "filter", "sorted", "reversed", "min", "max", "sum", "any", "all", "abs",
        "isinstance", "issubclass", "getattr", "setattr", "hasattr", "super", "open", "iter", "next", "repr", "round",
        "Exception", "ValueError", "TypeError", "KeyError", "RuntimeError", "property", "staticmethod", "classmethod",
    ];

    private static readonly HashSet<string> CKeywords =
    [
        "abstract", "as", "async", "await", "break", "case", "catch", "class", "const", "continue", "default", "delete",
        "do", "else", "enum", "export", "extends", "false", "finally", "for", "from", "function", "if", "implements",
        "import", "in", "instanceof", "interface", "let", "new", "null", "of", "private", "protected", "public",
        "readonly", "return", "static", "super", "switch", "throw", "true", "try", "type", "typeof", "undefined", "var",
        "void", "while", "yield", "namespace", "using", "override", "virtual", "sealed", "record", "struct", "get", "set",
        "init", "required", "is", "not", "and", "or", "when", "with", "fun", "val", "func", "package", "go", "defer",
        "fn", "impl", "pub", "mut", "match", "keyof", "declare", "satisfies", "out", "ref", "params", "base", "lock",
        "foreach", "internal", "partial", "event", "operator", "implicit", "explicit", "checked", "unchecked", "fixed",
    ];

    private static readonly HashSet<string> CBuiltins =
    [
        "string", "number", "boolean", "any", "unknown", "never", "object", "int", "long", "double", "float", "bool",
        "char", "byte", "decimal", "short", "uint", "ulong", "Promise", "Array", "Record", "Partial", "Readonly",
        "Map", "Set", "Date", "Error", "JSON", "Math", "Object", "String", "Number", "Boolean", "console", "window",
        "document", "React", "Task", "List", "Dictionary", "IEnumerable", "IReadOnlyList", "Exception",
    ];

    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "from", "where", "and", "or", "not", "insert", "into", "values", "update", "set", "delete", "create",
        "table", "alter", "drop", "index", "join", "left", "right", "inner", "outer", "on", "as", "group", "by", "order",
        "having", "limit", "offset", "null", "is", "in", "exists", "distinct", "union", "all", "case", "when", "then",
        "else", "end", "primary", "key", "foreign", "references", "default", "constraint", "unique", "add", "column",
        "if", "begin", "commit", "rollback", "with", "asc", "desc", "like", "between", "true", "false",
    };

    private static readonly HashSet<string> ShellKeywords =
        ["if", "then", "else", "elif", "fi", "for", "do", "done", "in", "while", "case", "esac", "echo", "export", "function", "return", "set", "local"];

    [GeneratedRegex(@"^[0-9][0-9_]*(\.[0-9_]+)?([eE][+-]?[0-9]+)?[a-zA-Z]*$|^0[xXbBoO][0-9a-fA-F_]+$")]
    private static partial Regex NumberRx();

    /// <summary>The line cut into pieces, each with its colour (null = the default text colour).</summary>
    /// <param name="open">
    /// The close still awaited from earlier lines (three quotes, a backtick, or the end of a block comment);
    /// updated for the next line.
    /// </param>
    public static List<(string Text, string? Color)> Pieces(string line, Lang lang, ref string? open)
    {
        var parts = new List<(string, string?)>();
        void Add(string text, string? color) => parts.Add((text, color));
        if (lang == Lang.None) { Add(line, null); return parts; }
        var i = 0;

        // Still inside a docstring, template string or block comment from an earlier line.
        if (open is not null)
        {
            var color = open == "*/" ? Comment : Str;
            var close = line.IndexOf(open, StringComparison.Ordinal);
            if (close < 0) { Add(line, color); return parts; }
            i = close + open.Length;
            Add(line[..i], color);
            open = null;
        }

        var python = lang == Lang.Python;
        var hashComments = python || lang is Lang.Shell or Lang.Yaml;
        string? previousWord = null;
        while (i < line.Length)
        {
            var c = line[i];
            var next1 = i + 1 < line.Length ? line[i + 1] : '\0';
            // Line comments
            if ((hashComments && c == '#') || (lang is Lang.CLike or Lang.Json && c == '/' && next1 == '/') || (lang == Lang.Sql && c == '-' && next1 == '-'))
            {
                Add(line[i..], Comment);
                break;
            }
            // Block comments
            if (lang is Lang.CLike or Lang.Css && c == '/' && next1 == '*')
            {
                var end = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var stop = end < 0 ? line.Length : end + 2;
                if (end < 0) open = "*/";
                Add(line[i..stop], Comment);
                i = stop;
                continue;
            }
            // Strings (Python prefixes f, r, b, u; triple quotes; JS template strings)
            var prefixed = python && "fFrRbBuU".Contains(c) && next1 is '"' or '\'' && (i == 0 || !IsWord(line[i - 1]));
            if (c is '"' or '\'' or '`' || prefixed)
            {
                var start = i;
                if (prefixed) i++;
                var q = line[i];
                var triple = python && i + 2 < line.Length && line[i + 1] == q && line[i + 2] == q;
                var close = triple ? new string(q, 3) : q.ToString();
                var j = i + close.Length;
                var closed = false;
                while (j < line.Length)
                {
                    if (line[j] == '\\') { j += 2; continue; }
                    if (string.CompareOrdinal(line, j, close, 0, close.Length) == 0) { j += close.Length; closed = true; break; }
                    j++;
                }
                j = Math.Min(j, line.Length);
                if (!closed && (triple || q == '`')) open = close; // runs on to later lines
                var key = lang == Lang.Json && line[j..].TrimStart().StartsWith(':');
                Add(line[start..j], key ? Constant : Str);
                i = j;
                continue;
            }
            // Decorators and annotations
            if (c == '@' && (python || lang == Lang.CLike) && char.IsLetter(next1))
            {
                var j = i + 1;
                while (j < line.Length && (IsWord(line[j]) || line[j] == '.')) j++;
                Add(line[i..j], Decorator);
                i = j;
                continue;
            }
            // Words: keywords, built-ins, function names, constants, numbers
            if (IsWord(c))
            {
                var j = i;
                while (j < line.Length && (IsWord(line[j]) || (char.IsDigit(c) && line[j] == '.'))) j++;
                var word = line[i..j];
                var after = j;
                while (after < line.Length && line[after] == ' ') after++;
                var call = after < line.Length && line[after] == '(';
                var prevChar = i > 0 ? line[i - 1] : ' ';
                Add(word, Color(word, lang, previousWord, prevChar, call, after < line.Length ? line[after] : '\0', line[..i].Trim().Length == 0));
                previousWord = word;
                i = j;
                continue;
            }
            // Anything else: up to the next character that can start something, in the default colour.
            var k = i + 1;
            while (k < line.Length && !IsWord(line[k]) && line[k] is not ('"' or '\'' or '`' or '#' or '/' or '@' or '-')) k++;
            var plain = line[i..k];
            Add(plain, null);
            if (plain.Trim().Length > 0) previousWord = null;
            i = k;
        }
        return parts;
    }

    private static string? Color(string word, Lang lang, string? previousWord, char prevChar, bool call, char nextChar, bool firstOnLine)
    {
        var python = lang == Lang.Python;
        var clike = lang == Lang.CLike;
        if (char.IsDigit(word[0])) return NumberRx().IsMatch(word) ? Number : null;
        if (python && PyKeywords.Contains(word)) return Keyword;
        if (clike && CKeywords.Contains(word)) return Keyword;
        if (lang == Lang.Sql && SqlKeywords.Contains(word)) return Keyword;
        if (lang == Lang.Shell && ShellKeywords.Contains(word)) return Keyword;
        if (lang == Lang.Json && word is "true" or "false" or "null") return Keyword;
        if ((python && word is "self" or "cls") || (clike && word == "this")) return Self;
        if (previousWord is "def" or "function" or "fun" or "func" or "fn") return Function;
        if (call && previousWord is not "class" and not "new") return Function;
        if (python && PyBuiltins.Contains(word) && prevChar != '.') return Builtin;
        if (clike && CBuiltins.Contains(word) && prevChar != '.') return Builtin;
        if (clike && prevChar == '<' || clike && prevChar == '/' && nextChar == '>') return char.IsUpper(word[0]) ? Tag : Keyword; // JSX tags
        if (clike && word.Length > 1 && word.Any(char.IsLetter) && word.All(ch => char.IsUpper(ch) || ch == '_' || char.IsDigit(ch))) return Constant;
        if (lang == Lang.Css && nextChar == ':') return Keyword;
        if (lang == Lang.Yaml && firstOnLine && nextChar is ':' or '=') return Keyword;
        return null;
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
