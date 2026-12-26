using System.Text.Json;
using Crew.Core.Board;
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

/// <summary>One thing the person using Crew should do, about one of their issues (or, in older briefs, a person).</summary>
public record ActionCard(
    string? IssueKey,
    string Person,
    string Issue,
    string Action,
    string? Comment,
    string Priority,
    IReadOnlyList<CardAction>? Actions = null,
    string? Role = null);

/// <summary>The AI's action list. Replaces the old prose team brief.</summary>
/// <param name="Mine">About the person's own issues. False in one saved by an older Crew, which followed up on the whole team: not shown any more.</param>
public record ActionBrief(string Headline, IReadOnlyList<ActionCard> Cards, bool Mine = false);

/// <summary>Cached = reused from an identical earlier request (no AI call); At = when the answer was made.</summary>
public record BriefOutcome(ActionBrief? Brief, string? Provider, string? Model, string? Unavailable, bool Cached = false, DateTimeOffset? At = null);

public class BriefService(IRelay relay, IModelHealth? health = null)
{
    public const string Route = "team-watch";
    public const string Mode = "readonly";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] Priorities = ["high", "medium", "low"];

    /// <param name="mine">Every open issue the person holds a role on (<see cref="MyDeadlines.Of"/>).</param>
    /// <param name="me">The person using Crew.</param>
    public async Task<BriefOutcome> GenerateAsync(IReadOnlyList<MyDeadline> mine, TeamMember me, IReadOnlyList<CrewEvent> last24h, CrewSettings s, DateTimeOffset now, CancellationToken ct,
        IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>? comments = null, IReadOnlyDictionary<string, Git.GitFacts>? git = null,
        Func<JiraIssue, IReadOnlyList<string>?>? moves = null)
    {
        var picked = BriefPrompt.Pick(mine, comments, me.AccountId, now);
        if (picked.Count == 0) return new BriefOutcome(new ActionBrief("", [], Mine: true), "Crew", "", null);
        using var aiLabel = Crew.Core.Ai.AiLog.As("AI suggested actions");
        // One prompt holding the data: a model handed it in files spent its time searching them (two or three tool
        // rounds, 22 s); read at once it answers in about 8 s. Relay sends a long prompt on stdin (antigravity, Claude).
        var prompt = BriefPrompt.Build(picked, me, last24h, s.Team, now, comments, git, moves);
        var (r, error) = await RelayTargets.AskFirstAsync<ActionBrief>(relay, prompt, BriefPrompt.Schema, s, TryParse, ct, health, job: AiJob.Report);
        return r is { } ok
            ? new BriefOutcome(Normalize(ok.Parsed, picked, s.Team, key => BriefPrompt.AlreadyAsked(key, comments, me.AccountId, now), moves), ok.Result.Provider, ok.Result.Model, null)
            : new BriefOutcome(null, null, null, $"Actions unavailable: {error}");
    }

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

    /// <summary>
    /// Sorts by priority and drops what the prompt forbids but a model may still write: a card about an issue that isn't
    /// the person's, a comment where theirs was the last word (<paramref name="alreadyAsked"/>), and a card left with
    /// nothing to click.
    /// </summary>
    private static ActionBrief Normalize(ActionBrief b, IReadOnlyList<MyDeadline> mine, IReadOnlyList<TeamMember> team, Func<string, bool> alreadyAsked,
        Func<JiraIssue, IReadOnlyList<string>?>? moves)
    {
        var issues = mine.Select(d => d.Issue).ToList();
        var byKey = mine.ToDictionary(d => d.Issue.Key, StringComparer.OrdinalIgnoreCase);
        // A status the issue can't go to from here would only fail when clicked.
        bool Runs(CardAction a, string key) => a.Type switch
        {
            Issues.SupportedActions.Comment => !alreadyAsked(key),
            Issues.SupportedActions.Transition => moves?.Invoke(byKey[key].Issue) is not { Count: > 0 } to || to.Contains(a.Transition, StringComparer.OrdinalIgnoreCase),
            _ => true,
        };
        var cards = b.Cards
            .OfType<ActionCard>() // the AI may send null items ("cards":[null])
            .Where(c => !string.IsNullOrWhiteSpace(c.Action) && !string.IsNullOrWhiteSpace(c.IssueKey))
            .Select(c => c with
            {
                IssueKey = c.IssueKey!.Trim().ToUpperInvariant(),
                Priority = Priorities.Contains(c.Priority?.ToLowerInvariant()) ? c.Priority!.ToLowerInvariant() : "medium",
                Comment = string.IsNullOrWhiteSpace(c.Comment) ? null : c.Comment.Trim(),
            })
            .Where(c => byKey.ContainsKey(c.IssueKey!))
            .Select(c => c with
            {
                Role = BriefPrompt.RoleOf(byKey[c.IssueKey!], c.Role),
                Actions = ValidActions(c, issues, team).Where(a => Runs(a, c.IssueKey!)).ToList(),
            })
            .Where(c => c.Actions!.Count > 0)
            .DistinctBy(c => c.IssueKey) // one card per issue
            .OrderBy(c => Array.IndexOf(Priorities, c.Priority))
            .ToList();
        // The headline is about the first card the AI wrote: with cards dropped it could name one that isn't there.
        var headline = cards.Count == 0 ? "" : cards.Count == b.Cards.Count ? b.Headline : $"{cards[0].IssueKey}: {cards[0].Issue}";
        return new ActionBrief(headline, cards, Mine: true);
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
    /// <param name="tools">The model may look things up; without, it answers from the prompt alone (most of Crew's asks).</param>
    public static IEnumerable<(ModelRef Model, AskRequest Request)> For(string prompt, JsonElement? schema, CrewSettings s, AiJob job = AiJob.Default, bool tools = false) =>
        s.ChainFor(job).Select(m => (m, m.IsAuto
            ? new AskRequest(prompt, BriefService.Route, null, null, BriefService.Mode, schema, Tools: tools)
            : new AskRequest(prompt, null, m.Provider, m.Model, BriefService.Mode, schema, Tools: tools)));

    public delegate bool Parser<T>(AskResult r, out T? parsed);

    /// <summary>
    /// Asks each model in the chain until one answers with something <paramref name="parse"/> accepts.
    /// Models locked or disabled by <paramref name="health"/> are skipped; failures are reported to it.
    /// <paramref name="shape"/> fits the request to the model about to be asked (its mode, folder, prompt). The prompt
    /// holds every fact and the model gets no tools, unless <paramref name="tools"/>.
    /// </summary>
    /// <summary>Told about each model that failed and how long it took (the app logs it).</summary>
    public static Action<string>? Attempt { get; set; }

    public static async Task<((AskResult Result, T Parsed)? Ok, string? Error)> AskFirstAsync<T>(
        IRelay relay, string prompt, JsonElement? schema, CrewSettings s, Parser<T> parse, CancellationToken ct, IModelHealth? health = null,
        Action<ModelRef>? trying = null, AiJob job = AiJob.Default, Func<ModelRef, AskRequest, AskRequest>? shape = null, bool tools = false) where T : class
    {
        // Why each model didn't answer, so the error names them all (not just the last one tried).
        var reasons = new List<string>();
        string? only = null; // the bare error, when just one model was in the running
        static string Short(string s) => (s = s.ReplaceLineEndings(" ").Trim()).Length > 110 ? s[..110] + "…" : s;
        foreach (var (model, req) in For(prompt, schema, s, job, tools))
        {
            var now = DateTimeOffset.UtcNow;
            if (health is not null && !health.IsAvailable(model, now, out var why))
            {
                reasons.Add($"{model} is {Short(why ?? "unavailable")}");
                only = $"{model} is {why}";
                continue;
            }
            trying?.Invoke(model); // e.g. a progress line naming the model being asked
            var r = await relay.AskAsync(shape?.Invoke(model, req) ?? req, ct);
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
