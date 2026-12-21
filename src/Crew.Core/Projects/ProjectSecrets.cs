using System.Text.RegularExpressions;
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
/// A Project settings Save not finished yet, in run-configs.json beside the settings it saved (<see cref="RepoRuns.SecretSave"/>):
/// names only, never a value. Written with the settings, kept up to date after each step in the locker, removed once
/// every value is where the settings say.
/// </summary>
public sealed class SecretSave
{
    /// <summary>Each secret variable's name → the name its value is under in the locker now (null: none).</summary>
    public Dictionary<string, string?> Kept { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Names still to take out of the locker (removed, unlocked or renamed away; a value parked aside).</summary>
    public List<string> Gone { get; set; } = [];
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
    /// <param name="noted">After each step in the locker (and before a value is parked), so a caller can note where
    /// every value is (<see cref="Save"/>); what it throws stops the Save there.</param>
    public static void Keep(RunConfigStore store, string repo, IReadOnlyList<VariableEdit> rows, ISet<string> gone, Action? noted = null)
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
                noted?.Invoke(); // known before anything is under it
                store.SetProjectSecret(repo, spare, park.Moving);
                park.Kept = spare;
                noted?.Invoke();
                continue;
            }
            store.SetProjectSecret(repo, free.Var.Name, free.Moving);
            free.Kept = free.Var.Name.Trim();
            free.Moving = null;
            moving.Remove(free);
            noted?.Invoke();
        }

        // 2. Typed ones.
        foreach (var r in secret.Where(r => r.Typed is not null))
        {
            store.SetProjectSecret(repo, r.Var.Name, r.Typed);
            r.Kept = r.Var.Name.Trim();
            r.Typed = null;
            noted?.Invoke();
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
            if (keep.Contains(old))
            {
                gone.Remove(old);
                continue;
            }
            store.SetProjectSecret(repo, old, null);
            gone.Remove(old);
            noted?.Invoke();
        }
        foreach (var r in rows.Where(r => !secret.Contains(r))) r.Kept = null;
    }

    /// <summary>
    /// What a Save cut short would need to be finished, names only: each secret row's name → its Kept, and the names
    /// to remove (<paramref name="gone"/>, with the old names of rows no longer secret).
    /// </summary>
    public static SecretSave Journal(IEnumerable<VariableEdit> rows, IEnumerable<string> gone)
    {
        var j = new SecretSave();
        var drop = new HashSet<string>(Names);
        foreach (var r in rows)
        {
            var name = r.Var.Name.Trim();
            if (r.Var.Secret && name.Length > 0) j.Kept[name] = r.Kept;
            else if (r.Kept is { } k) drop.Add(k);
        }
        drop.UnionWith(gone);
        j.Gone = [.. drop.Order(Names)];
        return j;
    }

    /// <summary>
    /// The secrets' part of a Project settings Save, after the settings and <see cref="Journal"/> are written together
    /// (<see cref="RepoRuns.SecretSave"/>): <see cref="Keep"/>, with the journal written again after each step, so a
    /// Save cut short (the tab closed after a failure, Crew stopped) leaves the file saying where every value is.
    /// Cleared once all is done. Throws what the locker throws, or <see cref="IOException"/> when the file can't be
    /// written (nothing more is changed then).
    /// </summary>
    public static void Save(RunConfigStore store, string repo, IReadOnlyList<VariableEdit> rows, ISet<string> gone)
    {
        var runs = store.For(repo);
        Keep(store, repo, rows, gone, () =>
        {
            runs.SecretSave = Journal(rows, gone);
            if (!store.Save(repo)) throw new IOException("Couldn't save the project settings");
        });
        runs.SecretSave = null;
        store.Save(repo); // not written: the next open finishes a Save with nothing left to do
    }

    /// <summary>
    /// The rows for the saved <paramref name="variables"/>, and the names still to remove: a secret's Kept from an
    /// unfinished Save's journal (where its value is now), else its own name.
    /// </summary>
    public static (List<VariableEdit> Rows, HashSet<string> Gone) Rows(RunConfigStore store, string repo, IEnumerable<ProjectVariable> variables)
    {
        var journal = store.For(repo).SecretSave;
        var rows = variables.Select(v => new VariableEdit
        {
            Var = v,
            Kept = !v.Secret ? null : journal is not null && journal.Kept.TryGetValue(v.Name.Trim(), out var at) ? at : v.Name.Trim(),
        }).ToList();
        return (rows, new HashSet<string>(journal?.Gone ?? [], Names));
    }

    /// <summary>A Save cut short (its journal still in the file) is finished: what <see cref="Save"/> throws, when it can't be yet.</summary>
    public static bool Finish(RunConfigStore store, string repo, IReadOnlyList<VariableEdit> rows, ISet<string> gone)
    {
        if (store.For(repo).SecretSave is null) return false;
        Save(store, repo, rows, gone);
        return true;
    }

    /// <summary>
    /// A secret project variable's value for a run: where an unfinished Save's journal says it is now (its moves not all
    /// done, the settings already naming it), else under its own name. Null: none kept.
    /// </summary>
    public static string? Value(RunConfigStore store, string repo, string name)
    {
        if (store.For(repo).SecretSave is not { } journal || !journal.Kept.TryGetValue(name.Trim(), out var at)) return store.ProjectSecret(repo, name);
        return at is null ? null : store.ProjectSecret(repo, at);
    }

    /// <summary>Names a value parked aside while names swapped has (<see cref="Spare"/>): its old name with ".moving".</summary>
    private static readonly Regex Parked = new(@"\.moving\d*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The names <see cref="Sweep"/> leaves: the rows' names and Kept, and what an unfinished Save's journal names.</summary>
    public static HashSet<string> InUse(IEnumerable<VariableEdit> rows, SecretSave? journal)
    {
        var used = new HashSet<string>(Names);
        foreach (var r in rows)
        {
            used.Add(r.Var.Name.Trim());
            if (r.Kept is { } k) used.Add(k);
        }
        if (journal is not null) used.UnionWith(journal.Kept.Values.OfType<string>());
        return used;
    }

    /// <summary>
    /// Values parked aside by a Save that never finished and that nothing refers to any more (a name ending ".moving",
    /// not in <paramref name="used"/>): taken out of the locker. The number removed.
    /// </summary>
    public static int Sweep(RunConfigStore store, string repo, ISet<string> used)
    {
        var stranded = store.ProjectSecretNames(repo).Where(n => Parked.IsMatch(n) && !used.Contains(n)).ToList();
        foreach (var n in stranded) store.SetProjectSecret(repo, n, null);
        return stranded.Count;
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
