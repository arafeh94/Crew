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
/// How long the ask may take (default <see cref="RelayClient.CallTimeout"/>); <see cref="RelayClient.NoLimit"/> for one
/// that works in a folder (Ask AI: it builds, runs tests, waits for its agents).
/// </param>
/// <param name="Session">Carry on this session of the provider (an earlier answer's <see cref="AskResult.Session"/>, asked
/// in the same <paramref name="Cwd"/>): the prompt then holds only what's new.</param>
/// <param name="FreshPrompt">With <paramref name="Session"/>: what to ask, in a new session, when that one is gone.</param>
public record AskRequest(string Prompt, string? Route, string? Provider, string? Model, string? Mode, JsonElement? Schema,
    IReadOnlyList<string>? Attachments = null, string? Cwd = null, Action<string>? OnText = null, bool Tools = true,
    Action<string>? OnStep = null, TimeSpan? TimeLimit = null, string? Session = null, string? FreshPrompt = null,
    int? Agents = null, Action<RelayEvent>? OnEvent = null)
{
    /// <summary>A side question about this session of the provider: answered from a copy of it, even while it works.</summary>
    public string? SideOf { get; init; }

    /// <summary>Named agents the model leads, in place of <see cref="Agents"/> (<see cref="RelayAgents.LeadsTeam"/>).</summary>
    public IReadOnlyList<NamedAgent>? Team { get; init; }

    /// <summary>With <see cref="Team"/>: the conversation this is asked in. Its agents still know what they did in its earlier questions.</summary>
    public string? Conversation { get; init; }

    /// <summary>With <see cref="Team"/>: agents that edit each work in a copy of the folder, and Relay merges what they changed.</summary>
    public bool OwnCopies { get; init; }

    /// <summary>Permissions it or its agents need are asked (<see cref="RelayEvent.Asks"/>), not refused.</summary>
    public bool Questions { get; init; }

    /// <summary>
    /// Relay goes on with it when this call, Relay or Crew ends, until it's stopped: <see cref="RelayEvent.Job"/> gives the
    /// id it goes by. A lost connection is picked up again by itself. An older Relay runs it as any ask.
    /// </summary>
    public bool Lasts { get; init; }

    /// <summary>
    /// The model gets Crew's own tools (<see cref="Ai.OwnTools"/>: issues, pull requests, the browser), in a read-only
    /// mode those that only read. For the user's own questions in Ask AI; nothing else of Crew's sends them.
    /// </summary>
    public bool OwnTools { get; init; }

    /// <summary>Asks nothing: waits for this one, asked with <see cref="Lasts"/>, and hears all of it from its start.</summary>
    public string? Follow { get; init; }
}

/// <summary>A named agent of an ask.</summary>
/// <param name="About">What its role does, for its prompt.</param>
/// <param name="Provider">Null: the ask's own provider and model.</param>
/// <param name="Mode">readonly or auto; never more than the ask's.</param>
public sealed record NamedAgent(string Name, string Role, string About, string? Provider, string? Model, string Mode);

/// <summary>
/// Something that happened while an ask runs, beside its text and steps (Relay's events; from a background thread). One of:
/// the <paramref name="Session"/> it runs in; a sentence the model <paramref name="Said"/> before it goes on; news of
/// one of the agents it started, by <paramref name="Agent"/> id; or of a <see cref="Command"/> of its own.
/// </summary>
/// <param name="State">The agent's: running, done, failed or stopped; null when it didn't change.</param>
/// <param name="Step">What the agent started doing ("Reading src/app.rs").</param>
/// <param name="Report">What it reported back (may follow its end).</param>
/// <param name="CanStop">With its start: it can be stopped on its own (<see cref="IRelay.StopAgentAsync"/>).</param>
public sealed record RelayEvent(string? Session = null, string? Said = null, string? Agent = null, string? State = null, string? Title = null,
    string? Step = null, string? Report = null, long Ms = 0, long Tokens = 0, bool CanStop = false)
{
    /// <summary>With the start of a named agent: who it is and the model it runs on.</summary>
    public string? Name { get; init; }
    public string? Role { get; init; }
    public string? Model { get; init; }

    /// <summary>
    /// A shell command of the model's own that runs for a while, by id: <see cref="State"/> running, done, failed or stopped;
    /// with its start <see cref="Step"/> (the step it is, as told), <see cref="CanStop"/> and <see cref="Log"/>. Applied by <see cref="WorkStep.Apply"/>.
    /// </summary>
    public string? Command { get; init; }
    /// <summary>The file on this PC a command's output goes to while it runs; null when there is none.</summary>
    public string? Log { get; init; }

    /// <summary>The ask's own id (<see cref="AskRequest.Lasts"/>).</summary>
    public string? Job { get; init; }
    /// <summary>The Relay task an agent works as, and its turns there that are this ask's (its log and changes are read by them).</summary>
    public string? Task { get; init; }
    public long Turn { get; init; }
    public long LastTurn { get; init; }
    /// <summary>It waits for a permission: an agent's, or without <see cref="Agent"/> the asked model's own. Answered with <see cref="IRelay.RespondAsync"/>.</summary>
    public RelayQuestion? Asks { get; init; }
    /// <summary>The permission it waited for was answered.</summary>
    public bool Answered { get; init; }
    /// <summary>The connection was lost and is back: all that happened so far comes again, from the start.</summary>
    public bool Again { get; init; }
}

/// <param name="TokensCached">The part of <paramref name="TokensIn"/> read from the prompt cache (billed far below the rest).</param>
/// <param name="Calls">How many times the model was called: each sends the conversation so far again. 0: Relay didn't say.</param>
/// <param name="Context">How full the session is after the answer, in tokens. 0: Relay didn't say.</param>
/// <param name="Session">The session it ran in, to carry on (<see cref="AskRequest.Session"/>); null when Relay didn't say.</param>
public record AskResult(string? Answer, JsonElement? Json, string? Provider, string? Model, string? Error, long DurationMs,
    long TokensIn = 0, long TokensOut = 0, long TokensCached = 0, int Calls = 0, long Context = 0, string? Session = null);

/// <param name="Mode">Relay lowers it to the provider's max.</param>
public record RelayTaskRequest(string Prompt, string Cwd, string? Route, string? Provider, string? Model, string Mode = "allow")
{
    /// <summary>As <see cref="AskRequest.OwnTools"/>.</summary>
    public bool OwnTools { get; init; }
}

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

    /// <summary>The models as they are now: Relay looks for tools installed meanwhile and asks each for its models again.</summary>
    Task<IReadOnlyList<RelayProviderModels>> RefreshModelsAsync(CancellationToken ct) => ModelsAsync(ct);

    Task<AskResult> AskAsync(AskRequest r, CancellationToken ct);

    /// <summary>
    /// Stops one agent, or one command (<see cref="RelayEvent.Command"/>), of an ask that is running; the rest and the
    /// answer go on. False when it couldn't (it just ended). Its end comes with the ask's events, as when it ends by itself.
    /// </summary>
    Task<bool> StopAgentAsync(string agent, CancellationToken ct) => Task.FromResult(false);

    /// <summary>Answers a permission question: "allow", "allow_session" (the same tool from now on too) or "deny". False when nothing waits for it.</summary>
    Task<bool> RespondAsync(string task, string answer, CancellationToken ct) => Task.FromResult(false);

    /// <summary>Reads on in an agent's log; false when Relay doesn't have it (any more).</summary>
    Task<bool> ReadLogAsync(string task, AgentLog log, CancellationToken ct) => Task.FromResult(false);

    /// <summary>Relay's own tasks in this state ("running", "needs_input"), whoever started them; null when it can't say.</summary>
    Task<IReadOnlyList<RelayTaskRow>?> TaskRowsAsync(string state, CancellationToken ct) => Task.FromResult<IReadOnlyList<RelayTaskRow>?>(null);

    /// <summary>Where a task works, for whom, and the permission it waits for; null when Relay can't say.</summary>
    Task<RelayTaskPlace?> TaskPlaceAsync(string task, CancellationToken ct) => Task.FromResult<RelayTaskPlace?>(null);

    /// <summary>Stops a whole task and those it started. False when it couldn't.</summary>
    Task<bool> StopTaskAsync(string task, CancellationToken ct) => Task.FromResult(false);

    /// <summary>What an agent changed in these turns of its task; null when Relay can't say.</summary>
    Task<AgentChanges?> AgentChangesAsync(string task, long firstTurn, long lastTurn, CancellationToken ct) => Task.FromResult<AgentChanges?>(null);
}
