using System.Text;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>The AI's comment, or why there is none.</summary>
public record WrittenComment(string? Text, string? Error);

/// <summary>
/// The AI button next to Send: writes a comment for the issue from scratch, or improves the lead's draft,
/// using the issue's details and recent comments. Nothing is posted; the text goes back into the box.
/// </summary>
public static class CommentWriter
{
    public const int MaxDescription = 2000;
    public const int MaxCommentChars = 500;
    public const int RecentComments = 8;

    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": { "comment": { "type": "string" } },
          "required": ["comment"]
        }
        """).RootElement;

    public static async Task<WrittenComment> WriteAsync(IRelay relay, IssueDetail issue, string draft, CrewSettings s, CancellationToken ct, IModelHealth? health = null)
    {
        var prompt = Prompt(issue, draft, s.Team, DateTimeOffset.UtcNow);
        var (ok, error) = await RelayTargets.AskFirstAsync<string>(relay, prompt, Schema, s, TryParse, ct, health);
        return ok is { } r ? new WrittenComment(r.Parsed, null) : new WrittenComment(null, error);
    }

    public static string Prompt(IssueDetail issue, string draft, IReadOnlyList<TeamMember> team, DateTimeOffset now)
    {
        var b = new StringBuilder();
        b.AppendLine("You write Jira comments for a software team lead. Write as the lead, in first person.");
        b.AppendLine(string.IsNullOrWhiteSpace(draft)
            ? "Task: write a short, useful comment for this issue (1 to 4 sentences, or a short list), based on its current state and the recent discussion."
            : "Task: improve the lead's draft below. Keep its meaning, intent, length and any @mentions; fix wording and make it clear, specific and polite. Do not add new requests the draft doesn't make.");
        b.AppendLine("Formatting: Crew turns this Markdown subset into real Jira formatting, so use it where it helps and never strip it:");
        b.AppendLine("- `inline code` for identifiers, field/column names, function calls, file paths and values (e.g. `can_reset_students_password`, `membership_permission.have(...)`).");
        b.AppendLine("- fenced code blocks with a language for multi-line code, SQL, JSON or commands: ```python ... ``` (fix obvious syntax and indentation, keep the logic).");
        b.AppendLine("- \"- \" bullet lines or \"1. \" numbered lines when listing several steps or requirements; **bold** only for a key word.");
        b.AppendLine("- blank line between paragraphs. Keep the draft's existing structure (paragraphs, lists, code) and improve it. No headings, tables or links markup.");
        b.AppendLine("Rules: no greeting or sign-off. To tag someone write @handle using only the handles listed below. Tag the assignee when asking them something. Same language as the draft (or English).");
        b.AppendLine("Answer as JSON: {\"comment\": \"...\"}");
        b.AppendLine();

        b.AppendLine("Team handles:");
        foreach (var (handle, m) in Handles.For(team)) b.AppendLine($"- @{handle} = {m.DisplayName}");
        b.AppendLine();

        b.AppendLine($"Issue {issue.Key}: {issue.Summary}");
        b.AppendLine($"Type: {issue.Type ?? "?"} · Status: {issue.Status} · Priority: {issue.Priority ?? "?"}");
        b.AppendLine($"Assignee: {issue.Assignee?.DisplayName ?? "unassigned"} · Reporter: {issue.Reporter?.DisplayName ?? "?"}");
        b.AppendLine($"Created {Days(now - issue.Created)} ago, last updated {Days(now - issue.Updated)} ago.");
        b.AppendLine("Description:");
        b.AppendLine(string.IsNullOrWhiteSpace(issue.Description) ? "(empty)" : Cut(issue.Description, MaxDescription));
        b.AppendLine();

        var recent = issue.Comments.OrderBy(c => c.Created).TakeLast(RecentComments).ToList();
        b.AppendLine(recent.Count == 0 ? "No comments yet." : "Recent comments, oldest first:");
        foreach (var c in recent)
            b.AppendLine($"- {c.Author?.DisplayName ?? "?"}, {Days(now - c.Created)} ago: {Cut(c.Text, MaxCommentChars)}");

        if (!string.IsNullOrWhiteSpace(draft))
        {
            b.AppendLine();
            b.AppendLine("Lead's draft:");
            b.AppendLine(draft.Trim());
        }
        return b.ToString();
    }

    public static bool TryParse(AskResult r, out string? text)
    {
        text = null;
        try
        {
            if (r.Json is { ValueKind: JsonValueKind.Object } j && j.TryGetProperty("comment", out var c) && c.ValueKind == JsonValueKind.String)
                text = c.GetString();
            else if (r.Answer is { } a)
            {
                using var doc = JsonDocument.Parse(RelayTargets.StripFence(a));
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("comment", out var c2) && c2.ValueKind == JsonValueKind.String) text = c2.GetString();
            }
        }
        catch (JsonException) { return false; }
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) { text = null; return false; }
        if (text.Length > CommentService.MaxLength) text = text[..CommentService.MaxLength];
        return true;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s.Trim() : s[..max].TrimEnd() + "…";

    private static string Days(TimeSpan t) => t.TotalDays >= 1 ? $"{(int)t.TotalDays}d" : t.TotalHours >= 1 ? $"{(int)t.TotalHours}h" : "<1h";
}
