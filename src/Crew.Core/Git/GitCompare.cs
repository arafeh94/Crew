using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.Core.Git;

/// <summary>
/// Compare (spec 3): one request on two or three models at once. In Auto each makes the change in a worktree of its own
/// and nothing lands until one is picked; read only, each answers. The cards of one compare share a group id, kept in
/// their turns (<see cref="PlanOf"/>) so they stay together after Crew restarts.
/// </summary>
public static class GitCompare
{
    public const int Least = 2, Most = 3;

    /// <summary>The settings that ask <paramref name="model"/> alone: no other model to fall back on, or it isn't a comparison.</summary>
    public static CrewSettings Only(CrewSettings s, ModelRef model)
    {
        var copy = JsonSerializer.Deserialize<CrewSettings>(JsonSerializer.Serialize(s, SettingsStore.Json), SettingsStore.Json)!;
        copy.AiChain = [model];
        copy.AiFallbackToAuto = false;
        copy.SetJobModel(AiJob.Git, model);
        return copy;
    }

    /// <summary>A model as a card names it: the model, else its provider.</summary>
    public static string Label(ModelRef m) => m.Model ?? m.Provider ?? "Relay default";

    /// <summary>A model's own branch for the change: the plan's, with the model's name after it (claude/cache-modules-opus-5-6).</summary>
    public static string BranchFor(string branch, ModelRef m, IReadOnlyCollection<string> taken)
    {
        var model = Label(m).ToLowerInvariant().Replace('/', '-').Replace('.', '-');
        foreach (var lead in new[] { "claude-", "openai-", "opencode-" })
            if (model.StartsWith(lead) && model.Length > lead.Length + 2) { model = model[lead.Length..]; break; }
        var stem = branch.StartsWith(GitAgent.Prefix) ? branch[GitAgent.Prefix.Length..] : branch;
        if (stem.Length > 30) stem = stem[..30].TrimEnd('-', '/', '.');
        return GitAgent.BranchName($"{stem}-{model}", taken);
    }

    /// <summary>
    /// A change turn's facts: its message, note, branch it lands on, commit and outcome; a compare's card also its group,
    /// model and own branch.
    /// </summary>
    public static IReadOnlyList<string> PlanOf(string message, string note, string from, string hash, string outcome, Member? member = null) =>
        member is { } m ? [message, note, from, hash, outcome, m.Group, m.Model, m.Branch] : [message, note, from, hash, outcome];

    /// <summary>The compare a change turn belongs to, if any.</summary>
    public static Member? MemberOf(IReadOnlyList<string>? plan) =>
        plan is [_, _, _, _, _, { Length: > 0 } group, var model, var branch, ..] ? new Member(group, model, branch) : null;

    /// <summary>A card's place in a compare: its group, its model (<see cref="ModelRef.Id"/>) and its worktree's branch.</summary>
    public sealed record Member(string Group, string Model, string Branch);

    /// <summary>A model id ("provider/model") back as a model.</summary>
    public static ModelRef ModelOf(string id)
    {
        var at = id.IndexOf('/');
        return at < 0 ? new ModelRef(id.Length == 0 ? null : id, null) : new ModelRef(id[..at], id[(at + 1)..]);
    }
}

/// <summary>
/// Compare's own memory, per repo (LocalState\git-compare.json): the models last compared there, and how often each
/// was picked of the compares it ran in ("picked 7 of 9"), so the model that wins on this code shows.
/// </summary>
public sealed class CompareStore(string path)
{
    private sealed class Repo
    {
        public List<string> Models { get; set; } = [];
        public Dictionary<string, int[]> Tally { get; set; } = []; // model id â†’ [runs, picks]
    }

    private Dictionary<string, Repo>? _repos;
    private readonly object _gate = new();

    private static string Key(string repo) => repo.TrimEnd('\\', '/').ToLowerInvariant();

    private Dictionary<string, Repo> Load()
    {
        if (_repos is not null) return _repos;
        try { _repos = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Repo>>(File.ReadAllText(path)) ?? [] : []; }
        catch (JsonException) { _repos = []; } // a broken file starts over
        return _repos;
    }

    private Repo Of(string repo)
    {
        var all = Load();
        return all.TryGetValue(Key(repo), out var r) ? r : all[Key(repo)] = new Repo();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_repos));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The models picked for Compare in this repo last time (model ids).</summary>
    public IReadOnlyList<string> Models(string repo)
    {
        lock (_gate) return [.. Of(repo).Models];
    }

    public void SetModels(string repo, IEnumerable<string> models)
    {
        lock (_gate)
        {
            Of(repo).Models = [.. models.Distinct().Take(GitCompare.Most)];
            Save();
        }
    }

    /// <summary>A compare ran these models in the repo.</summary>
    public void Ran(string repo, IEnumerable<string> models)
    {
        lock (_gate)
        {
            var tally = Of(repo).Tally;
            foreach (var m in models.Distinct()) tally[m] = tally.TryGetValue(m, out var t) ? [t[0] + 1, t[1]] : [1, 0];
            Save();
        }
    }

    /// <summary>The model whose change was picked.</summary>
    public void Picked(string repo, string model)
    {
        lock (_gate)
        {
            var tally = Of(repo).Tally;
            tally[model] = tally.TryGetValue(model, out var t) ? [Math.Max(t[0], t[1] + 1), t[1] + 1] : [1, 1];
            Save();
        }
    }

    /// <summary>What Compare's list says beside the model: "picked 7 of 9", or "new here" before its first compare.</summary>
    public string Note(string repo, string model)
    {
        lock (_gate)
            return Of(repo).Tally.TryGetValue(model, out var t) && t[0] > 0 ? $"picked {t[1]} of {t[0]}" : "new here";
    }
}
