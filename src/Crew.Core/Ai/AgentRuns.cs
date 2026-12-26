namespace Crew.Core.Ai;

/// <summary>One of the agents a model started for a part of its work: what it's called, what it does and what it reported.</summary>
public sealed class AgentRun(string id, string title, DateTimeOffset started)
{
    public string Id { get; } = id;
    public string Title { get; } = title;
    public DateTimeOffset Started { get; } = started;
    public List<string> Steps { get; } = [];
    /// <summary>running, done, failed or stopped.</summary>
    public string State { get; internal set; } = "running";
    public string? Report { get; internal set; }
    /// <summary>How long it took, once it ended.</summary>
    public TimeSpan? Took { get; internal set; }

    public bool IsRunning => State == "running";
}

/// <summary>The agents of one ask, in the order they started, kept up with Relay's events.</summary>
public sealed class AgentRuns
{
    private readonly List<AgentRun> _all = [];

    public IReadOnlyList<AgentRun> All => _all;
    public int Running => _all.Count(a => a.IsRunning);

    /// <summary>Takes in an event; false when it says nothing new about an agent.</summary>
    public bool Apply(RelayEvent e, DateTimeOffset now)
    {
        if (e.Agent is not { Length: > 0 } id) return false;
        var agent = _all.Find(a => a.Id == id);
        if (agent is null)
        {
            if (e.State != "running") return false; // of one never seen starting
            _all.Add(new AgentRun(id, e.Title is { Length: > 0 } title ? title : "Agent", now));
            return true;
        }
        if (e.Step is { Length: > 0 } step) agent.Steps.Add(step);
        if (e.Report is { Length: > 0 } report) agent.Report = report;
        if (e.State is { Length: > 0 } state && state != agent.State)
        {
            agent.State = state;
            if (!agent.IsRunning) agent.Took = e.Ms > 0 ? TimeSpan.FromMilliseconds(e.Ms) : now - agent.Started;
        }
        return true;
    }

    /// <summary>The ask ended: none still runs (stopped with it).</summary>
    public void End(DateTimeOffset now)
    {
        foreach (var a in _all.Where(a => a.IsRunning)) (a.State, a.Took) = ("stopped", now - a.Started);
    }
}
