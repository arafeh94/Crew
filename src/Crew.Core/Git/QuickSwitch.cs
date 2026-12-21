using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// The Git tab's quick switches: the four repositories or branches used most, shown as a 2x2 grid of initials where
/// the top bar's icon was (one click switches), and the order the pickers and Ctrl+P list them in.
/// </summary>
public static partial class QuickSwitch
{
    /// <summary>How many the grid holds.</summary>
    public const int GridSize = 4;

    /// <summary>
    /// Two letters for a name: a branch with a ticket key (INSTRUCT-988-…) the key's number's last two digits; two or
    /// more words (schools_backend, fix/tamm-cookies, myRepo) their first letters; one word its first two letters.
    /// </summary>
    public static string Initials(string name)
    {
        var last = name.TrimEnd('/', '\\');
        last = last[(Math.Max(last.LastIndexOf('/'), last.LastIndexOf('\\')) + 1)..];
        if (Ticket().Match(last) is { Success: true } t) return t.Groups[1].Value.Length >= 2 ? t.Groups[1].Value[^2..] : t.Groups[1].Value;
        var words = Words().Matches(Camel().Replace(last, "$1 $2")).Select(m => m.Value).Where(w => w.Length > 0).ToList();
        if (words.Count == 0) return last.Length == 0 ? "?" : last[..1].ToUpperInvariant();
        if (words.Count == 1)
        {
            var w = words[0];
            return w.Length == 1 ? w.ToUpperInvariant() : char.ToUpperInvariant(w[0]) + w[1..2].ToLowerInvariant();
        }
        return (words[0][..1] + words[1][..1]).ToUpperInvariant();
    }

    /// <summary>
    /// Names ranked by use: <paramref name="latestFirst"/> is every use, the newest first (repeats count); a use counts
    /// less the older it is, so a name used often lately leads.
    /// </summary>
    public static IReadOnlyList<string> Rank(IEnumerable<string> latestFirst)
    {
        var score = new Dictionary<string, double>(StringComparer.Ordinal);
        var first = new Dictionary<string, int>(StringComparer.Ordinal);
        var i = 0;
        foreach (var name in latestFirst)
        {
            if (string.IsNullOrEmpty(name)) continue;
            score[name] = score.GetValueOrDefault(name) + 1.0 / (1 + i / 15.0);
            first.TryAdd(name, i);
            i++;
        }
        return score.OrderByDescending(kv => kv.Value).ThenBy(kv => first[kv.Key]).Select(kv => kv.Key).ToList();
    }

    /// <summary>
    /// The grid's four: the ranked ones that still exist, in that order; the current one is always among them (in the
    /// last place when it ranks lower), and too few uses are filled up from <paramref name="others"/>.
    /// </summary>
    public static IReadOnlyList<string> Grid(IReadOnlyList<string> ranked, string current, Func<string, bool> exists, IEnumerable<string>? others = null)
    {
        var list = ranked.Where(exists).Distinct().Take(GridSize).ToList();
        foreach (var o in others ?? [])
        {
            if (list.Count >= GridSize) break;
            if (exists(o) && !list.Contains(o)) list.Add(o);
        }
        if (current.Length > 0 && exists(current) && !list.Contains(current))
        {
            if (list.Count >= GridSize) list[^1] = current;
            else list.Add(current);
        }
        return list;
    }

    /// <summary>Each branch switched to in a reflog (`git reflog --format=%gs`), the newest first, repeats kept.</summary>
    public static IReadOnlyList<string> BranchUses(string reflog)
    {
        const string Marker = "checkout: moving from ";
        var uses = new List<string>();
        foreach (var raw in reflog.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(Marker, StringComparison.Ordinal)) continue;
            var to = line.LastIndexOf(" to ", StringComparison.Ordinal);
            if (to < 0) continue;
            var name = line[(to + 4)..].Trim();
            if (name.Length > 0 && !HexOnly().IsMatch(name)) uses.Add(name);
        }
        return uses;
    }

    /// <summary>
    /// The repositories opened, newest first (repeats kept, the last 300), in a file of their own: one path a line.
    /// Ranked with <see cref="Rank"/> for the repository grid.
    /// </summary>
    public sealed class UseLog(string file)
    {
        public const int Kept = 300;

        public IReadOnlyList<string> Read()
        {
            try { return File.Exists(file) ? File.ReadAllLines(file).Where(l => l.Length > 0).ToList() : []; }
            catch (IOException) { return []; }
        }

        public void Add(string name)
        {
            if (name.Length == 0) return;
            try
            {
                var lines = Read().Take(Kept - 1).Prepend(name).ToList();
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllLines(file, lines);
            }
            catch (IOException) { } // the order just doesn't learn this one
            catch (UnauthorizedAccessException) { }
        }
    }

    [GeneratedRegex(@"^[A-Za-z]+-(\d+)")]
    private static partial Regex Ticket();

    [GeneratedRegex(@"[A-Za-z0-9]+")]
    private static partial Regex Words();

    [GeneratedRegex(@"([a-z0-9])([A-Z])")]
    private static partial Regex Camel();

    [GeneratedRegex(@"^[0-9a-f]{7,40}$")]
    private static partial Regex HexOnly();
}
