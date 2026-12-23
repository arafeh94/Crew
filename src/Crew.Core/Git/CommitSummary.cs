namespace Crew.Core.Git;

/// <summary>
/// The commit panel's summary before anything is typed: what the ticked files do, as an IDE writes it ("Update a.sql
/// and b.psu, add dev.sql"). Names stand alone (no folders); past a few, or past a line's length, the count says it.
/// </summary>
public static class CommitSummary
{
    /// <summary>The longest summary: a commit's first line should fit in git's one-line views.</summary>
    public const int MaxLength = 72;

    /// <summary>How many names one verb lists before it says a count ("update 4 files").</summary>
    private const int MaxNames = 3;

    public static string Default(IReadOnlyList<WorkChange> changes)
    {
        if (changes.Count == 0) return "";
        var groups = changes
            .GroupBy(Verb)
            .OrderBy(g => Array.IndexOf(Order, g.Key))
            .Select(g => (Verb: g.Key, Names: g.Select(Name).ToList()))
            .ToList();
        var named = Join(groups.Select(g => g.Verb + " " + Names(g.Names)));
        if (named.Length <= MaxLength) return Capital(named);
        var counted = Join(groups.Select(g => g.Verb + " " + Files(g.Names.Count)));
        return Capital(counted.Length <= MaxLength ? counted : "Update " + Files(changes.Count));
    }

    private static readonly string[] Order = ["update", "add", "rename", "delete"];

    private static string Verb(WorkChange c) => c.Untracked ? "add" : c.Status switch
    {
        "A" or "?" => "add",
        "D" => "delete",
        "R" => "rename",
        _ => "update",
    };

    private static string Name(WorkChange c) => c.Status == "R" && c.From is { } from
        ? $"{Leaf(from)} to {Leaf(c.Path)}"
        : Leaf(c.Path);

    private static string Leaf(string path)
    {
        var p = path.Replace('\\', '/').TrimEnd('/');
        var at = p.LastIndexOf('/');
        return at < 0 ? p : p[(at + 1)..];
    }

    private static string Names(IReadOnlyList<string> names) =>
        names.Count > MaxNames ? Files(names.Count)
        : names.Count == 1 ? names[0]
        : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

    private static string Files(int n) => n == 1 ? "1 file" : $"{n} files";

    private static string Join(IEnumerable<string> parts) => string.Join(", ", parts);

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
