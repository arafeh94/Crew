using System.Globalization;
using System.Text;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>Everything Crew reads about one issue for the issue window and the AI.</summary>
/// <param name="Git">What the lead's local repos say about the issue (null when no repos are set).</param>
public record IssueContext(IssueDetail Issue, IReadOnlyList<ChangeHistory> History, IReadOnlyList<Transition> Transitions, Git.GitFacts? Git = null);

/// <summary>Actions Crew can carry out. The AI may only pick from these.</summary>
public static class SupportedActions
{
    public const string Comment = "comment";
    public const string Transition = "transition";
    public const string Assign = "assign";
    public const string Unassign = "unassign";
    /// <summary>Person cards: hand them an existing unassigned To Do issue (the lead picks which).</summary>
    public const string AssignWork = "assign_work";
    /// <summary>Person cards: open the New issue box with "@task @person".</summary>
    public const string NewTask = "new_task";

    public static readonly string[] OnIssue = [Comment, Transition, Assign, Unassign];
    public static readonly string[] OnPerson = [AssignWork, NewTask];
}

/// <summary>A validated, ready-to-run action. Exactly the fields its Type needs are set.</summary>
public record SuggestedAction(string Type, string Label, string Reason, string? Comment, Transition? Transition, TeamMember? Assignee);

/// <summary>The longer "More detail" write-up for one issue.</summary>
public record ExtendedInsight(string About, string State, string History, IReadOnlyList<string> OpenQuestions, IReadOnlyList<string> NextSteps,
    string? DraftedBy = null, string? Unavailable = null, bool Cached = false, DateTimeOffset? At = null, IReadOnlyList<string>? Signals = null);

public record IssueInsight(string? Summary, string Health, IReadOnlyList<SuggestedAction> Actions, string? DraftedBy, string? Unavailable,
    bool Cached = false, DateTimeOffset? At = null);

public class InsightService(IJiraClient jira, IRelay relay, IModelHealth? health = null)
{
    public const int MinActions = 3, MaxActions = 6;
    private const int DescriptionMax = 4000;
    private const int CommentMax = 600;
    private const int CommentsShown = 10;
    private const int HistoryShown = 30;
    private static readonly string[] Healths = ["critical", "at-risk", "ok"];

    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["summary", "health", "actions"],
          "properties": {
            "summary": { "type": "string" },
            "health": { "type": "string", "enum": ["critical", "at-risk", "ok"] },
            "actions": {
              "type": "array",
              "maxItems": 6,
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["type", "label", "reason", "comment", "transition", "assignee"],
                "properties": {
                  "type": { "type": "string", "enum": ["comment", "transition", "assign", "unassign"] },
                  "label": { "type": "string" },
                  "reason": { "type": "string" },
                  "comment": { "type": ["string", "null"] },
                  "transition": { "type": ["string", "null"] },
                  "assignee": { "type": ["string", "null"] }
                }
              }
            }
          }
        }
        """).RootElement.Clone();

    public async Task<IssueContext> LoadAsync(string issueKey, CancellationToken ct)
    {
        var key = issueKey.Trim().ToUpperInvariant();
        var issue = jira.GetIssueAsync(key, ct);
        var history = jira.ChangelogAsync(key, ct);
        var transitions = jira.TransitionsAsync(key, ct);
        await Task.WhenAll(issue, history, transitions);
        return new IssueContext(issue.Result, history.Result, transitions.Result);
    }

    public async Task<IssueInsight> AnalyzeAsync(IssueContext ctx, CrewSettings s, DateTimeOffset now, CancellationToken ct)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Issue insight", ctx.Issue.Key);
        var (ok, error) = await RelayTargets.AskFirstAsync<RawInsight>(relay, Prompt(ctx, s, now), Schema, s, TryParse, ct, health);
        if (ok is not { } r) return new IssueInsight(null, "ok", [], null, $"AI unavailable: {error}");
        return Validate(r.Parsed, ctx, s) with { DraftedBy = $"{r.Result.Provider}/{r.Result.Model}" };
    }

    internal sealed record RawAction(string? Type, string? Label, string? Reason, string? Comment, string? Transition, string? Assignee);
    internal sealed record RawInsight(string? Summary, string? Health, IReadOnlyList<RawAction>? Actions);

    /// <summary>Keeps only actions Crew can run on this issue right now; fills the transition and person they refer to.</summary>
    internal static IssueInsight Validate(RawInsight raw, IssueContext ctx, CrewSettings s)
    {
        var actions = new List<SuggestedAction>();
        foreach (var a in (raw.Actions ?? []).OfType<RawAction>()) // the AI may send null items
        {
            var type = a.Type?.Trim().ToLowerInvariant();
            var label = a.Label?.Trim() ?? "";
            var reason = a.Reason?.Trim() ?? "";
            SuggestedAction? ok = type switch
            {
                SupportedActions.Comment when !string.IsNullOrWhiteSpace(a.Comment) =>
                    new(type, Or(label, "Post a comment"), reason, a.Comment.Trim(), null, null),
                SupportedActions.Transition when FindTransition(a.Transition, ctx.Transitions) is { } t =>
                    new(type, Or(label, $"Move to {t.ToStatus}"), reason, null, t, null),
                SupportedActions.Assign when FindMember(a.Assignee, s.Team) is { } m && m.AccountId != ctx.Issue.Assignee?.AccountId =>
                    new(type, Or(label, $"Assign to {m.DisplayName}"), reason, null, null, m),
                SupportedActions.Unassign when ctx.Issue.Assignee is not null =>
                    new(type, Or(label, "Unassign"), reason, null, null, null),
                _ => null,
            };
            if (ok is not null && !actions.Any(x => x.Type == ok.Type && x.Transition?.Id == ok.Transition?.Id && x.Assignee?.AccountId == ok.Assignee?.AccountId))
                actions.Add(ok);
            if (actions.Count == MaxActions) break;
        }
        var health = Healths.Contains(raw.Health?.ToLowerInvariant()) ? raw.Health!.ToLowerInvariant() : "at-risk";
        return new IssueInsight(string.IsNullOrWhiteSpace(raw.Summary) ? null : Short(raw.Summary.Trim()), health, actions, null, null);
    }

    /// <summary>
    /// A fixed rule over the AI's picks: an issue whose branch is merged into dev, and that hasn't reached review yet
    /// (still To Do or In Progress), gets "Move to In Review" as its first suggestion (moved up when the AI picked it).
    /// </summary>
    public static IssueInsight WithReviewRule(IssueInsight ins, IssueContext ctx)
    {
        if (ctx.Git?.Branches.FirstOrDefault(b => b.Into.Any(IsDev)) is not { } merged) return ins;
        var status = ctx.Issue.Status;
        if (ctx.Issue.StatusCategory is "done" || Reviewish(status)) return ins;
        var review = ctx.Transitions.FirstOrDefault(t => t.ToStatus.Equals("In Review", StringComparison.OrdinalIgnoreCase))
            ?? ctx.Transitions.FirstOrDefault(t => t.ToStatus.Contains("review", StringComparison.OrdinalIgnoreCase) && t.ToCategory != "done");
        if (review is null) return ins;
        var picked = ins.Actions.FirstOrDefault(a => a.Type == SupportedActions.Transition && a.Transition?.Id == review.Id);
        var first = picked ?? new SuggestedAction(SupportedActions.Transition, $"Move to {review.ToStatus}",
            $"{merged.Name} is merged into dev.", null, review, null);
        var actions = ins.Actions.Where(a => a != picked).Prepend(first).Take(MaxActions).ToList();
        return ins with { Actions = actions };

        static bool IsDev(string branch) => branch.Equals("dev", StringComparison.OrdinalIgnoreCase) || branch.Equals("develop", StringComparison.OrdinalIgnoreCase);
        // In review or past it (QA, UAT, testing): moving it back to review would be wrong.
        static bool Reviewish(string s) => new[] { "review", "qa", "uat", "test" }.Any(w => s.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    public static Transition? FindTransition(string? name, IReadOnlyList<Transition> transitions)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim();
        // A move's ID first: it is unique, and several moves can share a name (every move out of Paused is "Resume").
        return transitions.FirstOrDefault(t => t.Id == name)
            ?? transitions.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? transitions.FirstOrDefault(t => t.ToStatus.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public static readonly JsonElement ExtendedSchema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["about", "state", "history", "openQuestions", "nextSteps", "signals"],
          "properties": {
            "about": { "type": "string" },
            "state": { "type": "string" },
            "history": { "type": "string" },
            "openQuestions": { "type": "array", "items": { "type": "string" }, "maxItems": 6 },
            "nextSteps": { "type": "array", "items": { "type": "string" }, "maxItems": 5 },
            "signals": { "type": "array", "items": { "type": "string" }, "maxItems": 4 }
          }
        }
        """).RootElement.Clone();

    private sealed record RawExtended(string? About, string? State, string? History, IReadOnlyList<string>? OpenQuestions, IReadOnlyList<string>? NextSteps, IReadOnlyList<string>? Signals);

    /// <summary>The longer write-up: what it is, where it stands, history highlights, open questions, next steps.</summary>
    public async Task<ExtendedInsight> ExplainAsync(IssueContext ctx, CrewSettings s, DateTimeOffset now, CancellationToken ct)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Issue insight", ctx.Issue.Key);
        var (ok, error) = await RelayTargets.AskFirstAsync<RawExtended>(relay, ExtendedPrompt(ctx, s, now), ExtendedSchema, s,
            (AskResult r, out RawExtended? v) =>
            {
                v = null;
                try
                {
                    if (r.Json is { } j) v = j.Deserialize<RawExtended>(BriefService.Json);
                    else if (!string.IsNullOrWhiteSpace(r.Answer)) v = JsonSerializer.Deserialize<RawExtended>(RelayTargets.StripFence(r.Answer), BriefService.Json);
                }
                catch (JsonException) { return false; }
                return v is { About: not null };
            }, ct, health);
        if (ok is not { } hit) return new ExtendedInsight("", "", "", [], [], null, $"AI unavailable: {error}");
        var x = hit.Parsed;
        static IReadOnlyList<string> Clean(IReadOnlyList<string>? l) => (l ?? []).OfType<string>().Select(t => t.Trim().TrimStart('-', '•', ' ')).Where(t => t.Length > 0).ToList();
        return new ExtendedInsight(x.About?.Trim() ?? "", x.State?.Trim() ?? "", x.History?.Trim() ?? "", Clean(x.OpenQuestions), Clean(x.NextSteps),
            $"{hit.Result.Provider}/{hit.Result.Model}", Signals: Clean(x.Signals));
    }

    public static string ExtendedPrompt(IssueContext ctx, CrewSettings s, DateTimeOffset now)
    {
        var full = Prompt(ctx, s, now);
        var facts = full[full.IndexOf("ISSUE ", StringComparison.Ordinal)..];
        var sb = new StringBuilder();
        sb.AppendLine("You explain one Jira issue to a team lead who has a few minutes to understand it fully.");
        sb.AppendLine($"Today is {now.ToLocalTime().ToString("dddd yyyy-MM-dd", CultureInfo.InvariantCulture)}.");
        sb.AppendLine("Return JSON matching the schema, plain text except for highlights:");
        sb.AppendLine(Ai.Highlights.Instruction("every section and list item"));
        sb.AppendLine("- about: 2–3 sentences on what the issue is for and what done looks like.");
        sb.AppendLine("- state: 2–3 sentences on where it stands now: who has it, how long, what is finished and what is not.");
        sb.AppendLine("- history: 2–4 sentences on the important moments (status moves, reassignments, decisions in comments).");
        sb.AppendLine("- openQuestions: the questions still unanswered (from the description and comments); empty if none.");
        sb.AppendLine("- nextSteps: 1–4 concrete next steps, each one short imperative sentence.");
        sb.AppendLine("- signals: tone and sentiment worth knowing from the comments and description: frustration, someone repeating a");
        sb.AppendLine("  request, warnings, pressure from a deadline. Each one short, with who said it and a brief quote. Empty if none.");
        sb.AppendLine("Use only the facts below. Never invent people, dates or decisions.");
        sb.AppendLine();
        sb.Append(facts);
        return sb.ToString();
    }

    public static TeamMember? FindMember(string? name, IReadOnlyList<TeamMember> team)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim().TrimStart('@');
        return team.FirstOrDefault(m => m.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? Handles.Resolve(name, team).Member
            ?? Handles.Resolve(name.Split(' ', '.', '_')[0], team).Member;
    }

    public static string Prompt(IssueContext ctx, CrewSettings s, DateTimeOffset now)
    {
        var inv = CultureInfo.InvariantCulture;
        var i = ctx.Issue;
        string Ago(DateTimeOffset t) => (now - t).TotalDays.ToString("0.#", inv) + "d ago";
        var sb = new StringBuilder();
        sb.AppendLine("You help a team lead decide what to do about one Jira issue.");
        sb.AppendLine($"Today is {now.ToLocalTime().ToString("dddd yyyy-MM-dd HH:mm", inv)}.");
        sb.AppendLine();
        sb.AppendLine("Return JSON matching the schema:");
        sb.AppendLine("- summary: AT MOST 2 short sentences, about 35 words in total: where it stands and what is blocking or missing.");
        sb.AppendLine("  Do not restate the description, the title, dates or the history; the lead sees those already. No markdown.");
        sb.AppendLine("- health: critical (long stale, blocked, high priority with no progress, or unclear and stuck), at-risk (slowing down, unanswered questions, thin description), ok.");
        sb.AppendLine($"- actions: {MinActions} to {MaxActions} actions (at least {MinActions}: the lead wants options to pick from), most useful first, each a different move, chosen ONLY from these types:");
        sb.AppendLine("    comment    = post a comment on the issue. Put the full text in \"comment\": short, friendly, specific; start with the @handle (from TEAM below, written exactly, no spaces) of the person who should answer.");
        sb.AppendLine("    transition = move the issue. Put in \"transition\" one name EXACTLY from AVAILABLE TRANSITIONS below (e.g. to close it, use the transition to Done).");
        sb.AppendLine("    assign     = reassign. Put in \"assignee\" one name EXACTLY from TEAM below.");
        sb.AppendLine("    unassign   = remove the assignee.");
        sb.AppendLine("  label = button text, imperative, max 6 words (e.g. \"Ask Sam for an update\", \"Close as done\"). reason = one sentence on why.");
        sb.AppendLine("  Set unused fields to null.");
        sb.AppendLine("  READ THE COMMENTS: if a recent comment says the work is finished, tested, merged, deployed, verified or no longer needed,");
        sb.AppendLine("  the first action should be a transition to Done (or to the review/testing status if only testing is left), with the comment as the reason.");
        sb.AppendLine("  Otherwise recommend closing only if the history shows the work is finished or abandoned. Use comments to spot blockers and unanswered questions.");
        sb.AppendLine("  " + Ai.BriefPrompt.LeadRule);
        sb.AppendLine("  " + Ai.BriefPrompt.GitRule);
        sb.AppendLine("Use only the facts below. Never invent people, statuses or events.");
        sb.AppendLine(Ai.Highlights.Instruction("summary and each action's reason"));
        sb.AppendLine();
        sb.AppendLine($"ISSUE {i.Key} ({i.Type ?? "issue"}): {i.Summary}");
        sb.AppendLine($"Status: {i.Status} (since {Ago(i.StatusCategoryChanged ?? i.Updated)}) · Priority: {i.Priority ?? "none"} · Assignee: {i.Assignee?.DisplayName ?? "unassigned"} · Reporter: {i.Reporter?.DisplayName ?? "unknown"}");
        sb.AppendLine($"Created {Ago(i.Created)} · last updated {Ago(i.Updated)} · {i.CommentTotal} comment(s)");
        sb.AppendLine();
        sb.AppendLine("DESCRIPTION:");
        sb.AppendLine(i.Description.Length == 0 ? "(empty)" : Clip(i.Description, DescriptionMax));
        sb.AppendLine();
        sb.AppendLine($"HISTORY (status, assignee, priority, resolution changes; newest last, up to {HistoryShown}):");
        var history = ctx.History
            .SelectMany(h => h.Items.Where(x => x.Field.ToLowerInvariant() is "status" or "assignee" or "priority" or "resolution").Select(x => (h, x)))
            .OrderBy(p => p.h.Created).TakeLast(HistoryShown).ToList();
        if (history.Count == 0) sb.AppendLine("- none");
        foreach (var (h, x) in history)
            sb.AppendLine($"- {h.Created.ToLocalTime().ToString("yyyy-MM-dd", inv)} {h.Author?.DisplayName ?? "Jira"}: {x.Field} {x.FromText ?? "none"} → {x.ToText ?? "none"}");
        sb.AppendLine();
        sb.AppendLine($"COMMENTS (newest last, up to {CommentsShown}):");
        var comments = i.Comments.OrderBy(c => c.Created).TakeLast(CommentsShown).ToList();
        if (comments.Count == 0) sb.AppendLine("- none");
        foreach (var c in comments)
            sb.AppendLine($"- {c.Created.ToLocalTime().ToString("yyyy-MM-dd", inv)} {Ai.BriefPrompt.Who(c.Author, s.MyAccountId)}: {Clip(c.Text.Replace('\n', ' '), CommentMax)}");
        sb.AppendLine();
        if (ctx.Git is { } git)
        {
            sb.AppendLine("GIT (from the team's repositories; reliable evidence of the code's state):");
            sb.AppendLine(git.Any ? git.ForPrompt(now).TrimEnd() : "- no branch or commit mentions this issue");
            sb.AppendLine();
        }
        sb.AppendLine("AVAILABLE TRANSITIONS (name → resulting status):");
        if (ctx.Transitions.Count == 0) sb.AppendLine("- none");
        foreach (var t in ctx.Transitions) sb.AppendLine($"- {t.Name} → {t.ToStatus}");
        sb.AppendLine();
        sb.AppendLine("TEAM (people you may mention or assign):");
        foreach (var (handle, m) in Handles.For(s.Team)) sb.AppendLine($"- {m.DisplayName} (tag: @{handle})");
        return sb.ToString();
    }

    public const int SummaryMax = 260;

    /// <summary>Keeps the summary short even if the model rambles: whole sentences up to ~260 characters.</summary>
    public static string Short(string s)
    {
        if (s.Length <= SummaryMax) return s;
        var cut = s.LastIndexOfAny(['.', '!', '?'], SummaryMax);
        return cut > 60 ? s[..(cut + 1)] : s[..SummaryMax].TrimEnd() + "…";
    }

    private static string Or(string s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s;

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private static bool TryParse(AskResult r, out RawInsight? parsed)
    {
        parsed = null;
        try
        {
            if (r.Json is { } j) parsed = j.Deserialize<RawInsight>(BriefService.Json);
            else if (!string.IsNullOrWhiteSpace(r.Answer)) parsed = JsonSerializer.Deserialize<RawInsight>(RelayTargets.StripFence(r.Answer), BriefService.Json);
        }
        catch (JsonException) { return false; }
        return parsed is not null;
    }
}
