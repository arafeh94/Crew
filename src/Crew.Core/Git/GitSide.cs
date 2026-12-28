using System.Text;
using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.Core.Git;

/// <summary>
/// "/btw" in Ask Claude: a question on the side, answered while the thread goes on working. It's asked of a copy of the
/// thread's session (Relay's btw), which knows all it did so far; without one, a new read-only ask gets the
/// conversation and the steps. Nothing of it goes into the thread.
/// </summary>
public static class GitSide
{
    /// <param name="session">The session the thread works in, or answered in last; null for none.</param>
    /// <param name="steps">What it did so far in the running answer (titles), oldest first.</param>
    public static async Task<(string? Answer, string? Error)> AskAsync(IRelay relay, string question, GitSession? session, ModelRef model,
        IReadOnlyList<(bool Mine, string Text)> history, IReadOnlyList<string> steps, string folder, CancellationToken ct)
    {
        using var label = AiLog.As("Git", Path.GetFileName(folder.TrimEnd('/', '\\')));
        if (session is { Id.Length: > 0 })
        {
            var known = await relay.AskAsync(new AskRequest(Prompt(question, [], steps), null, session.Provider, session.Model, "readonly", null, Cwd: folder, Agents: 0) { SideOf = session.Id, OwnTools = true }, ct);
            if (known is { Error: null, Answer.Length: > 0 }) return (known.Answer, null);
        }
        var auto = model.IsAuto;
        var fresh = await relay.AskAsync(new AskRequest(Prompt(question, history, steps), auto ? BriefService.Route : null, auto ? null : model.Provider, auto ? null : model.Model,
            "readonly", null, Cwd: folder, Agents: auto ? null : 0) { OwnTools = true }, ct);
        return fresh is { Error: null, Answer.Length: > 0 } ? (fresh.Answer, null) : (null, fresh.Error ?? "No answer.");
    }

    public static string Prompt(string question, IReadOnlyList<(bool Mine, string Text)> history, IReadOnlyList<string> steps)
    {
        var b = new StringBuilder();
        b.AppendLine("A question on the side, while the work in this conversation goes on without you. Only answer it, in a few plain sentences: change nothing and don't carry the work on.");
        if (history.Count > 0)
        {
            b.AppendLine().AppendLine("The conversation so far:");
            foreach (var (mine, text) in history.TakeLast(6)) b.Append(mine ? "- The developer: " : "- You: ").AppendLine(text.Length > 1500 ? text[..1500] + "\u2026" : text);
        }
        if (steps.Count > 0)
        {
            b.AppendLine().AppendLine("What is being done now, step by step (the last one is still running):");
            foreach (var step in steps.TakeLast(12)) b.Append("- ").AppendLine(step);
        }
        return b.AppendLine().Append("The question: ").Append(question).ToString();
    }
}
