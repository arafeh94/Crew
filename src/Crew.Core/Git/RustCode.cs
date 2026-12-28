using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// Something a Rust file defines. <paramref name="Kind"/>: fn, struct, enum, union, trait, mod, type, const, static, macro,
/// field or variant. <paramref name="Owner"/>: the type or trait it's a member of ("" for one on its own).
/// <paramref name="Type"/>: what a fn returns, a field or a const is, a type alias stands for ("" when it says none).
/// <paramref name="Body"/>: it has a { } (a `mod x;` is a file of its own, a trait's `fn x();` only a declaration).
/// </summary>
public sealed record RustItem(string Name, string Kind, int Line, int Column, int Offset, string Owner, string Trait, IReadOnlyList<string> Modules, bool InFn, string Type, bool Body);

/// <summary>A { } block with a header: impl (its type and trait), trait, struct, enum, mod, fn, or "" for any other. Offsets in the file.</summary>
public sealed record RustBlock(string Kind, string Name, string Trait, int Start, int Open)
{
    public int Close { get; set; } = int.MaxValue;
}

/// <summary>A name a `use` line brings in: as <paramref name="Alias"/>, from <paramref name="Path"/> (all of it for a glob, <c>use a::b::*</c>).</summary>
public sealed record RustUse(string Alias, IReadOnlyList<string> Path, bool Glob);

/// <summary>
/// A Rust file read for what it defines and brings in, without a compiler: comments and strings are blanked, then its
/// braces followed. It's enough to tell a type's own <c>new</c> from another's, a field from a variable and a module
/// from a function (<see cref="CodeLookup"/>'s Ctrl+click, a file's Run).
/// </summary>
public sealed partial class RustCode
{
    public string Path { get; }
    /// <summary>The text with comments and what's in strings blanked, at the same offsets (line ends are \n).</summary>
    public string Code { get; }
    public IReadOnlyList<RustItem> Items => _items;
    public IReadOnlyList<RustBlock> Blocks => _blocks;
    public IReadOnlyList<RustUse> Uses => _uses;
    /// <summary>Each name inside a `use` line: where it is, and the path up to it.</summary>
    public IReadOnlyList<(int Offset, IReadOnlyList<string> Path)> UseNames => _useNames;

    private readonly List<RustItem> _items = [];
    private readonly List<RustBlock> _blocks = [];
    private readonly List<RustUse> _uses = [];
    private readonly List<(int, IReadOnlyList<string>)> _useNames = [];
    private readonly List<int> _lines = [0];
    private readonly string _text;

    public RustCode(string path, string text)
    {
        Path = path;
        _text = text.Replace("\r\n", "\n");
        Code = Mask(_text);
        for (var i = 0; i < _text.Length; i++) if (_text[i] == '\n') _lines.Add(i + 1);
        Read();
    }

    /// <summary>A 1-based line and column as an offset (-1: not in the file).</summary>
    public int OffsetOf(int line, int column) => line < 1 || line > _lines.Count || _lines[line - 1] + column - 1 is var at && (at < 0 || at > Code.Length) ? -1 : at;

    /// <summary>An offset's 1-based line.</summary>
    public int LineOf(int offset)
    {
        var at = _lines.BinarySearch(offset);
        return at >= 0 ? at + 1 : ~at;
    }

    /// <summary>A line's text (1-based), as the file has it.</summary>
    public string Line(int line)
    {
        if (line < 1 || line > _lines.Count) return "";
        var end = line < _lines.Count ? _lines[line] - 1 : _text.Length;
        return _text[_lines[line - 1]..Math.Max(_lines[line - 1], end)];
    }

    /// <summary>The name an offset is in or right after, as its start and end (the same: none there).</summary>
    public (int From, int To) WordSpan(int offset)
    {
        if (offset < 0 || offset > Code.Length) return (0, 0);
        var (from, to) = (offset, offset);
        while (from > 0 && IsWord(Code[from - 1])) from--;
        while (to < Code.Length && IsWord(Code[to])) to++;
        return (from, to);
    }

    public string WordAt(int offset) => WordSpan(offset) is var (from, to) ? Code[from..to] : "";

    /// <summary>The innermost block of these kinds around an offset (its header counts as in it).</summary>
    public RustBlock? Around(int offset, params string[] kinds) =>
        _blocks.LastOrDefault(b => b.Start <= offset && offset < b.Close && kinds.Contains(b.Kind));

    /// <summary>What Self is at an offset: the impl's type, or the trait ("" outside both).</summary>
    public string SelfAt(int offset) => Around(offset, "impl", "trait")?.Name ?? "";

    /// <summary>Whether it has tests of its own (#[test], #[tokio::test] …).</summary>
    public bool HasTests => TestRx().IsMatch(Code);

    /// <summary>Whether it can be run by itself: a fn main at its top.</summary>
    public bool HasMain => _items.Any(i => i is { Name: "main", Kind: "fn", Owner: "", InFn: false, Modules.Count: 0 });

    [GeneratedRegex(@"#\[\s*(?:\w+::)*(?:test|rstest|test_case|quickcheck)\b")]
    private static partial Regex TestRx();

    // ---- Comments and strings, blanked ---------------------------------------------------------------------------

    /// <summary>The text with its comments, and what's between a string's quotes, as spaces: same length, same lines.</summary>
    public static string Mask(string text)
    {
        var o = new StringBuilder(text);
        void Blank(int from, int to) { for (var k = from; k < to && k < o.Length; k++) if (o[k] != '\n') o[k] = ' '; }
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                var end = text.IndexOf('\n', i);
                if (end < 0) end = text.Length;
                Blank(i, end);
                i = end;
            }
            else if (c == '/' && next == '*') // they nest
            {
                var (depth, k) = (1, i + 2);
                while (k < text.Length && depth > 0)
                {
                    if (text[k] == '/' && k + 1 < text.Length && text[k + 1] == '*') { depth++; k += 2; }
                    else if (text[k] == '*' && k + 1 < text.Length && text[k + 1] == '/') { depth--; k += 2; }
                    else k++;
                }
                Blank(i, k);
                i = k;
            }
            else if (c == 'r' && next is '"' or '#' && (i == 0 || !IsWord(text[i - 1]) || text[i - 1] is 'b' or 'c' && (i == 1 || !IsWord(text[i - 2]))))
            {
                var k = i + 1;
                while (k < text.Length && text[k] == '#') k++;
                if (k >= text.Length || text[k] != '"') { i = k; continue; } // r#type: a raw name
                var close = text.IndexOf("\"" + new string('#', k - i - 1), k + 1, StringComparison.Ordinal);
                if (close < 0) close = text.Length;
                Blank(i, k);
                Blank(k + 1, close);
                Blank(close + 1, close + k - i);
                i = close + (k - i);
            }
            else if (c == '"')
            {
                var k = i + 1;
                while (k < text.Length && text[k] != '"') k += text[k] == '\\' ? 2 : 1;
                Blank(i + 1, k);
                i = k + 1;
            }
            else if (c == '\'')
            {
                // A char ('x', '\n', '😀'); any other ' is a lifetime or a label.
                var k = next == '\\' ? text.IndexOf('\'', Math.Min(i + 3, text.Length)) : i + 2 < text.Length && text[i + 2] == '\'' ? i + 2
                    : char.IsHighSurrogate(next) && i + 3 < text.Length && text[i + 3] == '\'' ? i + 3 : -1;
                if (k < 0) { i++; continue; }
                Blank(i, k + 1);
                i = k + 1;
            }
            else i++;
        }
        return o.ToString();
    }

    public static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    // ---- What it defines -----------------------------------------------------------------------------------------

    private const string Vis = @"(?:pub(?:\s*\([^)]*\))?\s+)?";

    [GeneratedRegex("^" + Vis + @"(?:(?:default|const|async|unsafe|safe|extern(?:\s*""\s*"")?)\s+)*fn\s+(?:r#)?(?<n>\w+)")]
    private static partial Regex FnRx();

    [GeneratedRegex("^" + Vis + @"(?:unsafe\s+|auto\s+)*(?<k>struct|enum|union|trait|mod|type|static|const)\s+(?:mut\s+)?(?:r#)?(?<n>\w+)")]
    private static partial Regex ItemRx();

    [GeneratedRegex(@"^(?:default\s+)?(?:unsafe\s+)?impl\b")]
    private static partial Regex ImplRx();

    [GeneratedRegex(@"^macro_rules!\s*(?<n>\w+)")]
    private static partial Regex MacroRx();

    [GeneratedRegex("^" + Vis + @"(?:r#)?(?<n>\w+)\s*:(?!:)(?<t>[\s\S]*)$")]
    private static partial Regex FieldRx();

    [GeneratedRegex(@"^(?<n>[A-Za-z_]\w*)\s*(?:$|[({=])")]
    private static partial Regex VariantRx();

    [GeneratedRegex("^" + Vis + @"use\s")]
    private static partial Regex UseRx();

    private sealed record Frame(RustBlock Block, int Brackets);

    private void Read()
    {
        var stack = new Stack<Frame>();
        var (start, brackets, angles) = (0, 0, 0);
        string In() => stack.Count > 0 ? stack.Peek().Block.Kind : "";
        for (var i = 0; i < Code.Length; i++)
        {
            switch (Code[i])
            {
                case '(' or '[': brackets++; break;
                case ')' or ']': brackets = Math.Max(0, brackets - 1); break;
                case '<' when In() is "struct" or "variant": angles++; break;
                case '>' when In() is "struct" or "variant" && Code[i - 1] is not ('-' or '='): angles = Math.Max(0, angles - 1); break;
                case ',' when brackets == 0 && angles == 0 && In() is "struct" or "variant" or "enum":
                    Member(start, i, stack);
                    start = i + 1;
                    break;
                case ';' when brackets == 0:
                    Declared(start, i, stack, body: false);
                    start = i + 1;
                    break;
                case '{':
                    var at = HeaderStart(start, i);
                    if (UseRx().IsMatch(Code[at..i]))
                    {
                        var end = Code.IndexOf(';', i);
                        if (end < 0) end = Code.Length;
                        Use(at, end);
                        (start, i) = (end + 1, end);
                        break;
                    }
                    var block = In() == "enum" ? Variant(at, i, stack) : brackets > 0 && !Regex.IsMatch(Code[at..i], "^" + Vis + @"(?:const|static)\s") ? new RustBlock("", "", "", at, i) : Declared(start, i, stack, body: true);
                    _blocks.Add(block);
                    stack.Push(new Frame(block, brackets));
                    (start, brackets, angles) = (i + 1, 0, 0);
                    break;
                case '}':
                    if (stack.Count == 0) { start = i + 1; break; }
                    if (In() is "struct" or "variant" or "enum") Member(start, i, stack);
                    var closed = stack.Pop();
                    closed.Block.Close = i + 1;
                    (start, brackets, angles) = (i + 1, closed.Brackets, 0);
                    break;
            }
        }
    }

    /// <summary>Where a header's words start, past spaces and #[attributes].</summary>
    private int HeaderStart(int at, int end)
    {
        while (at < end)
        {
            if (char.IsWhiteSpace(Code[at])) { at++; continue; }
            if (Code[at] != '#' || Code.IndexOf('[', at, Math.Min(3, end - at)) is not (>= 0 and var open)) break;
            at = Math.Min(end, Closing(open) + 1);
        }
        return at;
    }

    /// <summary>The bracket that closes the one at <paramref name="open"/> (the end of the file when none does); a &lt; skips the &gt; of -&gt; and =&gt;.</summary>
    public int Closing(int open)
    {
        var (o, c) = Code[open] switch { '(' => ('(', ')'), '[' => ('[', ']'), '{' => ('{', '}'), _ => ('<', '>') };
        var depth = 0;
        for (var i = open; i < Code.Length; i++)
        {
            if (Code[i] == o) depth++;
            else if (Code[i] == c && !(c == '>' && Code[i - 1] is '-' or '=') && --depth == 0) return i;
        }
        return Code.Length;
    }

    /// <summary>The bracket that opens the one at <paramref name="close"/> (-1: none).</summary>
    public int Opening(int close)
    {
        var (o, c) = Code[close] switch { ')' => ('(', ')'), ']' => ('[', ']'), '}' => ('{', '}'), _ => ('<', '>') };
        var depth = 0;
        for (var i = close; i >= 0; i--)
        {
            if (Code[i] == c && !(c == '>' && i > 0 && Code[i - 1] is '-' or '=')) depth++;
            else if (Code[i] == o && --depth == 0) return i;
        }
        return -1;
    }

    private void Add(string name, string kind, int offset, Stack<Frame> stack, string type, bool body)
    {
        if (name == "_" || stack.Any(f => f.Block.Kind == "macro")) return; // a macro's body is a pattern, not code
        var top = stack.Count > 0 ? stack.Peek().Block : null;
        var owner = top?.Kind is "impl" or "trait" or "struct" or "enum" or "variant" ? top : null;
        var line = LineOf(offset);
        _items.Add(new RustItem(name, kind, line, offset - _lines[line - 1] + 1, offset, owner?.Name ?? "", owner?.Trait ?? "",
            stack.Where(f => f.Block.Kind == "mod").Select(f => f.Block.Name).Reverse().ToList(), stack.Any(f => f.Block.Kind == "fn"), type.Trim(), body));
    }

    /// <summary>A statement's or a block's header: what it defines is kept; its block when it opens one.</summary>
    private RustBlock Declared(int start, int end, Stack<Frame> stack, bool body)
    {
        var at = HeaderStart(start, end);
        var head = Code[at..end];
        if (FnRx().Match(head) is { Success: true } fn)
        {
            Add(fn.Groups["n"].Value, "fn", at + fn.Groups["n"].Index, stack, Returns(at + fn.Length, end), body);
            return new("fn", fn.Groups["n"].Value, "", at, end);
        }
        if (ItemRx().Match(head) is { Success: true } item)
        {
            var (kind, name) = (item.Groups["k"].Value, item.Groups["n"].Value);
            var rest = head[item.Length..];
            var type = kind switch
            {
                "const" or "static" => rest.TrimStart() is ['&' or ':', ..] ? Before(rest.TrimStart().TrimStart(':'), '=') : "",
                "type" when rest.IndexOf('=') is >= 0 and var eq => rest[(eq + 1)..],
                "struct" when rest.IndexOf('(') is >= 0 => rest,
                _ => "",
            };
            Add(name, kind, at + item.Groups["n"].Index, stack, type, body);
            return new(kind is "union" ? "struct" : kind is "const" or "static" or "type" ? "" : kind, name, kind == "trait" ? name : "", at, end);
        }
        if (ImplRx().Match(head) is { Success: true } impl)
        {
            var (trait, type) = ImplOf(head[impl.Length..]);
            return new("impl", type, trait, at, end);
        }
        if (MacroRx().Match(head) is { Success: true } macro)
        {
            Add(macro.Groups["n"].Value, "macro", at + macro.Groups["n"].Index, stack, "", body);
            return new("macro", macro.Groups["n"].Value, "", at, end);
        }
        if (!body && UseRx().IsMatch(head)) Use(at, end);
        return new("", "", "", at, end);
    }

    private static string Before(string s, char c) => s.IndexOf(c) is >= 0 and var at ? s[..at] : s;

    /// <summary>What a fn returns, from past its name: after its generics and its parameters.</summary>
    private string Returns(int at, int end)
    {
        while (at < end && char.IsWhiteSpace(Code[at])) at++;
        if (at < end && Code[at] == '<') at = Closing(at) + 1;
        var open = at < end ? Code.IndexOf('(', at, end - at) : -1;
        if (open < 0) return "";
        var rest = Closing(open) is var close && close + 1 < end ? Code[(close + 1)..end].TrimStart() : "";
        if (!rest.StartsWith("->", StringComparison.Ordinal)) return "";
        return Regex.Split(rest[2..], @"\bwhere\b")[0].Trim();
    }

    /// <summary>An impl's trait ("" for the type's own) and type, by name: <c>&lt;T&gt; From&lt;A&gt; for db::Row&lt;T&gt;</c> is (From, Row).</summary>
    private static (string Trait, string Type) ImplOf(string head)
    {
        head = head.TrimStart();
        if (head.StartsWith('<')) head = head[Math.Min(head.Length, AngleEnd(head, 0) + 1)..];
        head = Regex.Split(head, @"\bwhere\b")[0];
        var plain = new StringBuilder(); // without what's in < >
        for (var i = 0; i < head.Length; i++)
        {
            if (head[i] == '<') i = AngleEnd(head, i);
            else plain.Append(head[i]);
        }
        var parts = Regex.Split(plain.ToString(), @"\bfor\b");
        return parts.Length > 1 ? (NameOf(parts[0]), NameOf(parts[^1])) : ("", NameOf(parts[0]));
    }

    private static int AngleEnd(string s, int open)
    {
        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            if (s[i] == '<') depth++;
            else if (s[i] == '>' && !(i > 0 && s[i - 1] is '-' or '=') && --depth == 0) return i;
        }
        return s.Length;
    }

    /// <summary>The last name of a path or a type ("&amp;'a mut db::Row" is Row).</summary>
    private static string NameOf(string type) => Regex.Match(type, @"(\w+)\W*$").Groups[1].Value;

    /// <summary>A struct's field or an enum's variant, up to its comma or the closing brace.</summary>
    private void Member(int start, int end, Stack<Frame> stack)
    {
        var at = HeaderStart(start, end);
        if (at >= end) return;
        if (stack.Peek().Block.Kind == "enum") { Variant(at, end, stack); return; }
        if (FieldRx().Match(Code[at..end]) is { Success: true } m) Add(m.Groups["n"].Value, "field", at + m.Groups["n"].Index, stack, m.Groups["t"].Value, false);
    }

    private RustBlock Variant(int at, int end, Stack<Frame> stack)
    {
        if (VariantRx().Match(Code[at..end]) is not { Success: true } m) return new("", "", "", at, end);
        Add(m.Groups["n"].Value, "variant", at + m.Groups["n"].Index, stack, "", false);
        return new("variant", m.Groups["n"].Value, "", at, end);
    }

    // ---- What it brings in ---------------------------------------------------------------------------------------

    private void Use(int at, int end)
    {
        var i = at + UseRx().Match(Code[at..end]).Length;
        Tree([]);

        void Space() { while (i < end && char.IsWhiteSpace(Code[i])) i++; }
        string Word()
        {
            if (i + 1 < end && Code[i] == 'r' && Code[i + 1] == '#') i += 2;
            var from = i;
            while (i < end && IsWord(Code[i])) i++;
            return Code[from..i];
        }
        void Tree(List<string> prefix)
        {
            var path = new List<string>(prefix);
            while (true)
            {
                Space();
                if (i >= end) return;
                if (Code[i] == ':') { i++; continue; }
                if (Code[i] == '*') { i++; _uses.Add(new RustUse("", path, Glob: true)); return; }
                if (Code[i] == '{')
                {
                    i++;
                    while (true)
                    {
                        Space();
                        if (i >= end) return;
                        if (Code[i] == '}') { i++; return; }
                        if (Code[i] == ',') { i++; continue; }
                        var before = i;
                        Tree(path);
                        if (i == before) i++; // nothing read: never stay here
                    }
                }
                var from = i;
                var word = Word();
                if (word.Length == 0) return;
                if (word != "self" || path.Count == 0) path.Add(word);
                _useNames.Add((from, [.. path]));
                Space();
                if (i + 1 < end && Code[i] == ':' && Code[i + 1] == ':') { i += 2; continue; }
                var alias = path[^1];
                if (Regex.Match(Code[i..end], @"^as\s+(\w+)") is { Success: true } named)
                {
                    alias = named.Groups[1].Value;
                    _useNames.Add((i + named.Groups[1].Index, [.. path]));
                    i += named.Length;
                }
                _uses.Add(new RustUse(alias, path, Glob: false));
                return;
            }
        }
    }
}
