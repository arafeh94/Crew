using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crew.Core.AppChanges;

/// <summary>What the agent does to Crew's own code: heal it (fix what Crew's log shows, or a problem the user names) or build an idea.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AppChangeKind>))]
public enum AppChangeKind { Heal, Idea }

/// <summary>Where a change is: an agent round runs (<see cref="Working"/>, <see cref="Opening"/>), or it waits on the user.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AppChangePhase>))]
public enum AppChangePhase
{
    /// <summary>The agent is changing the code (the first round, or another after "not yet").</summary>
    Working,
    /// <summary>The change is built and committed: Restart installs it.</summary>
    Ready,
    /// <summary>Restart was clicked: the build is being installed, then Crew starts again.</summary>
    Installing,
    /// <summary>Crew runs the new build: does it work?</summary>
    Checking,
    /// <summary>The user said it works: the agent opens the pull request.</summary>
    Opening,
    /// <summary>The pull request is open.</summary>
    Done,
    /// <summary>Self heal found nothing worth fixing: no change, no pull request.</summary>
    Nothing,
    /// <summary>A round failed or was stopped (<see cref="AppChange.Error"/> says why): the user can try again.</summary>
    Stopped,
    /// <summary>The user dropped it.</summary>
    Dropped,
}

/// <summary>One round: what was asked and the agent's answer.</summary>
/// <param name="Pr">The "open a pull request" round.</param>
public sealed record AppChangeRound(string Request, string? Answer, bool Pr = false);

/// <summary>
/// Self heal or Idea! from the widget builder: an agent changes Crew's own code in a clone that is only for these
/// changes, on a branch of its own; Crew restarts on the build, asks whether it works, then the agent opens a pull request.
/// </summary>
/// <param name="Request">What the user wrote: the idea, or for Self heal extra instructions or a problem to fix (may be empty).</param>
/// <param name="TaskId">The Relay task the rounds run in (continued round after round).</param>
/// <param name="Installed">Crew was restarted on this change's build at least once.</param>
public sealed record AppChange(
    string Id,
    AppChangeKind Kind,
    string Request,
    DateTimeOffset Created,
    AppChangePhase Phase,
    string Branch,
    string? TaskId = null,
    IReadOnlyList<AppChangeRound>? Rounds = null,
    string? PrUrl = null,
    string? Error = null,
    bool Installed = false)
{
    public IReadOnlyList<AppChangeRound> Rounds { get; init; } = Rounds ?? [];

    /// <summary>Still going: not finished (a pull request, nothing to fix) and not dropped.</summary>
    public bool Open => Phase is not (AppChangePhase.Done or AppChangePhase.Nothing or AppChangePhase.Dropped);

    /// <summary>An agent round runs now.</summary>
    public bool Busy => Phase is AppChangePhase.Working or AppChangePhase.Opening;

    /// <summary>A short title: the request's first line cut at 60 characters, or what Self heal does without one.</summary>
    public string Title
    {
        get
        {
            var line = Request.Trim().Split('\n')[0].Trim();
            if (line.Length == 0) return Kind == AppChangeKind.Heal ? "Fix what Crew's log shows" : "An idea";
            return line.Length <= 60 ? line : line[..57].TrimEnd() + "…";
        }
    }
}

/// <summary>Changes, one JSON file each in a folder (Crew's LocalState\app-changes).</summary>
public sealed class AppChangeStore(string dir)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();

    /// <summary>A change was saved (on the saving thread): the one place a change shows.</summary>
    public event Action<AppChange>? Saved;

    /// <summary>A new change, saved, in <see cref="AppChangePhase.Working"/>, on a branch of its own.</summary>
    public AppChange Create(AppChangeKind kind, string request, DateTimeOffset now)
    {
        var id = now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];
        var change = new AppChange(id, kind, request.Trim(), now, AppChangePhase.Working, BranchFor(kind, request, id));
        Put(change);
        return change;
    }

    public AppChange? Get(string id)
    {
        var path = PathOf(id);
        lock (_gate)
        {
            if (!File.Exists(path)) return null;
            try { return JsonSerializer.Deserialize<AppChange>(File.ReadAllText(path), Json); }
            catch (Exception ex) when (ex is JsonException or IOException) { return null; }
        }
    }

    public void Put(AppChange change)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(dir);
            var path = PathOf(change.Id);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(change, Json));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        Saved?.Invoke(change);
    }

    /// <summary>Every change, newest first.</summary>
    public IReadOnlyList<AppChange> All()
    {
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.json").Select(f => Get(Path.GetFileNameWithoutExtension(f)))
            .OfType<AppChange>().OrderByDescending(c => c.Created).ToList();
    }

    /// <summary>The change still going, if any: the newest open one. Changes share one clone, so one runs at a time.</summary>
    public AppChange? Active() => All().FirstOrDefault(c => c.Open);

    /// <summary>crew-heal/ or crew-idea/, a few words of the request made safe for git, then the id's tail so it is unique.</summary>
    public static string BranchFor(AppChangeKind kind, string request, string id)
    {
        var words = new string(request.ToLowerInvariant().Select(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(5);
        var slug = string.Join('-', words);
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        if (slug.Length == 0 && kind == AppChangeKind.Heal) slug = "log";
        var tail = id[^4..];
        return (kind == AppChangeKind.Heal ? "crew-heal/" : "crew-idea/") + (slug.Length > 0 ? slug + "-" + tail : tail);
    }

    private string PathOf(string id) => Path.Combine(dir, id + ".json");
}
