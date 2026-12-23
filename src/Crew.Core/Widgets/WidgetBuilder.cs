using System.Text.Json;
using Crew.Core.Ai;

namespace Crew.Core.Widgets;

/// <param name="Answer">What the agent said at the end of a good round (what it built or changed).</param>
public record RoundResult(bool Ok, string? Error, string? Answer = null);

/// <summary>
/// One agent round on a widget: the first builds it (run_task), later ones change it in the same agent session
/// (continue_task, or a fresh task when Relay lost it). A good round is kept as a copy; a failed one is undone.
/// </summary>
/// <param name="builderSetting">Settings → Widget builder: "provider/model", a route name, or null for Relay's default route.</param>
public sealed class WidgetBuilder(WidgetStore store, IRelayTasks relay, Func<string?> builderSetting)
{
    public const string NoIndex = "the agent didn't write index.html";

    /// <summary>How often the agent's live log is read for new steps while a round runs.</summary>
    public TimeSpan PollEvery { get; init; } = TimeSpan.FromMilliseconds(700);

    /// <param name="onStep">Gets each step the agent takes, as it happens (on a background thread); null to not watch.</param>
    /// <param name="ct">Cancelled (the widget's tab closed): the agent's task is stopped in Relay, nothing more is
    /// written to the widget's folder, and this throws <see cref="OperationCanceledException"/>.</param>
    public async Task<RoundResult> RunRoundAsync(string id, string request, CancellationToken ct, Action<AgentStep>? onStep = null)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Widget builder");
        await File.WriteAllTextAsync(Path.Combine(store.Dir(id), "WIDGET.md"), WidgetPrompt.Reference(), ct);
        var info = store.Get(id);
        var agent = new AgentTask(relay) { PollEvery = PollEvery };
        string? started = null; // the task this round set going, to stop it if the round is cancelled
        string? answer;
        try
        {
            var taskId = info.TaskId;
            long? since = 0;   // where this round's events start in the task's log
            // Starting (or continuing) the task isn't cut short: its id is needed to stop it on a cancel.
            if (taskId is null) taskId = await RunAsync(id, info.Round > 0 ? WidgetPrompt.Fresh(request) : WidgetPrompt.First(request), CancellationToken.None);
            else
            {
                // A continued task's log holds the earlier rounds too: show only what this one does.
                if (onStep is not null) since = await agent.EndOfLogAsync(taskId, ct);
                try { await relay.ContinueTaskAsync(taskId, WidgetPrompt.Edit(request), CancellationToken.None); }
                catch (RelayTaskException) { taskId = await RunAsync(id, WidgetPrompt.Fresh(request), CancellationToken.None); since = 0; }
            }
            started = taskId;
            ct.ThrowIfCancellationRequested();
            store.Put(store.Get(id) with { TaskId = taskId });

            var result = await agent.WaitAsync(taskId, since, onStep, ct);

            ct.ThrowIfCancellationRequested();
            if (result.State != "done")
            {
                var error = result.Error ?? "the agent stopped (" + result.State + ")";
                return TimedOut(error) ? Kept(id, error) : Fail(id, error);
            }
            if (!File.Exists(Path.Combine(store.CurrentDir(id), "index.html"))) return Fail(id, NoIndex);
            answer = result.Answer?.Trim();
        }
        catch (RelayTaskException ex) when (!ct.IsCancellationRequested)
        {
            return Fail(id, ex.Message);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            if (started is not null) await agent.StopAsync(started);
            throw new OperationCanceledException(ct);
        }

        var meta = Path.Combine(store.CurrentDir(id), "meta.json");
        var (name, icon, _) = Meta.Read(meta);
        var now = store.Get(id);
        store.Put(now with { Name = name ?? now.Name, Icon = icon ?? now.Icon, Color = Meta.Color(meta) ?? now.Color });
        store.Snapshot(id);
        return new RoundResult(true, null, answer);
    }

    private Task<string> RunAsync(string id, string prompt, CancellationToken ct)
    {
        var (route, provider, model) = AgentTask.Target(builderSetting());
        return relay.RunTaskAsync(new RelayTaskRequest(prompt, store.CurrentDir(id), route, provider, model), ct);
    }

    /// <summary>Relay's time limit stopped the round ("timeout: no output for 1800s").</summary>
    public static bool TimedOut(string? error) => error?.StartsWith("timeout:", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// A round the time limit stopped keeps what the agent wrote, and its task: the next round goes on in the same
    /// session, which remembers those files (undoing them would leave it carrying on from files that are gone).
    /// </summary>
    private static RoundResult Kept(string id, string error) =>
        new(false, $"Stopped at the time limit ({error["timeout:".Length..].Trim()}). What it made so far is kept: build again to carry on.");

    private RoundResult Fail(string id, string error)
    {
        store.Rollback(id);
        return new RoundResult(false, error);
    }
}
