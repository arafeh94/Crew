namespace Crew.Core.Git;

/// <summary>
/// The working tree's changed files as they were at one moment (status, size, last write): taken before and after Ask
/// Claude works in the checkout, so Crew can say which files the work changed, those already changed before included.
/// </summary>
public sealed class WorkSnapshot
{
    private readonly Dictionary<string, (string Status, long Size, DateTime Written)> _files = new(StringComparer.Ordinal);

    public static WorkSnapshot Of(string repo, IReadOnlyList<WorkChange> changes)
    {
        var s = new WorkSnapshot();
        foreach (var c in changes)
        {
            var full = Path.Combine(repo, c.Path.Replace('/', Path.DirectorySeparatorChar));
            var info = new FileInfo(full);
            s._files[c.Path] = info.Exists ? (c.Status, info.Length, info.LastWriteTimeUtc) : (c.Status, -1, default);
        }
        return s;
    }

    /// <summary>To keep it: a file a line.</summary>
    public IReadOnlyList<string> Lines() => [.. _files.Select(f => $"{f.Value.Status}|{f.Value.Size}|{f.Value.Written.Ticks}|{f.Key}")];

    /// <summary>Back from <see cref="Lines"/>.</summary>
    public static WorkSnapshot From(IEnumerable<string> lines)
    {
        var s = new WorkSnapshot();
        foreach (var bits in lines.Select(l => l.Split('|', 4)))
            if (bits.Length == 4 && long.TryParse(bits[1], out var size) && long.TryParse(bits[2], out var ticks))
                s._files[bits[3]] = (bits[0], size, new DateTime(ticks, ticks == 0 ? DateTimeKind.Unspecified : DateTimeKind.Utc));
        return s;
    }

    /// <summary>The files that changed between two snapshots: new to the list, gone from it, or written since. Sorted.</summary>
    public static IReadOnlyList<string> Changed(WorkSnapshot before, WorkSnapshot after) =>
        after._files.Where(a => !before._files.TryGetValue(a.Key, out var b) || b != a.Value).Select(a => a.Key)
            .Concat(before._files.Keys.Where(k => !after._files.ContainsKey(k)))
            .Distinct().Order(StringComparer.Ordinal).ToList();
}
