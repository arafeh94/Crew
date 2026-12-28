namespace Crew.Core.Ai;

/// <summary>One of the agents a model started for a part of its work: what it's called, what it does and what it reported.</summary>
public sealed class AgentRun(string id, string title, DateTimeOffset started)
{
    public string Id { get; } = id;
    public string Title { get; } = title;
    /// <summary>A named agent's name, role and model (<see cref="NamedAgent"/>); null for one of the CLI's own.</summary>
    public string? Name { get; internal init; }
    public string? Role { get; internal init; }
    public string? Model { get; internal init; }
    public DateTimeOffset Started { get; } = started;
    /// <summary>The Relay task it works as, and the turns of it that are its part (0: up to now).</summary>
    public string? Task { get; internal set; }
    public long Turn { get; internal set; }
    public long LastTurn { get; internal set; }
    /// <summary>The permission it waits for.</summary>
    public RelayQuestion? Asks { get; internal set; }
    public List<string> Steps { get; } = [];
    /// <summary>Steps that come again after a lost connection, still to pass over.</summary>
    internal int Known { get; set; }
    /// <summary>running, done, failed or stopped.</summary>
    public string State { get; internal set; } = "running";
    public string? Report { get; internal set; }
    /// <summary>How long it took, once it ended.</summary>
    public TimeSpan? Took { get; internal set; }

    public bool IsRunning => State == "running";
    /// <summary>It can be stopped on its own.</summary>
    public bool CanStop { get; internal init; }
    /// <summary>When it last did something new.</summary>
    public DateTimeOffset Moved { get; internal set; } = started;

    /// <summary>One followed on its own, not by an ask's events: a conversation's model itself, or a task of Relay's.</summary>
    public static AgentRun Of(string id, string title, DateTimeOffset started, string? name, string? model, string? task = null, string? role = null) =>
        new(id, title, started) { Name = name, Model = model, Task = task, Role = role };

    /// <summary>How one made with <see cref="Of"/> is now.</summary>
    public void Now(string? task, RelayQuestion? asks) => (Task, Asks) = (task ?? Task, asks);

    /// <summary>Quiet this long, it may be stuck.</summary>
    public static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long a running agent has done nothing new, once that's long enough to say (<see cref="QuietAfter"/>); else null.
    /// Only of one that can be stopped: the other CLIs don't tell each step as it happens, so silence says nothing.
    /// </summary>
    public TimeSpan? Quiet(DateTimeOffset now) => IsRunning && CanStop && Asks is null && now - Moved >= QuietAfter ? now - Moved : null;
}

/// <summary>An agent as an answer keeps it.</summary>
/// <param name="After">Seconds after the first agent it started.</param>
/// <param name="Seconds">How long it took.</param>
public sealed record AgentWork(string Title, string State, double After, double Seconds, IReadOnlyList<string> Steps, string? Report,
    string? Name = null, string? Role = null, string? Model = null,
    string? Task = null, long Turn = 0, long LastTurn = 0);

/// <summary>The agents of one ask, in the order they started, kept up with Relay's events.</summary>
public sealed class AgentRuns
{
    private readonly List<AgentRun> _all = [];

    public IReadOnlyList<AgentRun> All => _all;
    public int Running => _all.Count(a => a.IsRunning);

    /// <summary>Takes in an event; false when it says nothing new about an agent.</summary>
    public bool Apply(RelayEvent e, DateTimeOffset now)
    {
        if (e.Agent is not { Length: > 0 } id)
        {
            if (e.Asks is null && !e.Answered) return false;
            (Asks, Task) = (e.Asks, e.Task);
            return true;
        }
        var agent = _all.Find(a => a.Id == id);
        if (agent is null)
        {
            if (e.State != "running") return false; // of one never seen starting
            _all.Add(new AgentRun(id, e.Title is { Length: > 0 } title ? title : "Agent", now) { CanStop = e.CanStop, Name = e.Name, Role = e.Role, Model = e.Model });
            return true;
        }
        if (_again && e.State == "running") return false; // its start, told again
        agent.Moved = now;
        if (e.Step is { Length: > 0 } step)
        {
            if (agent.Known > 0) agent.Known--;
            else agent.Steps.Add(step);
        }
        if (e.Task is { Length: > 0 } task) agent.Task = task;
        if (e.Turn > 0) agent.Turn = e.Turn;
        if (e.LastTurn > 0) agent.LastTurn = e.LastTurn;
        if (e.Asks is not null || e.Answered) agent.Asks = agent.IsRunning ? e.Asks : null;
        if (e.Report is { Length: > 0 } report) agent.Report = report;
        if (e.State is { Length: > 0 } state && state != agent.State)
        {
            agent.State = state;
            if (!agent.IsRunning) agent.Asks = null;
            if (!agent.IsRunning) agent.Took = e.Ms > 0 ? TimeSpan.FromMilliseconds(e.Ms) : now - agent.Started;
        }
        return true;
    }

    /// <summary>The permission the asked model itself waits for, and its task.</summary>
    public RelayQuestion? Asks { get; private set; }
    public string? Task { get; private set; }

    /// <summary>Who waits for a permission; null: nobody. "" is the asked model itself.</summary>
    public string? Waits => Asks is not null ? "" : _all.Find(a => a.Asks is not null) is { } a ? a.Name ?? a.Title : null;

    private bool _again;

    /// <summary>All that happened so far comes again (<see cref="RelayEvent.Again"/>): what's known already isn't added twice.</summary>
    public void Again()
    {
        _again = true;
        foreach (var a in _all) a.Known = a.Steps.Count;
    }

    /// <summary>An answer keeps this many of an agent's steps (its last ones).</summary>
    private const int KeptSteps = 30;

    /// <summary>From the first one's start until none runs any more (until <paramref name="now"/> while one does).</summary>
    public TimeSpan Took(DateTimeOffset now) => _all.Count == 0 ? TimeSpan.Zero
        : _all.Max(a => a.Took is { } took ? a.Started + took : now) - _all.Min(a => a.Started);

    /// <summary>What the answer keeps of them; null when there were none.</summary>
    public IReadOnlyList<AgentWork>? Kept(DateTimeOffset now) => _all.Count == 0 ? null
        : [.. _all.Select(a => new AgentWork(a.Title, a.State, (a.Started - _all[0].Started).TotalSeconds, (a.Took ?? now - a.Started).TotalSeconds,
            [.. a.Steps.TakeLast(KeptSteps)], a.Report, a.Name, a.Role, a.Model, a.Task, a.Turn, a.LastTurn))];

    /// <summary>The agents of an answer, back from what it kept.</summary>
    public static AgentRuns From(IReadOnlyList<AgentWork> kept)
    {
        var runs = new AgentRuns();
        foreach (var (k, i) in kept.Select((k, i) => (k, i)))
        {
            var agent = new AgentRun(i.ToString(System.Globalization.CultureInfo.InvariantCulture), k.Title, DateTimeOffset.UnixEpoch.AddSeconds(k.After))
                { State = k.State, Report = k.Report, Took = TimeSpan.FromSeconds(k.Seconds), Name = k.Name, Role = k.Role, Model = k.Model, Task = k.Task, Turn = k.Turn, LastTurn = k.LastTurn };
            agent.Steps.AddRange(k.Steps);
            runs._all.Add(agent);
        }
        return runs;
    }

    /// <summary>The ask ended: none still runs (stopped with it).</summary>
    public void End(DateTimeOffset now)
    {
        foreach (var a in _all.Where(a => a.IsRunning))
        {
            (a.State, a.Took, a.Asks) = ("stopped", now - a.Started, null);
            if (a.LastTurn == 0) a.LastTurn = a.Turn; // what the next question has it do isn't this answer's
        }
        Asks = null;
    }
}
