using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// A file's own editing rules, from its .editorconfig files: null for a property none of them sets (or one set to
/// "unset"). <see cref="IndentStyle"/> "space" or "tab"; <see cref="EndOfLine"/> "lf", "crlf" or "cr";
/// <see cref="Charset"/> "utf-8", "utf-8-bom", "latin1", "utf-16le" or "utf-16be"; <see cref="MaxLineLength"/> the
/// ruler's column.
/// </summary>
public sealed record EditorRules(
    string? IndentStyle = null,
    int? IndentSize = null,
    int? TabWidth = null,
    string? EndOfLine = null,
    string? Charset = null,
    bool? TrimTrailingWhitespace = null,
    bool? InsertFinalNewline = null,
    int? MaxLineLength = null)
{
    public static readonly EditorRules None = new();

    public bool IsEmpty => this == None;
}

/// <summary>
/// .editorconfig, as editors read it (editorconfig.org): the files from the edited file's folder up to the drive's root
/// (stopping after one that says root = true), the nearer one winning, and in each file the later section winning.
/// Sections are globs: <c>*</c> any name part, <c>**</c> any path, <c>?</c> one character, <c>[abc]</c> /
/// <c>[!abc]</c>, <c>{a,b}</c>, <c>{1..9}</c>; one with no "/" matches the file's name in any folder below.
/// </summary>
public static class EditorConfig
{
    public const string FileName = ".editorconfig";

    /// <summary>
    /// The rules for <paramref name="rel"/> (from the repo's top, "/" or "\") in <paramref name="repo"/>.
    /// <paramref name="read"/> reads a .editorconfig (null when there's none at that path).
    /// </summary>
    public static EditorRules For(string repo, string rel, Func<string, string?> read)
    {
        var full = Path.GetFullPath(Path.Combine(repo, rel.Replace('/', Path.DirectorySeparatorChar)));
        var found = new List<(string Dir, string Text)>();
        for (var dir = Path.GetDirectoryName(full); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            if (read(Path.Combine(dir, FileName)) is not { } text) continue;
            found.Add((dir, text));
            if (IsRoot(text)) break;
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = found.Count - 1; i >= 0; i--) // the farthest first: the nearer file's values go over its
        {
            var (dir, text) = found[i];
            var path = Path.GetRelativePath(dir, full).Replace('\\', '/');
            foreach (var (glob, props) in Sections(text))
            {
                if (glob is null || !Matches(glob, path)) continue;
                foreach (var (k, v) in props) values[k] = v;
            }
        }
        return Rules(values);
    }

    /// <summary>A file's encoding for its charset (null: not one Crew knows, or none set).</summary>
    public static Encoding? EncodingOf(string? charset) => charset switch
    {
        "utf-8" => new UTF8Encoding(false),
        "utf-8-bom" => new UTF8Encoding(true),
        "latin1" => Encoding.Latin1,
        "utf-16le" => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
        "utf-16be" => new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
        _ => null,
    };

    private static bool IsRoot(string text)
    {
        foreach (var line in Lines(text))
        {
            if (line.StartsWith('[')) return false; // root is said before any section
            if (Property(line) is ("root", var v)) return v == "true";
        }
        return false;
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#' && l[0] != ';');

    private static (string Key, string Value)? Property(string line)
    {
        var eq = line.IndexOf('=');
        if (eq <= 0) return null;
        var key = line[..eq].Trim().ToLowerInvariant();
        var value = line[(eq + 1)..].Trim();
        // An inline comment: " #" or " ;" after the value (as the current spec allows).
        var cut = Regex.Match(value, @"\s[#;]");
        if (cut.Success) value = value[..cut.Index].TrimEnd();
        return (key, value.ToLowerInvariant());
    }

    /// <summary>
    /// A section's header: [glob], with a comment after it if any ([*.md] # docs). The glob holds no unescaped # or ;
    /// (as editorconfig's own parser reads it).
    /// </summary>
    private static readonly Regex Header = new(@"^\[((?:[^#;]|\\#|\\;)+)\]\s*(?:[#;].*)?$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Each section's glob and its properties, in the file's order (what comes before the first section is left out). A
    /// line that starts like a header but isn't one starts a section with no glob (null), which takes no file: the
    /// properties under it don't land in the section above.
    /// </summary>
    private static List<(string? Glob, List<(string, string)> Props)> Sections(string text)
    {
        var sections = new List<(string?, List<(string, string)>)>();
        List<(string, string)>? current = null;
        foreach (var line in Lines(text))
        {
            if (line.StartsWith('['))
            {
                current = [];
                sections.Add((Header.Match(line) is { Success: true } m ? m.Groups[1].Value : null, current));
            }
            else if (current is not null && Property(line) is { } p) current.Add(p);
        }
        return sections;
    }

    private static EditorRules Rules(Dictionary<string, string> v)
    {
        string? Get(string key) => v.TryGetValue(key, out var x) && x != "unset" ? x : null;
        int? Number(string key) => int.TryParse(Get(key), out var n) && n > 0 ? n : null;
        bool? Flag(string key) => Get(key) switch { "true" => true, "false" => false, _ => null };
        var style = Get("indent_style") is "space" or "tab" ? Get("indent_style") : null;
        var tabWidth = Number("tab_width");
        var size = Get("indent_size") == "tab" ? tabWidth : Number("indent_size"); // "tab": as wide as a tab
        tabWidth ??= Number("indent_size"); // tab_width follows indent_size when it isn't set
        return new EditorRules(
            IndentStyle: style,
            IndentSize: size,
            TabWidth: tabWidth,
            EndOfLine: Get("end_of_line") is "lf" or "crlf" or "cr" ? Get("end_of_line") : null,
            Charset: Get("charset") is "utf-8" or "utf-8-bom" or "latin1" or "utf-16le" or "utf-16be" ? Get("charset") : null,
            TrimTrailingWhitespace: Flag("trim_trailing_whitespace"),
            InsertFinalNewline: Flag("insert_final_newline"),
            MaxLineLength: Number("max_line_length"));
    }

    // ---- globs ------------------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, Regex?> Globs = new(StringComparer.Ordinal);

    /// <summary>Whether a section's glob takes the file at <paramref name="path"/> (relative to the .editorconfig's folder, "/").</summary>
    public static bool Matches(string glob, string path)
    {
        Regex? rx;
        lock (Globs)
        {
            if (!Globs.TryGetValue(glob, out rx))
            {
                try
                {
                    var slash = glob.Contains('/');
                    var body = Translate(glob.StartsWith('/') ? glob[1..] : glob);
                    rx = new Regex((slash ? "^" : "^(?:.*/)?") + body + "$", RegexOptions.CultureInvariant);
                }
                catch (ArgumentException) { rx = null; } // a glob that makes no sense takes nothing
                Globs[glob] = rx;
            }
        }
        return rx?.IsMatch(path) == true;
    }

    private static string Translate(string glob)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            switch (c)
            {
                case '\\' when i + 1 < glob.Length:
                    sb.Append(Regex.Escape(glob[++i].ToString()));
                    break;
                case '*' when i + 1 < glob.Length && glob[i + 1] == '*':
                    i++;
                    if (i + 1 < glob.Length && glob[i + 1] == '/') { i++; sb.Append("(?:.*/)?"); } // **/ also takes no folder
                    else sb.Append(".*");
                    break;
                case '*':
                    sb.Append("[^/]*");
                    break;
                case '?':
                    sb.Append("[^/]");
                    break;
                case '[':
                {
                    var end = glob.IndexOf(']', i + 1);
                    if (end < 0) { sb.Append(@"\["); break; }
                    var set = glob[(i + 1)..end];
                    var not = set.StartsWith('!');
                    if (not) set = set[1..];
                    sb.Append('[').Append(not ? "^" : "").Append(set.Replace(@"\", @"\\").Replace("[", @"\[")).Append(']');
                    i = end;
                    break;
                }
                case '{':
                {
                    var end = Closing(glob, i);
                    if (end < 0) { sb.Append(@"\{"); break; }
                    var inner = glob[(i + 1)..end];
                    var range = Regex.Match(inner, @"^([+-]?\d+)\.\.([+-]?\d+)$");
                    if (range.Success) sb.Append(Numbers(int.Parse(range.Groups[1].Value), int.Parse(range.Groups[2].Value)));
                    else if (TopLevel(inner) is { Count: > 1 } parts) sb.Append("(?:").Append(string.Join('|', parts.Select(Translate))).Append(')');
                    else sb.Append(@"\{").Append(Translate(inner)).Append(@"\}"); // {single}: as written
                    i = end;
                    break;
                }
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>The } that closes the { at <paramref name="open"/> (-1: none).</summary>
    private static int Closing(string s, int open)
    {
        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            if (s[i] == '\\') { i++; continue; }
            if (s[i] == '{') depth++;
            else if (s[i] == '}' && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>The comma-separated parts of a brace's inside, not splitting inside nested braces.</summary>
    private static List<string> TopLevel(string s)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\') { i++; continue; }
            if (s[i] == '{') depth++;
            else if (s[i] == '}') depth--;
            else if (s[i] == ',' && depth == 0) { parts.Add(s[start..i]); start = i + 1; }
        }
        parts.Add(s[start..]);
        return parts;
    }

    /// <summary>{n..m}: the whole numbers from n to m (a long range: any whole number).</summary>
    private static string Numbers(int a, int b)
    {
        var (lo, hi) = a <= b ? (a, b) : (b, a);
        if (hi - lo > 1000) return @"[+-]?\d+";
        return "(?:" + string.Join('|', Enumerable.Range(lo, hi - lo + 1).Select(n => Regex.Escape(n.ToString()))) + ")";
    }
}
