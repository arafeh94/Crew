using System.Text.Json;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Ai;

/// <summary>
/// A button on an action card, chosen by the AI from <see cref="Issues.SupportedActions"/>.
/// Comment: the text. Transition: target status or transition name (resolved against Jira when clicked).
/// Assignee: a team member's display name.
/// </summary>
public record CardAction(string Type, string Label, string? Comment, string? Transition, string? Assignee);

/// <summary>One recommended follow-up for the team lead, about one issue (or one person).</summary>
public record ActionCard(
    string? IssueKey,
    string Person,
    string Issue,
    string Action,
    string? Comment,
    string Priority,
    IReadOnlyList<CardAction>? Actions = null);

/// <summary>The AI's action list. Replaces the old prose team brief.</summary>
public record ActionBrief(string Headline, IReadOnlyList<ActionCard> Cards);

/// <summary>Cached = reused from an identical earlier request (no AI call); At = when the answer was made.</summary>
public record BriefOutcome(ActionBrief? Brief, string? Provider, string? Model, string? Unavailable, bool Cached = false, DateTimeOffset? At = null);

public class BriefService(IRelay relay, IModelHealth? health = null)
{
    public const string Route = "team-watch";
    public const string Mode = "readonly";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Priorities = ["high", "medium", "low"];

    public async Task<BriefOutcome> GenerateAsync(IReadOnlyList<JiraIssue> board, IReadOnlyList<CrewEvent> last24h, CrewSettings s, DateTimeOffset now, CancellationToken ct,
        IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>? comments = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>? openWork = null,
        IReadOnlyDictionary<string, Git.GitFacts>? git = null, string? gitHistory = null)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("AI suggested actions");
        // The instructions are the prompt; the team's data goes in a file the model reads (it searches it for what
        // needs the lead). A prompt holding the data ran to 90,000 characters, past what a command line takes.
        var (instructions, data) = BriefPrompt.Split(BriefPrompt.Build(board, last24h, s.Team, s.StaleDays, now, comments, openWork, s.MyAccountId, git));
        var folder = Path.Combine(WorkRoot, "suggested-actions-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, BriefPrompt.DataFile);
        await File.WriteAllTextAsync(file, data, ct);
        string? gitFile = null;
        if (!string.IsNullOrWhiteSpace(gitHistory))
        {
            gitFile = Path.Combine(folder, BriefPrompt.GitFile);
            await File.WriteAllTextAsync(gitFile, gitHistory, ct);
        }
        try
        {
            var (r, error) = await RelayTargets.AskFirstAsync<ActionBrief>(relay, BriefPrompt.WithDataFile(instructions, file, gitFile), BriefPrompt.Schema,
                s, TryParse, ct, health, cwd: folder);
            return r is { } ok
                ? new BriefOutcome(Normalize(ok.Parsed, board, s.Team), ok.Result.Provider, ok.Result.Model, null)
                : new BriefOutcome(null, null, null, $"Actions unavailable: {error}");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Where data files for the AI are written for one ask (a folder each, removed after it).</summary>
    public static string WorkRoot { get; set; } = Path.Combine(Path.GetTempPath(), "crew-ai");

    public async Task<AskResult> TestAsync(CrewSettings s, CancellationToken ct)
    {
        AskResult? last = null;
        foreach (var (model, req) in RelayTargets.For("Reply with the word ok.", null, s))
        {
            last = await relay.AskAsync(req, ct);
            if (last.Error is null) return last;
            health?.ReportFailure(model, last.Error, DateTimeOffset.UtcNow);
        }
        return last ?? new AskResult(null, null, null, null, "no model to try", 0);
    }

    /// <summary>Drops cards about issues that aren't on the board (the model must not invent keys) and sorts by priority.</summary>
    private static ActionBrief Normalize(ActionBrief b, IReadOnlyList<JiraIssue> board, IReadOnlyList<Settings.TeamMember> team)
    {
        var keys = board.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cards = b.Cards
            .OfType<ActionCard>() // the AI may send null items ("cards":[null])
            .Where(c => !string.IsNullOrWhiteSpace(c.Action))
            .Select(c => c with
            {
                IssueKey = string.IsNullOrWhiteSpace(c.IssueKey) ? null : c.IssueKey.Trim().ToUpperInvariant(),
                Priority = Priorities.Contains(c.Priority?.ToLowerInvariant()) ? c.Priority!.ToLowerInvariant() : "medium",
                Comment = string.IsNullOrWhiteSpace(c.Comment) ? null : c.Comment.Trim(),
            })
            .Select(c => c with { Actions = ValidActions(c, board, team) })
            .Where(c => c.IssueKey is null || keys.Contains(c.IssueKey))
            .OrderBy(c => Array.IndexOf(Priorities, c.Priority))
            .ToList();
        return new ActionBrief(b.Headline, cards);
    }

    /// <summary>
    /// Keeps the AI's buttons that fit the card: issue cards → comment/transition/assign/unassign,
    /// person cards → assign_work/new_task. Max 3, no duplicates. An older card with only a comment gets a comment button.
    /// </summary>
    public static IReadOnlyList<CardAction> ValidActions(ActionCard c, IReadOnlyList<JiraIssue> board, IReadOnlyList<Settings.TeamMember> team)
    {
        var onIssue = c.IssueKey is not null;
        var assignee = onIssue ? board.FirstOrDefault(i => i.Key.Equals(c.IssueKey, StringComparison.OrdinalIgnoreCase))?.Assignee : null;
        var result = new List<CardAction>();
        foreach (var a in (c.Actions ?? []).OfType<CardAction>())
        {
            var type = a.Type?.Trim().ToLowerInvariant() ?? "";
            if (!(onIssue ? Issues.SupportedActions.OnIssue : Issues.SupportedActions.OnPerson).Contains(type)) continue;
            var label = a.Label?.Trim() ?? "";
            CardAction? ok = type switch
            {
                Issues.SupportedActions.Comment when !string.IsNullOrWhiteSpace(a.Comment) =>
                    new(type, Or(label, "Post a comment"), a.Comment.Trim(), null, null),
                Issues.SupportedActions.Transition when !string.IsNullOrWhiteSpace(a.Transition) =>
                    new(type, Or(label, $"Move to {a.Transition.Trim()}"), null, a.Transition.Trim(), null),
                Issues.SupportedActions.Assign when Issues.InsightService.FindMember(a.Assignee, team) is { } m && m.AccountId != assignee?.AccountId =>
                    new(type, Or(label, $"Assign to {m.DisplayName}"), null, null, m.DisplayName),
                Issues.SupportedActions.Unassign when assignee is not null => new(type, Or(label, "Unassign"), null, null, null),
                Issues.SupportedActions.AssignWork => new(type, Or(label, "Give them a task"), null, null, null),
                Issues.SupportedActions.NewTask => new(type, Or(label, "New task for them"), null, null, null),
                _ => null,
            };
            if (ok is not null && !result.Any(x => x.Type == ok.Type && x.Transition == ok.Transition && x.Assignee == ok.Assignee)) result.Add(ok);
            if (result.Count == 3) break;
        }
        if (result.Count == 0 && onIssue && c.Comment is { } legacy)
            result.Add(new CardAction(Issues.SupportedActions.Comment, "Post a comment", legacy, null, null));
        return result;
    }

    private static string Or(string s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s;

    internal static bool TryParse(AskResult r, out ActionBrief? brief)
    {
        brief = null;
        try
        {
            if (r.Json is { } j) brief = j.Deserialize<ActionBrief>(Json);
            else if (!string.IsNullOrWhiteSpace(r.Answer)) brief = JsonSerializer.Deserialize<ActionBrief>(RelayTargets.StripFence(r.Answer), Json);
        }
        catch (JsonException) { return false; }
        return brief is { Headline: not null, Cards: not null };
    }
}

/// <summary>Which Relay targets to try, in order: the lead's model chain (Settings), skipping locked/disabled models.</summary>
public static class RelayTargets
{
    /// <param name="cwd">The model's working folder (one holding a data file it reads); null: Relay's empty scratch folder.</param>
    public static IEnumerable<(ModelRef Model, AskRequest Request)> For(string prompt, JsonElement? schema, CrewSettings s, string? cwd = null) =>
        s.EffectiveChain().Select(m => (m, m.IsAuto
            ? new AskRequest(prompt, BriefService.Route, null, null, BriefService.Mode, schema, Cwd: cwd)
            : new AskRequest(prompt, null, m.Provider, m.Model, BriefService.Mode, schema, Cwd: cwd)));

    public delegate bool Parser<T>(AskResult r, out T? parsed);

    /// <summary>
    /// Asks each model in the chain until one answers with something <paramref name="parse"/> accepts.
    /// Models locked or disabled by <paramref name="health"/> are skipped; failures are reported to it.
    /// </summary>
    /// <summary>Told about each model that failed and how long it took (the app logs it).</summary>
    public static Action<string>? Attempt { get; set; }

    public static async Task<((AskResult Result, T Parsed)? Ok, string? Error)> AskFirstAsync<T>(
        IRelay relay, string prompt, JsonElement? schema, CrewSettings s, Parser<T> parse, CancellationToken ct, IModelHealth? health = null,
        Action<ModelRef>? trying = null, string? cwd = null) where T : class
    {
        // Why each model didn't answer, so the error names them all (not just the last one tried).
        var reasons = new List<string>();
        string? only = null; // the bare error, when just one model was in the running
        static string Short(string s) => (s = s.ReplaceLineEndings(" ").Trim()).Length > 110 ? s[..110] + "…" : s;
        foreach (var (model, req) in For(prompt, schema, s, cwd))
        {
            var now = DateTimeOffset.UtcNow;
            if (health is not null && !health.IsAvailable(model, now, out var why))
            {
                reasons.Add($"{model} is {Short(why ?? "unavailable")}");
                only = $"{model} is {why}";
                continue;
            }
            trying?.Invoke(model); // e.g. a progress line naming the model being asked
            var r = await relay.AskAsync(req, ct);
            if (r.Error is null && parse(r, out var parsed) && parsed is not null)
                return ((r, parsed), null);
            if (r.Error is { } err) health?.ReportFailure(model, err, now);
            Attempt?.Invoke($"{model} failed after {(DateTimeOffset.UtcNow - now).TotalSeconds:0.0} s: {r.Error ?? "invalid answer"}");
            only = r.Error ?? "the model did not return a valid answer";
            reasons.Add($"{model}: {Short(r.Error is { } e ? Failures.Explain(e) : only)}");
        }
        return (null, reasons.Count switch
        {
            0 => "no model available; check Settings → Relay",
            1 => only!,
            _ => "no model answered. " + string.Join(" · ", reasons) + ". Check Settings → Relay.",
        });
    }
    /// <summary>
    /// The text in <paramref name="field"/> of a JSON answer ({"comment": "..."}): from the structured JSON, else from
    /// the answer's text. A model sometimes wraps its answer twice, putting {"comment": "..."} as text inside the field;
    /// that is unwrapped, so the JSON never reaches the user (it was posted to Jira as a comment). Null when there is none.
    /// </summary>
    /// <exception cref="JsonException">The answer's text isn't JSON.</exception>
    public static string? TextField(AskResult r, string field)
    {
        string? text = null;
        if (r.Json is { ValueKind: JsonValueKind.Object } j && j.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String)
            text = v.GetString();
        else if (r.Answer is { } a)
        {
            using var doc = JsonDocument.Parse(StripFence(a));
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(field, out var v2) && v2.ValueKind == JsonValueKind.String)
                text = v2.GetString();
        }
        for (var depth = 0; depth < 3 && text is not null; depth++)
        {
            var inner = StripFence(text).Trim();
            if (!inner.StartsWith('{') || !inner.EndsWith('}')) break;
            try
            {
                using var doc = JsonDocument.Parse(inner);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(field, out var w) || w.ValueKind != JsonValueKind.String) break;
                text = w.GetString();
            }
            catch (JsonException) { break; } // text that only looks like JSON: kept as it is
        }
        return text;
    }

    public static string StripFence(string s)
    {
        s = s.Trim();
        if (!s.StartsWith("```")) return s;
        var start = s.IndexOf('\n');
        var end = s.LastIndexOf("```", StringComparison.Ordinal);
        return start >= 0 && end > start ? s[(start + 1)..end] : s;
    }
}
