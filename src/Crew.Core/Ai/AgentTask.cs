namespace Crew.Core.Ai;

/// <summary>
/// Waiting on one Relay agent task: its result, its live steps while it runs, and stopping it. Shared by the agent
/// rounds that run a task in a folder (the widget builder, Fix issue).
/// </summary>
public sealed class AgentTask(IRelayTasks relay)
{
    private const int WaitSeconds = 60;

    /// <summary>How often the agent's live log is read for new steps while the task runs.</summary>
    public TimeSpan PollEvery { get; init; } = TimeSpan.FromMilliseconds(700);

    /// <summary>
    /// The pause between asks while the agent waits for a permission answer ("needs_input"): Relay's task_result
    /// returns at once in that state instead of waiting, so asking straight away again would loop without rest until
    /// Relay denies the prompt (after 10 minutes). Relay lowers the "allow" Crew asks for to a provider's max ("auto"
    /// for Claude), so this happens.
    /// </summary>
    public TimeSpan InputPause { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>A setting's "provider/model", a route name, or null/blank for Relay's default route.</summary>
    public static (string? Route, string? Provider, string? Model) Target(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return (null, null, null);
        var slash = setting.IndexOf('/');
        return slash < 0 ? (setting, null, null) : (null, setting[..slash], setting[(slash + 1)..]);
    }

    /// <summary>
    /// Waits until the task is done, failed or cancelled. With <paramref name="onStep"/> and a <paramref name="since"/>
    /// cursor, reports each step the agent takes from there on, as it happens (on a background thread).
    /// </summary>
    public async Task<RelayTaskResult> WaitAsync(string taskId, long? since, Action<AgentStep>? onStep, CancellationToken ct)
    {
        using var stopWatching = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watching = onStep is not null && since is { } from ? WatchAsync(taskId, from, onStep, stopWatching.Token) : Task.CompletedTask;
        try
        {
            RelayTaskResult result;
            while (true)
            {
                result = await relay.TaskResultAsync(taskId, WaitSeconds, ct);
                if (result.State is "done" or "failed" or "cancelled") break;
                if (result.State == "needs_input") await Task.Delay(InputPause, ct); // queued/running: Relay waited already
            }
            return result;
        }
        finally
        {
            stopWatching.Cancel();
            await watching;
        }
    }

    /// <summary>Asks Relay to stop the task. Best effort: the round is over either way.</summary>
    public async Task StopAsync(string taskId)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await relay.CancelTaskAsync(taskId, limit.Token);
        }
        catch (Exception) { /* Relay gone or the task already ended */ }
    }

    /// <summary>The end of the task's log, or null if Relay can't say (then the round isn't watched).</summary>
    public async Task<long?> EndOfLogAsync(string taskId, CancellationToken ct)
    {
        try { return (await relay.TaskLogAsync(taskId, long.MaxValue, ct)).Next; }
        catch (RelayTaskException) { return null; }
    }

    /// <summary>Reads the task's events as they come and reports each new step, until stopped. Never throws.</summary>
    private async Task WatchAsync(string taskId, long since, Action<AgentStep> onStep, CancellationToken ct)
    {
        var steps = new AgentSteps();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var more = false;
                try
                {
                    var log = await relay.TaskLogAsync(taskId, since, ct);
                    since = log.Next;
                    more = log.More;
                    foreach (var step in steps.Feed(log.Text)) onStep(step);
                }
                catch (RelayTaskException) { }
                if (!more) await Task.Delay(PollEvery, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* the timeline is a nicety: a fault here must not fail the round */ }
    }
}
