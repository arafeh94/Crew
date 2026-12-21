using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Runs;

/// <summary>
/// A .env file's variables, as python-dotenv and docker compose read them: KEY=value lines ("export " allowed),
/// # comments, 'single' (as written) or "double" quotes (\n escapes, may span lines), and ${OTHER} or
/// ${OTHER:-default} filled from the variables above it.
/// </summary>
public static partial class EnvFile
{
    [GeneratedRegex(@"^(?:export\s+)?(?<key>[A-Za-z_][A-Za-z0-9_.\-]*)\s*=\s*(?<rest>.*)$")]
    private static partial Regex Line();

    [GeneratedRegex(@"\$\{(?<name>[A-Za-z_][A-Za-z0-9_]*)(?::?-(?<def>[^}]*))?\}")]
    private static partial Regex Reference();

    /// <summary>The file's variables in order (a later one wins). <paramref name="outer"/> fills references the file doesn't define.</summary>
    public static Dictionary<string, string> Parse(string text, IReadOnlyDictionary<string, string>? outer = null)
    {
        var vars = new Dictionary<string, string>(StringComparer.Ordinal);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var m = Line().Match(lines[i].Trim());
            if (!m.Success) continue;
            var key = m.Groups["key"].Value;
            var rest = m.Groups["rest"].Value;
            string value;
            if (rest.StartsWith('\''))
            {
                var end = rest.IndexOf('\'', 1);
                value = end > 0 ? rest[1..end] : rest[1..];
            }
            else if (rest.StartsWith('"'))
            {
                // Up to the closing quote, across lines if need be.
                var sb = new StringBuilder();
                var body = rest[1..];
                while (true)
                {
                    var end = ClosingQuote(body);
                    if (end >= 0) { sb.Append(body[..end]); break; }
                    sb.Append(body);
                    if (++i >= lines.Length) break;
                    sb.Append('\n');
                    body = lines[i];
                }
                value = Fill(Unescape(sb.ToString()), vars, outer);
            }
            else
            {
                var hash = rest.IndexOf(" #", StringComparison.Ordinal);
                value = Fill((hash >= 0 ? rest[..hash] : rest).Trim(), vars, outer);
            }
            vars[key] = value;
        }
        return vars;
    }

    private static int ClosingQuote(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\') { i++; continue; }
            if (s[i] == '"') return i;
        }
        return -1;
    }

    /// <summary>A double-quoted value's escapes, in one pass from the left: "ab\\ncd" is ab, a backslash, then ncd.</summary>
    private static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { sb.Append(s[i]); continue; }
            var c = s[++i];
            sb.Append(c switch
            {
                'n' => "\n",
                'r' => "\r",
                't' => "\t",
                '"' => "\"",
                '\\' => "\\",
                _ => "\\" + c, // not an escape: kept as written
            });
        }
        return sb.ToString();
    }

    /// <summary>${NAME} and ${NAME:-default} from the variables known so far (then <paramref name="outer"/>); a bare $ stays (a password's).</summary>
    public static string Fill(string value, IReadOnlyDictionary<string, string> vars, IReadOnlyDictionary<string, string>? outer = null) =>
        !value.Contains('$') ? value : Reference().Replace(value, m =>
        {
            var name = m.Groups["name"].Value;
            var found = vars.TryGetValue(name, out var v) ? v : outer?.GetValueOrDefault(name);
            return !string.IsNullOrEmpty(found) ? found : m.Groups["def"].Success ? m.Groups["def"].Value : "";
        });

    /// <summary>
    /// Windows' environment as Crew's process has it (PATH, USERPROFILE …), names in any case as Windows takes them: what
    /// ${NAME} in a run's or a terminal's variables falls back on, so PATH=${PATH};C:\tools adds to PATH.
    /// </summary>
    public static Dictionary<string, string> Process()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string k && e.Value is string v) env[k] = v;
        return env;
    }

    /// <summary>What ${NAME} reads while variables are added in order: <paramref name="outer"/> (Windows'), then each one set (a copy, any case).</summary>
    public static Dictionary<string, string> Known(IReadOnlyDictionary<string, string>? outer)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in outer ?? new Dictionary<string, string>()) known[k] = v;
        return known;
    }
}
