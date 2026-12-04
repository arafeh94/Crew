using System.Text.Json;
using Crew.Core.Ai;

namespace Crew.Core.Widgets;

public record RoundResult(bool Ok, string? Error);

/// <summary>
/// One agent round on a widget: the first builds it (run_task), later ones change it in the same agent session
/// (continue_task, or a fresh task when Relay lost it). A good round is kept as a copy; a failed one is undone.
/// </summary>
/// <param name="builderSetting">Settings → Widget builder: "provider/model", a route name, or null for Relay's default route.</param>
public sealed class WidgetBuilder(WidgetStore store, IRelayTasks relay, Func<string?> builderSetting)
{
    public const string NoIndex = "the agent didn't write index.html";
    private const int WaitSeconds = 60;

    /// <summary>How often the agent's live log is read for new steps while a round runs.</summary>
    public TimeSpan PollEvery { get; init; } = TimeSpan.FromMilliseconds(700);

    /// <param name="onStep">Gets each step the agent takes, as it happens (on a background thread); null to not watch.</param>
    /// <param name="ct">Cancelled (the widget's tab closed): the agent's task is stopped in Relay, nothing more is
    /// written to the widget's folder, and this throws <see cref="OperationCanceledException"/>.</param>
    public async Task<RoundResult> RunRoundAsync(string id, string request, CancellationToken ct, Action<AgentStep>? onStep = null)
    {
        await File.WriteAllTextAsync(Path.Combine(store.Dir(id), "WIDGET.md"), WidgetPrompt.Reference(), ct);
        var info = store.Get(id);
        string? started = null; // the task this round set going, to stop it if the round is cancelled
        try
        {
            var taskId = info.TaskId;
            long? since = 0;   // where this round's events start in the task's log
            // Starting (or continuing) the task isn't cut short: its id is needed to stop it on a cancel.
            if (taskId is null) taskId = await RunAsync(id, info.Round > 0 ? WidgetPrompt.Fresh(request) : WidgetPrompt.First(request), CancellationToken.None);
            else
            {
                // A continued task's log holds the earlier rounds too: show only what this one does.
                if (onStep is not null) since = await EndOfLogAsync(taskId, ct);
                try { await relay.ContinueTaskAsync(taskId, WidgetPrompt.Edit(request), CancellationToken.None); }
                catch (RelayTaskException) { taskId = await RunAsync(id, WidgetPrompt.Fresh(request), CancellationToken.None); since = 0; }
            }
            started = taskId;
            ct.ThrowIfCancellationRequested();
            store.Put(store.Get(id) with { TaskId = taskId });

            using var stopWatching = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var watching = onStep is not null && since is { } from ? WatchAsync(taskId, from, onStep, stopWatching.Token) : Task.CompletedTask;
            RelayTaskResult result;
            try
            {
                do result = await relay.TaskResultAsync(taskId, WaitSeconds, ct);
                while (result.State is not ("done" or "failed" or "cancelled"));
            }
            finally
            {
                stopWatching.Cancel();
                await watching;
            }

            ct.ThrowIfCancellationRequested();
            if (result.State != "done") return Fail(id, result.Error ?? "the agent stopped (" + result.State + ")");
            if (!File.Exists(Path.Combine(store.CurrentDir(id), "index.html"))) return Fail(id, NoIndex);
        }
        catch (RelayTaskException ex) when (!ct.IsCancellationRequested)
        {
            return Fail(id, ex.Message);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            if (started is not null) await StopAsync(started);
            throw new OperationCanceledException(ct);
        }

        var (name, icon, _) = Meta.Read(Path.Combine(store.CurrentDir(id), "meta.json"));
        var now = store.Get(id);
        store.Put(now with { Name = name ?? now.Name, Icon = icon ?? now.Icon });
        store.Snapshot(id);
        return new RoundResult(true, null);
    }

    /// <summary>Asks Relay to stop the task. Best effort: the round is over either way.</summary>
    private async Task StopAsync(string taskId)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await relay.CancelTaskAsync(taskId, limit.Token);
        }
        catch (Exception) { /* Relay gone or the task already ended */ }
    }

    /// <summary>The end of the task's log, or null if Relay can't say (then the round isn't watched).</summary>
    private async Task<long?> EndOfLogAsync(string taskId, CancellationToken ct)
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

    private Task<string> RunAsync(string id, string prompt, CancellationToken ct)
    {
        var (route, provider, model) = Target(builderSetting());
        return relay.RunTaskAsync(new RelayTaskRequest(prompt, store.CurrentDir(id), route, provider, model), ct);
    }

    private RoundResult Fail(string id, string error)
    {
        store.Rollback(id);
        return new RoundResult(false, error);
    }

    private static (string? Route, string? Provider, string? Model) Target(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return (null, null, null);
        var slash = setting.IndexOf('/');
        return slash < 0 ? (setting, null, null) : (null, setting[..slash], setting[(slash + 1)..]);
    }

}
