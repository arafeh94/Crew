using Crew.Core.Runs;

namespace Crew.Core.Projects;

/// <summary>A variable as an environment editor holds it: the name its secret value is kept under now, and a secret value typed (not kept yet).</summary>
public sealed class VariableEdit
{
    public required ProjectVariable Var { get; init; }
    /// <summary>The name its value is kept under in the credential locker now (null: none kept).</summary>
    public string? Kept { get; set; }
    /// <summary>A secret value typed, not kept yet.</summary>
    public string? Typed { get; set; }
    /// <summary>
    /// A renamed secret's value, read from its old name by a Save and held until it is written under the new one: a
    /// Save tried again uses it rather than read a name another move may have written meanwhile.
    /// </summary>
    public string? Moving { get; set; }
}

/// <summary>
/// Secret project variables' values in the credential locker (<see cref="RunConfigStore.ProjectSecret"/>), kept the way
/// Project settings' variables say at Save. A name is one in any case, as Windows' environment and the locker take it:
/// TOKEN and token are the same variable, and renaming token to TOKEN keeps its value.
/// </summary>
public static class ProjectSecrets
{
    /// <summary>How variable names compare: in any case.</summary>
    public static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>A name two variables share, in any case (null: none). Empty names don't count.</summary>
    public static string? Twice(IEnumerable<string> names) =>
        names.Select(n => n.Trim()).Where(n => n.Length > 0).GroupBy(n => n, Names).FirstOrDefault(g => g.Count() > 1)?.Key;

    /// <summary>
    /// Keeps the secret values as <paramref name="rows"/> say: a renamed one's value moves to its new name (not when only
    /// its case changed: the locker answers to either), a typed one is kept under its name, and a name no secret answers
    /// to any more (removed, unlocked, renamed away) is removed. <paramref name="gone"/> holds names to remove that no row
    /// knows (a removed row's, the ones saved before); the rows' own old names join it. Each step counts as done the
    /// moment it is (the row's Kept is its name, Typed null; a removed name leaves <paramref name="gone"/>), so a Save
    /// that fails part way and is tried again does only what's left, and never removes a value it moved. A row's Kept
    /// always names where its value is in the locker: no name is written while a value still to move is under it (two
    /// names swapped park one value under a spare name first), so a write failing anywhere loses nothing.
    /// </summary>
    public static void Keep(RunConfigStore store, string repo, IReadOnlyList<VariableEdit> rows, ISet<string> gone)
    {
        foreach (var r in rows) if (r.Kept is { } k) gone.Add(k);
        var secret = rows.Where(r => r.Var.Secret && r.Var.Name.Trim().Length > 0).ToList();
        foreach (var r in rows.Where(r => r.Typed is not null || !secret.Contains(r) || r.Kept is null || Names.Equals(r.Kept, r.Var.Name.Trim())))
            r.Moving = null; // not moving (any more)

        // 1. Renamed ones move. Every value is read before any is written (two names swapped each get the other's), and
        // before a typed one is (TOKEN typed while token, renamed away, still holds the old value); a value read once
        // stays on its row until it is written.
        var moving = secret.Where(r => r.Typed is null && r.Kept is { } k && !Names.Equals(k, r.Var.Name.Trim())).ToList();
        foreach (var r in moving.Where(r => r.Moving is null).ToList())
        {
            r.Moving = store.ProjectSecret(repo, r.Kept!);
            if (r.Moving is not null) continue;
            r.Kept = null; // nothing kept under the old name: nothing to move
            moving.Remove(r);
        }
        while (moving.Count > 0)
        {
            // One whose new name no other still to move is under; none (a cycle: A↔B): park one value aside first.
            var free = moving.FirstOrDefault(r => !moving.Any(o => o != r && Names.Equals(o.Kept, r.Var.Name.Trim())));
            if (free is null)
            {
                var park = moving[0];
                var spare = Spare(park.Kept!, rows);
                gone.Add(spare); // removed at the end, or by the next Save if this one stops before
                store.SetProjectSecret(repo, spare, park.Moving);
                park.Kept = spare;
                continue;
            }
            store.SetProjectSecret(repo, free.Var.Name, free.Moving);
            free.Kept = free.Var.Name.Trim();
            free.Moving = null;
            moving.Remove(free);
        }

        // 2. Typed ones.
        foreach (var r in secret.Where(r => r.Typed is not null))
        {
            store.SetProjectSecret(repo, r.Var.Name, r.Typed);
            r.Kept = r.Var.Name.Trim();
            r.Typed = null;
        }
        foreach (var r in secret.Where(r => r.Kept is { } k && Names.Equals(k, r.Var.Name.Trim()))) r.Kept = r.Var.Name.Trim();

        // A secret with nothing typed or moved whose name the locker still holds (removed, then added again): runs get
        // that value, so the row shows it as kept.
        foreach (var r in secret.Where(r => r.Kept is null && r.Typed is null))
            if (store.ProjectSecret(repo, r.Var.Name) is not null) r.Kept = r.Var.Name.Trim();

        // 3. Names no secret answers to.
        var keep = secret.Select(r => r.Var.Name.Trim()).ToHashSet(Names);
        foreach (var old in gone.ToList())
        {
            if (!keep.Contains(old)) store.SetProjectSecret(repo, old, null);
            gone.Remove(old);
        }
        foreach (var r in rows.Where(r => !secret.Contains(r))) r.Kept = null;
    }

    /// <summary>A name for a value parked while names swap: its old name with ".moving", one no row has or keeps.</summary>
    private static string Spare(string name, IReadOnlyList<VariableEdit> rows)
    {
        for (var i = 1; ; i++)
        {
            var spare = i == 1 ? name + ".moving" : $"{name}.moving{i}";
            if (!rows.Any(r => Names.Equals(r.Var.Name.Trim(), spare) || Names.Equals(r.Kept, spare))) return spare;
        }
    }
}
