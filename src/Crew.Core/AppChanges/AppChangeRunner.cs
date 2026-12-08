using Crew.Core.Ai;

namespace Crew.Core.AppChanges;

/// <summary>
/// A change's agent rounds, in one Relay task (continued round after round, or a fresh one when Relay lost it). The
/// agent works in <see cref="Clone"/>, a clone of Crew that is only for these changes, on the change's own branch.
/// </summary>
/// <param name="root">The folder the agent starts in; the clone is its Crew subfolder.</param>
/// <param name="origin">Where the clone comes from (the user's clone's origin).</param>
/// <param name="log">Crew's crew.log, for Self heal.</param>
/// <param name="agentSetting">Settings → Widget builder: "provider/model", a route name, or null for Relay's default.</param>
/// <param name="start">The commit the running Crew was built from (the branch starts there), or null for origin/main.</param>
public sealed class AppChangeRunner(AppChangeStore store, IRelayTasks relay, string root, Func<string> origin, string log, Func<string?> agentSetting,
    string? start = null)
{
    public const string NoClone = "the agent didn't clone Crew";
    public const string NoPr = "the agent didn't say which pull request it opened";
    public const string StoppedByUser = "Stopped.";

    public TimeSpan PollEvery { get; init; } = TimeSpan.FromMilliseconds(700);

    public string Clone => Path.Combine(root, "Crew");

    /// <summary>The first round (the change's own request), or another after "not yet" or a stop.</summary>
    public Task<AppChange> ChangeAsync(string id, string request, CancellationToken ct, Action<AgentStep>? onStep = null) =>
        RoundAsync(id, request, pr: false, ct, onStep);

    /// <summary>"It works": push the branch and open the pull request.</summary>
    public Task<AppChange> PullRequestAsync(string id, CancellationToken ct, Action<AgentStep>? onStep = null) =>
        RoundAsync(id, AppChangePrompt.PullRequestAsk, pr: true, ct, onStep);

    /// <summary>A round that was running when Crew closed: waits for its task again (its steps from now on) and finishes it.</summary>
    public async Task<AppChange> ResumeAsync(string id, CancellationToken ct, Action<AgentStep>? onStep = null)
    {
        var change = Get(id);
        if (!change.Busy || change.TaskId is not { } taskId) return change;
        var agent = new AgentTask(relay) { PollEvery = PollEvery };
        try
        {
            var since = onStep is null ? null : await agent.EndOfLogAsync(taskId, ct);
            return Finish(id, await agent.WaitAsync(taskId, since, onStep, ct));
        }
        catch (RelayTaskException ex) when (!ct.IsCancellationRequested) { return Stop(id, ex.Message); }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            await agent.StopAsync(taskId);
            return Stop(id, StoppedByUser);
        }
    }

    /// <param name="ct">Cancelled (Stop): the agent's task is stopped in Relay and the change is <see cref="AppChangePhase.Stopped"/>.</param>
    private async Task<AppChange> RoundAsync(string id, string request, bool pr, CancellationToken ct, Action<AgentStep>? onStep)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("App change");
        Directory.CreateDirectory(root);
        var change = Get(id);
        var first = change.Rounds.Count == 0;
        change = change with
        {
            Phase = pr ? AppChangePhase.Opening : AppChangePhase.Working,
            Error = null,
            Rounds = [.. change.Rounds, new AppChangeRound(request.Trim(), null, pr)],
        };
        store.Put(change);

        var agent = new AgentTask(relay) { PollEvery = PollEvery };
        string? started = null;
        try
        {
            var prompt = pr ? AppChangePrompt.PullRequest(change.Kind, Clone, change.Branch)
                : first ? AppChangePrompt.First(change.Kind, change.Request, Clone, change.Branch, origin(), log, start)
                : AppChangePrompt.Again(request, Clone, change.Branch);
            string Fresh() => AppChangePrompt.Fresh(change.Kind, change.Request, pr ? prompt : request, Clone, change.Branch, origin(), log, start);
            var taskId = change.TaskId;
            long? since = 0;
            // Starting (or continuing) the task isn't cut short: its id is needed to stop it on a cancel.
            if (taskId is null) taskId = await RunAsync(first ? prompt : Fresh());
            else
            {
                // A continued task's log holds the earlier rounds too: show only what this one does.
                if (onStep is not null) since = await agent.EndOfLogAsync(taskId, ct);
                try { await relay.ContinueTaskAsync(taskId, prompt, CancellationToken.None); }
                catch (RelayTaskException)
                {
                    taskId = await RunAsync(Fresh());
                    since = 0;
                }
            }
            started = taskId;
            store.Put(Get(id) with { TaskId = taskId });
            ct.ThrowIfCancellationRequested();
            return Finish(id, await agent.WaitAsync(taskId, since, onStep, ct));
        }
        catch (RelayTaskException ex) when (!ct.IsCancellationRequested) { return Stop(id, ex.Message); }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            if (started is not null) await agent.StopAsync(started);
            return Stop(id, StoppedByUser);
        }
    }

    /// <summary>The round's task ended: its answer goes on the round, and the change moves on (or stops).</summary>
    private AppChange Finish(string id, RelayTaskResult result)
    {
        var change = Get(id);
        var rounds = change.Rounds.ToList();
        var last = rounds.Count > 0 ? rounds[^1] : null;
        if (last is not null) rounds[^1] = last with { Answer = result.Answer?.Trim() };
        change = change with { Rounds = rounds };
        var pr = last?.Pr == true;
        var nothing = !pr && rounds.Count == 1 && change.Kind == AppChangeKind.Heal && AppChangePrompt.SaysNothing(result.Answer);

        string? error = result.State != "done" ? result.Error ?? "the agent stopped (" + result.State + ")"
            : !pr && !nothing && !File.Exists(Path.Combine(Clone, "build", "package.ps1")) ? NoClone
            : pr && AppChangePrompt.PrUrl(result.Answer) is null ? NoPr
            : null;
        change = error is not null ? change with { Phase = AppChangePhase.Stopped, Error = error }
            : nothing ? change with { Phase = AppChangePhase.Nothing }
            : pr ? change with { Phase = AppChangePhase.Done, PrUrl = AppChangePrompt.PrUrl(result.Answer) }
            : change with { Phase = AppChangePhase.Ready };
        store.Put(change);
        return change;
    }

    private AppChange Stop(string id, string error)
    {
        var change = Get(id) with { Phase = AppChangePhase.Stopped, Error = error };
        store.Put(change);
        return change;
    }

    private Task<string> RunAsync(string prompt)
    {
        var (route, provider, model) = AgentTask.Target(agentSetting());
        return relay.RunTaskAsync(new RelayTaskRequest(prompt, root, route, provider, model), CancellationToken.None);
    }

    private AppChange Get(string id) => store.Get(id) ?? throw new InvalidOperationException("No change " + id);
}
