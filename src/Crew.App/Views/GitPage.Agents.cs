using Crew.App.Services;
using Crew.Core.Ai;

namespace Crew.App.Views;

/// <summary>
/// What the Agents panel (<see cref="AgentsPanel"/>) lists of this page: every agent that helps a conversation now, in any
/// repository; the asked model itself, while it works without agents or waits for an answer; and the changes Claude makes
/// in a worktree of their own. An agent keeps its entry for as long as it works.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>An agent started, ended, asked something or went on. On the UI thread.</summary>
    internal static event Action? AgentsChanged;
    internal static void AgentsMoved() => AgentsChanged?.Invoke();

    private readonly Dictionary<string, WorkingAgent> _live = [];

    internal IReadOnlyList<WorkingAgent> LiveAgents()
    {
        var now = new List<WorkingAgent>();
        WorkingAgent Entry(string key, string repo, string id, Func<string, AgentRun> run, Func<Task<bool>>? stop)
        {
            var thread = Thread(repo, id);
            var title = thread?.Title ?? "Ask Claude";
            if (!_live.TryGetValue(key, out var agent))
                agent = _live[key] = new WorkingAgent(key, run(title))
                {
                    Folder = repo,
                    Conversation = id,
                    Stop = stop,
                    StopAll = () => { StopThread(repo, id); return Task.FromResult(true); },
                    Open = () => App.OpenGitThread(repo, id),
                };
            agent.Where = thread?.IssueKey ?? title; // named while it works
            now.Add(agent);
            return agent;
        }
        (string? On, DateTimeOffset Since, string? By) Now(string id) => _activity.TryGetValue(id, out var a)
            ? (a.Detail.Length > 0 ? $"{a.Label} {a.Detail}" : a.Label, a.Since, a.By) : (null, DateTimeOffset.Now, null);

        foreach (var (id, ask) in _asks)
        {
            foreach (var a in ask.Agents.All.Where(a => a.IsRunning))
                Entry(id + "/" + a.Id, ask.Repo, id, _ => a, a.CanStop ? () => _host.Relay.StopAgentAsync(a.Id, CancellationToken.None) : null);
            if (ask.Agents.Asks is null && ask.Agents.Running > 0) continue; // it waits for them
            var (on, since, by) = Now(id);
            var lead = Entry(id, ask.Repo, id, title => AgentRun.Of(id, title, since, "Claude", by), () => { StopThread(ask.Repo, id); return Task.FromResult(true); });
            lead.Run.Now(ask.Agents.Task ?? ask.Job, ask.Agents.Asks);
            lead.On = _steps.GetValueOrDefault(id) is [.., { Took: null } step] ? step.Title : on;
        }
        foreach (var (card, change) in _runs)
        {
            if (!card.IsWorking || !_cardThread.TryGetValue(card.Id, out var at)) continue;
            var agent = Entry(card.Id, at.Repo, at.Id, title => AgentRun.Of(card.Id, title, change.Since, "Claude", card.By), () => { change.Stop.Cancel(); return Task.FromResult(true); });
            agent.Run.Now(change.Task, null);
            agent.On = Now(at.Id).On;
        }
        foreach (var gone in _live.Keys.Except(now.Select(a => a.Key)).ToList()) _live.Remove(gone);
        return now;
    }

    /// <summary>The Relay tasks this page's conversations have: Relay's own list has them too.</summary>
    internal IReadOnlySet<string> OwnTasks() =>
        _asks.SelectMany(a => a.Value.Agents.All.Select(x => x.Task).Append(a.Value.Job ?? Thread(a.Value.Repo, a.Key)?.Job?.Id).Append(a.Value.Agents.Task)).Concat(_runs.Values.Select(r => r.Task)).OfType<string>().ToHashSet();

    /// <summary>The diff of a file an agent changed, over the middle.</summary>
    internal void ShowAgentFile(string repo, string who, AgentChanges changes, AgentFile file) => _ = ShowAgentFileAsync(repo, who, changes, file);
}
