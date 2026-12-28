using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// A Rust function's variables: what a name means at a place in its body. Parameters, let, if let, while let, for,
/// match arms and closures, the nearest one still in scope.
/// </summary>
public static class RustScope
{
    /// <summary>
    /// A variable: where its name is, its type when it's written, and its value (offsets, -1: none).
    /// <paramref name="Unwrap"/>: it's what the value holds (Some(x), State(x)); <paramref name="Each"/>: one of the value's (for x in …).
    /// <paramref name="On"/>: a closure's, given what's in the value before this dot (rows.iter().map(|x| …)); -1: not one.
    /// </summary>
    public sealed record Variable(int Offset, string Type, int ValueStart = -1, int ValueEnd = -1, bool Unwrap = false, bool Each = false, int On = -1);

    /// <summary>The variable called <paramref name="name"/> at an offset (its own place included); null when there's none.</summary>
    public static Variable? Find(RustCode f, int offset, string name)
    {
        if (f.Around(offset, "fn") is not { } fn) return null;
        var code = f.Code;
        var word = $@"(?<![\w.]){Regex.Escape(name)}(?!\w|\s*::|\s*!(?!=))";
        if (!Regex.IsMatch(code[fn.Start..Math.Min(code.Length, offset + name.Length)], word)) return null;
        Variable? best = null;
        void Take(Variable? v) { if (v is not null && v.Offset <= offset && (best is null || v.Offset >= best.Offset)) best = v; }

        if (offset < fn.Open) return Parameter(f, fn, name, word); // in the header itself

        // The body: let, if let, while let, let … else, for.
        var end = Math.Min(code.Length, offset + name.Length);
        foreach (Match m in Regex.Matches(code[fn.Open..end], @"\b(let|for)\s"))
        {
            var at = fn.Open + m.Index + m.Length;
            var isFor = m.Groups[1].Value == "for";
            var stop = PatternEnd(code, at, isFor);
            if (stop < 0) continue;
            var pattern = code[at..stop];
            var colon = isFor ? -1 : TopColon(pattern);
            if (Named(code, at, colon >= 0 ? at + colon : stop, word) is not (>= 0 and var where)) continue;
            var type = colon >= 0 ? pattern[(colon + 1)..].Trim() : "";
            var conditional = !isFor && Regex.IsMatch(code[Math.Max(0, fn.Open + m.Index - 12)..(fn.Open + m.Index)], @"(\b(if|while)|&&)\s*$");
            var (from, to) = (-1, -1);
            if (stop < code.Length && code[stop] != ';')
            {
                from = stop + (isFor ? 2 : 1);
                to = ValueEnd(code, from, conditional || isFor);
            }
            if (where != offset)
            {
                if (from >= 0 && offset < to) continue; // in its own value: an earlier one's meant
                if (!InScope(code, from >= 0 ? to : stop, offset, block: conditional || isFor)) continue;
            }
            var plain = colon >= 0 ? pattern[..colon] : pattern;
            var (simple, unwrap) = Shape(plain, name);
            Take(simple || unwrap ? new Variable(where, type, from, to, unwrap, isFor) : new Variable(where, ""));
        }

        // Match arms: `Some(x) => …`.
        foreach (Match m in Regex.Matches(code[fn.Open..Math.Min(code.Length, end + 400)], "=>"))
        {
            var arrow = fn.Open + m.Index;
            var start = ArmStart(code, arrow, fn.Open);
            if (start > offset) break;
            var guard = Regex.Match(code[start..arrow], @"\bif\b");
            if (Named(code, start, guard.Success ? start + guard.Index : arrow, word) is not (>= 0 and var where)) continue;
            if (where != offset && offset >= arrow && !InArm(code, arrow + 2, offset)) continue;
            Take(new Variable(where, ""));
        }

        // Closures: |x| …, |a, b: &T| …
        foreach (Match m in Regex.Matches(code[fn.Open..Math.Min(code.Length, end + 200)], @"(?<=[(,={;:]\s*|\b(?:move|async)\s+|\breturn\s+|=>\s*)\|([^|{}]+)\|"))
        {
            var at = fn.Open + m.Groups[1].Index;
            if (at > offset) break;
            foreach (var (from, to) in Parts(code, at, at + m.Groups[1].Length))
            {
                var part = code[from..to];
                var colon = TopColon(part);
                if (Named(code, from, colon >= 0 ? from + colon : to, word) is not (>= 0 and var where)) continue;
                if (where != offset && !InArm(code, at + m.Groups[1].Length + 1, offset)) continue;
                var (simple, unwrap) = Shape(colon >= 0 ? part[..colon] : part, name);
                var before = code[..(at - 1)].TrimEnd(); // `.map(` before the first |
                var on = simple && colon < 0 && Regex.Match(before[Math.Max(0, before.Length - 80)..], @"\.\s*\w+\s*\($") is { Success: true } called ? before.Length - called.Length : -1;
                Take(new Variable(where, simple && colon >= 0 ? part[(colon + 1)..].Trim() : "", Unwrap: unwrap, On: on));
            }
        }
        return best ?? Parameter(f, fn, name, word);
    }

    /// <summary>A fn's parameter of a name (a simple one with its type).</summary>
    private static Variable? Parameter(RustCode f, RustBlock fn, string name, string word)
    {
        var code = f.Code;
        var open = Parameters(f, fn);
        if (open < 0) return null;
        foreach (var (from, to) in Parts(code, open + 1, f.Closing(open)))
        {
            var part = code[from..to];
            if (TopColon(part) is not (>= 0 and var colon) || Named(code, from, from + colon, word) is not (>= 0 and var where)) continue;
            var (simple, unwrap) = Shape(part[..colon], name);
            return new Variable(where, simple || unwrap ? part[(colon + 1)..].Trim() : "", Unwrap: unwrap);
        }
        return null;
    }

    /// <summary>Whether a pattern is the name alone (`mut x`, `ref x`), or one wrapper around it (Some(x), State(mut x)).</summary>
    private static (bool Simple, bool Unwrap) Shape(string pattern, string name)
    {
        var p = Regex.Replace(pattern, @"\b(mut|ref)\s+|&", "").Trim();
        return (p == name, Regex.IsMatch(p, $@"^[\w:]+\s*\(\s*{Regex.Escape(name)}\s*\)$"));
    }

    /// <summary>Where a pattern names a variable (not a field, `name: …`, nor what it takes apart, `Name(…)`); -1: it doesn't.</summary>
    private static int Named(string code, int from, int to, string word) =>
        to > from && Regex.Match(code[from..to], word + @"(?!\s*[({])(?!\s*:(?!:))") is { Success: true } m ? from + m.Index : -1;

    /// <summary>A fn's ( : past its name and its generics.</summary>
    private static int Parameters(RustCode f, RustBlock fn)
    {
        var name = Regex.Match(f.Code[fn.Start..fn.Open], @"\bfn\s+(?:r#)?\w+\s*");
        if (!name.Success) return -1;
        var at = fn.Start + name.Index + name.Length;
        if (at < fn.Open && f.Code[at] == '<') at = f.Closing(at) + 1;
        return at < fn.Open ? f.Code.IndexOf('(', at, fn.Open - at) : -1;
    }

    /// <summary>The parts between commas that aren't inside brackets.</summary>
    private static IEnumerable<(int From, int To)> Parts(string code, int from, int to)
    {
        var (depth, start) = (0, from);
        for (var i = from; i < to; i++)
        {
            var c = code[i];
            if (c is '(' or '[' or '{' or '<') depth++;
            else if (c is ')' or ']' or '}' || c == '>' && code[i - 1] is not ('-' or '=')) depth--;
            else if (c == ',' && depth == 0) { yield return (start, i); start = i + 1; }
        }
        if (start < to) yield return (start, to);
    }

    /// <summary>The colon before a pattern's type, not one of its fields' or a ::.</summary>
    private static int TopColon(string s)
    {
        var depth = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is '(' or '[' or '{') depth++;
            else if (s[i] is ')' or ']' or '}') depth--;
            else if (s[i] == ':' && depth == 0)
            {
                if (i + 1 < s.Length && s[i + 1] == ':') i++;
                else return i;
            }
        }
        return -1;
    }

    /// <summary>Where a let's pattern ends (its = or ;), or a for's (its in); -1: it isn't one.</summary>
    private static int PatternEnd(string code, int at, bool isFor)
    {
        var depth = 0;
        for (var i = at; i < code.Length && i < at + 2000; i++)
        {
            var c = code[i];
            if (c is '(' or '[' or '{') { if (isFor && c == '{' && depth == 0) return -1; depth++; }
            else if (c is ')' or ']' or '}') { if (--depth < 0) return -1; }
            else if (depth > 0) continue;
            else if (isFor && c == 'i' && Regex.IsMatch(code[i..Math.Min(code.Length, i + 3)], @"^in\b") && !RustCode.IsWord(code[i - 1])) return i;
            else if (!isFor && c == ';') return i;
            else if (!isFor && c == '=' && code[i - 1] != '.' && (i + 1 >= code.Length || code[i + 1] is not ('=' or '>'))) return i;
        }
        return -1;
    }

    /// <summary>Where a value ends: its ; (or an `else {`), or the { of an if let, while let or for.</summary>
    private static int ValueEnd(string code, int at, bool block)
    {
        var depth = 0;
        for (var i = at; i < code.Length; i++)
        {
            var c = code[i];
            if (c == '{' && depth == 0 && (block || Regex.IsMatch(code[at..i], @"\belse\s*$") && !Regex.IsMatch(code[at..i], @"^\s*if\b")))
                return block ? i : at + Regex.Match(code[at..i], @"\s*\belse\s*$").Index;
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') { if (--depth < 0) return i; }
            else if (c == ';' && depth == 0) return i;
            else if (block && c == '&' && depth == 0 && i + 1 < code.Length && code[i + 1] == '&') return i;
        }
        return code.Length;
    }

    /// <summary>Whether an offset is still in the block a variable was made in; one of an if let, while let or for lives in its { } only.</summary>
    private static bool InScope(string code, int from, int offset, bool block)
    {
        var depth = 0;
        for (var i = from; i < offset; i++)
        {
            if (code[i] == '{') depth++;
            else if (code[i] == '}' && --depth <= (block ? 0 : -1)) return false;
        }
        return true;
    }

    /// <summary>Whether an offset is in the expression that starts at <paramref name="from"/> (an arm's, a closure's): up to its comma or closing bracket.</summary>
    private static bool InArm(string code, int from, int offset)
    {
        var depth = 0;
        for (var i = from; i < offset; i++)
        {
            var c = code[i];
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}')
            {
                if (--depth < 0) return false;
                if (depth == 0 && c == '}' && Regex.IsMatch(code[from..i], @"^\s*\{")) return false; // a { } body is over
            }
            else if (c is ',' or ';' && depth == 0) return false;
        }
        return true;
    }

    /// <summary>Where the pattern before a => starts: after the arm before it, or the match's {.</summary>
    private static int ArmStart(string code, int arrow, int least)
    {
        var depth = 0;
        for (var i = arrow - 1; i > least; i--)
        {
            var c = code[i];
            if (c is ')' or ']') depth++;
            else if (c == '}')
            {
                if (depth == 0 && !Regex.IsMatch(code[(i + 1)..arrow], @"^\s*(?:$|\||if\b|\))")) return i + 1; // the arm before's { }
                depth++;
            }
            else if (c is '(' or '[' or '{') { if (depth-- == 0) return i + 1; }
            else if (c is ',' or ';' && depth == 0) return i + 1;
        }
        return least;
    }
}
