using System.Text.Json;
using Crew.Core.Ai;

namespace Crew.Core.Widgets;

/// <summary>
/// One turn of a widget's conversation (conversation.json, next to widget.json). <see cref="User"/> and
/// <see cref="Claude"/> turns are the chat; a <see cref="Build"/> turn is a press of Build: the plan made from the chat,
/// then what the agent said once it built it (<see cref="Text"/>) or why it didn't (<see cref="Error"/>).
/// </summary>
/// <param name="Plan">A build turn's plan, one line a step; null while it is being made, empty when none could be made.</param>
/// <param name="Done">False while a build turn's round runs (or a build Crew was closed during: see <see cref="WidgetChat.Interrupted"/>).</param>
/// <param name="ReadOnly">
/// An answer of Ask Claude (the Git tab) given read only: the box on Read only, a model without Auto, or a question
/// asked read only (an issue's Start plan). It changed nothing; Do it under it carries it out in Auto.
/// </param>
public sealed record ChatTurn(string Role, string Text, DateTimeOffset At, IReadOnlyList<string>? Plan = null, string? Error = null, bool Done = true,
    string? By = null, bool ReadOnly = false)
{
    /// <summary>An answer's time and tokens, shown beside who answered (<see cref="Crew.Core.Git.GitAnswer.Usage"/>).</summary>
    public string? Usage { get; init; }

    /// <summary>An answer from another model than the one asked: the line that says so (<see cref="Crew.Core.Git.GitAnswer.Fallback"/>).</summary>
    public string? Fallback { get; init; }

    /// <summary>The agents that worked on an answer, as they ended; null when it had none.</summary>
    public IReadOnlyList<AgentWork>? Agents { get; init; }

    /// <summary>What the model did for an answer, step by step; null when it did nothing, or the answer is older than this.</summary>
    public IReadOnlyList<KeptStep>? Steps { get; init; }

    /// <summary>The files an answer of Ask Claude changed in its one repository, repo-relative; null: none, or a linked project's (a turn of their own).</summary>
    public IReadOnlyList<string>? Touched { get; init; }

    public const string User = "user", Claude = "claude", Build = "build";

    public bool IsUser => Role == User;
    public bool IsBuild => Role == Build;
    /// <summary>A build that finished and was kept.</summary>
    public bool Built => IsBuild && Done && Error is null;
}

/// <summary>What a widget shows right now, for its builder agent to see: a screenshot (PNG path) and its visible text.</summary>
public sealed record WidgetScreen(string? Image, string? Text);

/// <summary>
/// A widget's conversation with its builder agent. The user always chats (<see cref="AnswerAsync"/>: a read-only ask in
/// the widget's folder, so it can read what is built but never change it). Build makes a plan from the chat
/// (<see cref="PlanAsync"/>), and <see cref="WidgetBuilder"/> builds it from <see cref="BuildRequest"/>.
/// </summary>
/// <param name="builderSetting">Settings → Widget builder: "provider/model", a route name, or null for Relay's default route.</param>
public sealed class WidgetChat(WidgetStore store, IRelay relay, Func<string?> builderSetting)
{
    public const string StoppedText = "Stopped.";
    private static readonly JsonElement PlanSchema = JsonDocument.Parse("""
        {"type":"object","properties":{"steps":{"type":"array","items":{"type":"string"}}},"required":["steps"]}
        """).RootElement.Clone();

    public IReadOnlyList<ChatTurn> Turns(string id) => store.Chat(id);

    /// <summary>Something the user said since the last build that was kept: what Build would build.</summary>
    public static bool HasUnbuilt(IReadOnlyList<ChatTurn> turns)
    {
        var last = -1;
        for (var i = 0; i < turns.Count; i++) if (turns[i].Built) last = i;
        for (var i = last + 1; i < turns.Count; i++) if (turns[i].IsUser) return true;
        return false;
    }

    /// <summary>The user's message, kept at once (before any answer comes).</summary>
    public ChatTurn Say(string id, string text, DateTimeOffset? at = null)
    {
        var turn = new ChatTurn(ChatTurn.User, text.Trim(), at ?? DateTimeOffset.Now);
        Append(id, turn);
        return turn;
    }

    /// <summary>
    /// The agent's reply to the conversation so far, kept as a <see cref="ChatTurn.Claude"/> turn (with
    /// <see cref="ChatTurn.Error"/> when Relay couldn't answer). It is handed the files attached to the user's last
    /// message (a read-only agent can't open them where they are saved, outside the widget's folder) and, while the
    /// widget is being tried, <paramref name="screen"/>: what it shows now, so it sees what the user sees.
    /// <paramref name="onText"/> gets the reply while it is written (all of it so far, from a background thread).
    /// </summary>
    public async Task<ChatTurn> AnswerAsync(string id, CancellationToken ct, WidgetScreen? screen = null, Action<string>? onText = null)
    {
        var turns = store.Chat(id);
        var files = new List<string>();
        if (screen?.Image is { } shot && File.Exists(shot)) files.Add(shot);
        if (turns.LastOrDefault(t => t.IsUser) is { } said) files.AddRange(AgentAttachments.ForModel(AgentAttachments.Paths(said.Text)));
        var answer = await AskAsync(id, WidgetPrompt.Chat(turns, Built(id), screen), null, ct, files, onText);
        var turn = answer.Error is { } error || string.IsNullOrWhiteSpace(answer.Answer)
            ? new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: answer.Error ?? "No answer came back.")
            : new ChatTurn(ChatTurn.Claude, answer.Answer.Trim(), DateTimeOffset.Now);
        Append(id, turn);
        return turn;
    }

    /// <summary>Build was pressed: a build turn, open until <see cref="EndBuild"/>; its plan comes with <see cref="SetPlan"/>.</summary>
    public void BeginBuild(string id, DateTimeOffset? at = null) =>
        Append(id, new ChatTurn(ChatTurn.Build, "", at ?? DateTimeOffset.Now, Done: false));

    /// <summary>
    /// The plan for the next build, from the conversation before the open build turn: a few one-line steps. Empty when
    /// no plan came back (the build then goes on from the conversation alone).
    /// </summary>
    public async Task<IReadOnlyList<string>> PlanAsync(string id, CancellationToken ct)
    {
        var talk = BeforeOpenBuild(store.Chat(id));
        var answer = await AskAsync(id, WidgetPrompt.Plan(talk, Built(id)), PlanSchema, ct);
        return ReadPlan(answer);
    }

    /// <summary>The steps of a plan answer: its JSON's steps, else its numbered or bulleted lines.</summary>
    public static IReadOnlyList<string> ReadPlan(AskResult answer)
    {
        if (answer.Error is not null) return [];
        if (answer.Json is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
            return [.. steps.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.String).Select(s => s.GetString()!.Trim()).Where(s => s.Length > 0).Take(8)];
        return [.. (answer.Answer ?? "").Split('\n')
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l.Trim(), @"^(\d+[.)]|[-*•])\s*", ""))
            .Where(l => l.Length > 0).Take(8)];
    }

    public void SetPlan(string id, IReadOnlyList<string> plan) => UpdateOpenBuild(id, t => t with { Plan = plan });

    /// <summary>What the build round is asked: the conversation before the open build turn, and its plan.</summary>
    public string BuildRequest(string id)
    {
        var turns = store.Chat(id);
        var open = turns.LastOrDefault(t => t.IsBuild && !t.Done);
        return WidgetPrompt.FromChat(BeforeOpenBuild(turns), open?.Plan ?? []);
    }

    /// <summary>The open build turn ends: built (with what the agent said) or not (with why).</summary>
    public void EndBuild(string id, string? answer, string? error) =>
        UpdateOpenBuild(id, t => t with { Text = answer?.Trim() ?? "", Error = error, Done = true, Plan = t.Plan ?? [] });

    /// <summary>A build left open when Crew closed during it: marked stopped, since no round runs it any more.</summary>
    public void Interrupted(string id)
    {
        if (store.Chat(id).Any(t => t.IsBuild && !t.Done)) EndBuild(id, null, StoppedText);
    }

    private bool Built(string id) => File.Exists(Path.Combine(store.CurrentDir(id), "index.html"));

    private async Task<AskResult> AskAsync(string id, string prompt, JsonElement? schema, CancellationToken ct, IReadOnlyList<string>? files = null,
        Action<string>? onText = null)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.Default("Widget chat");
        // The crew API reference, for the agent to read (a build round writes it too). The ask runs from the widget's
        // folder, WIDGET.md beside current/: a read-only agent may read only inside its folder, so from current/ it
        // couldn't open ../WIDGET.md and guessed what Crew offers.
        await File.WriteAllTextAsync(Path.Combine(store.Dir(id), "WIDGET.md"), WidgetPrompt.Reference(), ct);
        var (route, provider, model) = AgentTask.Target(builderSetting());
        try
        {
            return await relay.AskAsync(new AskRequest(prompt, route, provider, model, "readonly", schema, files is { Count: > 0 } ? files : null, store.Dir(id), onText), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AskResult(null, null, provider, model, ex.Message, 0);
        }
    }

    private static IReadOnlyList<ChatTurn> BeforeOpenBuild(IReadOnlyList<ChatTurn> turns)
    {
        var open = -1;
        for (var i = 0; i < turns.Count; i++) if (turns[i].IsBuild && !turns[i].Done) open = i;
        return open < 0 ? turns : [.. turns.Take(open)];
    }

    private void Append(string id, ChatTurn turn) => store.PutChat(id, [.. store.Chat(id), turn]);

    private void UpdateOpenBuild(string id, Func<ChatTurn, ChatTurn> change)
    {
        var turns = store.Chat(id).ToList();
        var i = turns.FindLastIndex(t => t.IsBuild && !t.Done);
        if (i < 0) return;
        turns[i] = change(turns[i]);
        store.PutChat(id, turns);
    }
}
