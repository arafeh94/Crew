using System.Text.Json;

namespace Crew.Core.Ai;

public record RelayModel(string Model, bool Free, string Source);

/// <param name="Kind">Relay's provider kind: "generative" (text and agent work) or "decision" (each model is a decision function, e.g. Jeff's).</param>
public record RelayProviderModels(string Provider, string? Default, IReadOnlyList<RelayModel> Models, string? Error, string Kind = RelayProviderModels.Generative)
{
    public const string Generative = "generative", Decision = "decision";
    public bool IsDecision => Kind == Decision;
}

/// <param name="Attachments">Images or files on this PC handed to the model.</param>
/// <param name="Cwd">The model's working folder (Relay's default: an empty scratch folder).</param>
/// <param name="Mode">readonly | ask | auto | allow; null sends none (a decision provider, which runs no tools, takes no mode).</param>
/// <param name="OnText">Gets the answer while it is written: all its text so far, from a background thread. What comes
/// back at the end is the answer (a model that looks something up first may have written a line before it).</param>
/// <param name="OnStep">Gets each thing the model starts doing ("Reading src/app.rs", "Running git diff"), from a
/// background thread, while it works.</param>
/// <param name="Tools">False: a one-shot answer from the prompt alone, with no tools loaded (<see cref="NoTools"/>).</param>
/// <param name="TimeLimit">
/// How long the ask may take (default <see cref="RelayClient.CallTimeout"/>): longer for an agent that works (Ask
/// Claude in Auto installs, builds and runs tests), at most <see cref="RelayClient.WorkTimeout"/>.
/// </param>
public record AskRequest(string Prompt, string? Route, string? Provider, string? Model, string? Mode, JsonElement? Schema,
    IReadOnlyList<string>? Attachments = null, string? Cwd = null, Action<string>? OnText = null, bool Tools = true,
    Action<string>? OnStep = null, TimeSpan? TimeLimit = null);

public record AskResult(string? Answer, JsonElement? Json, string? Provider, string? Model, string? Error, long DurationMs,
    long TokensIn = 0, long TokensOut = 0);

/// <param name="Mode">Relay lowers it to the provider's max.</param>
public record RelayTaskRequest(string Prompt, string Cwd, string? Route, string? Provider, string? Model, string Mode = "allow");

/// <param name="State">Relay's task state: queued, running, needs_input, done, failed, cancelled.</param>
public record RelayTaskResult(string TaskId, string State, string? Answer, string? Error, IReadOnlyList<string> Added, IReadOnlyList<string> Modified);

/// <summary>A piece of a task's live event stream (Relay's task_log with stream "events": the agent CLI's JSON lines).</summary>
/// <param name="Next">The cursor (byte offset) to ask from next time.</param>
/// <param name="More">More is already waiting: ask again at once.</param>
public record RelayTaskLog(string Text, long Next, bool More, string State);

public sealed class RelayTaskException(string message) : Exception(message);

/// <summary>Agent tasks that edit files in a folder (Relay's run_task, continue_task, task_result).</summary>
public interface IRelayTasks
{
    Task<string> RunTaskAsync(RelayTaskRequest r, CancellationToken ct);
    Task ContinueTaskAsync(string taskId, string prompt, CancellationToken ct);
    Task<RelayTaskResult> TaskResultAsync(string taskId, int waitSeconds, CancellationToken ct);
    /// <summary>The task's events from <paramref name="since"/> on; a cursor past the end gives the end.</summary>
    Task<RelayTaskLog> TaskLogAsync(string taskId, long since, CancellationToken ct);
    /// <summary>Stops a running task (Relay kills its processes).</summary>
    Task CancelTaskAsync(string taskId, CancellationToken ct);
}

public interface IRelay
{
    Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct);
    Task<AskResult> AskAsync(AskRequest r, CancellationToken ct);
}
