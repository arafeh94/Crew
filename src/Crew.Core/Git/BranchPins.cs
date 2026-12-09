using Crew.Core.Settings;

namespace Crew.Core.Git;

/// <summary>
/// The Git tab's pinned branches, per repo (<see cref="CrewSettings.PinnedBranches"/>): they sit at the top of the
/// branch list, in the order they were pinned, with no mark of their own.
/// </summary>
public static class BranchPins
{
    /// <summary>A repo folder as the settings key: full path, no trailing separator, case ignored.</summary>
    public static string Key(string repo) =>
        Path.GetFullPath(repo).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();

    /// <summary>The repo's pinned branches, in pin order.</summary>
    public static IReadOnlyList<string> Of(CrewSettings s, string repo) =>
        s.PinnedBranches.TryGetValue(Key(repo), out var pins) ? pins : [];

    /// <summary>Pins (added last, in the order given) or unpins the branches; a repo left with none drops out.</summary>
    public static void Set(CrewSettings s, string repo, IEnumerable<string> names, bool pin)
    {
        var key = Key(repo);
        var pins = s.PinnedBranches.TryGetValue(key, out var held) ? held.Distinct().ToList() : [];
        foreach (var name in names)
        {
            pins.Remove(name);
            if (pin) pins.Add(name);
        }
        if (pins.Count == 0) s.PinnedBranches.Remove(key);
        else s.PinnedBranches[key] = pins;
    }

    /// <summary>The branches with the pinned ones first (in pin order), then the rest as they were.</summary>
    public static IReadOnlyList<LocalBranch> Order(IReadOnlyList<LocalBranch> branches, IReadOnlyList<string> pins)
    {
        if (pins.Count == 0) return branches;
        var rank = new Dictionary<string, int>();
        foreach (var p in pins) rank.TryAdd(p, rank.Count);
        var pinned = branches.Where(b => rank.ContainsKey(b.Name)).OrderBy(b => rank[b.Name]);
        return [.. pinned, .. branches.Where(b => !rank.ContainsKey(b.Name))];
    }
}
