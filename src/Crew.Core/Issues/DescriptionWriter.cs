using System.Text;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>
/// The AI button in the description editor: improves the lead's text, or writes a description from the title
/// and discussion when the box is empty. Nothing is saved; the text goes back into the box.
/// </summary>
public static class DescriptionWriter
{
    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": { "description": { "type": "string" } },
          "required": ["description"]
        }
        """).RootElement;

    public static async Task<WrittenComment> WriteAsync(IRelay relay, IssueDetail issue, string draft, CrewSettings s, CancellationToken ct, IModelHealth? health = null)
    {
        var prompt = Prompt(issue, draft, s.Team, DateTimeOffset.UtcNow);
        var (ok, error) = await RelayTargets.AskFirstAsync<string>(relay, prompt, Schema, s, TryParse, ct, health);
        return ok is { } r ? new WrittenComment(KeepImages(draft, r.Parsed), null) : new WrittenComment(null, error);
    }

    public static string Prompt(IssueDetail issue, string draft, IReadOnlyList<TeamMember> team, DateTimeOffset now)
    {
        var b = new StringBuilder();
        b.AppendLine("You write Jira issue descriptions for a software team lead, for the developer who will do the work.");
        b.AppendLine(string.IsNullOrWhiteSpace(draft)
            ? "Task: write the description from the title and the discussion: what needs doing and why, in a few sentences. Add a checklist block titled \"Done when\" only if the discussion states acceptance criteria. Never invent details."
            : "Task: improve the lead's description below. Keep its meaning, facts and requests; fix spelling and wording, make it clear and specific, and give it structure with Crew blocks where the text has that shape: the components or pieces it lists become a parts block (\"Title - note\" per line), a scope list (\"Scope\", \"Initial scope\", \"In scope\") a scope block of in: lines, ordered steps a steps block, acceptance criteria or \"done when\" bullets a checklist block titled \"Done when\", a bug's steps with expected and actual a repro block, a warning or decision a callout, files, endpoints and linked issue keys their blocks. Keep the opening sentence or two as a plain paragraph, and leave other lists as \"- \" bullets. Do not add requirements it doesn't state.");
        b.AppendLine("Formatting: Crew turns this Markdown subset into real Jira formatting:");
        b.AppendLine("- `inline code` for identifiers, field/column names, file paths and values; fenced code blocks with a language for multi-line code.");
        b.AppendLine("- \"- \" bullets or \"1. \" numbered lines for lists; **bold** for the one to three facts per paragraph a reader must not miss (Crew shows them in colour), never whole sentences; a blank line between paragraphs. No headings, tables or link markup.");
        b.AppendLine("- Keep every [image: ...] token exactly as written, in the same place. Keep URLs and @mentions as they are.");
        b.AppendLine("- Keep every :::crew block the draft has (fix its wording only), and use one where it fits, as below.");
        b.AppendLine(DescriptionBlocks.PromptGuide);
        b.AppendLine("Write about the work, not about the draft. Same language as the draft (or English).");
        b.AppendLine("Answer as JSON: {\"description\": \"...\"}");
        b.AppendLine();
        b.AppendLine("Team handles:");
        foreach (var (handle, m) in Handles.For(team)) b.AppendLine($"- @{handle} = {m.DisplayName}");
        b.AppendLine();
        b.AppendLine($"Issue {issue.Key}: {issue.Summary}");
        b.AppendLine($"Type: {issue.Type ?? "?"} · Status: {issue.Status} · Assignee: {issue.Assignee?.DisplayName ?? "unassigned"}");
        var recent = issue.Comments.OrderBy(c => c.Created).TakeLast(CommentWriter.RecentComments).ToList();
        if (recent.Count > 0)
        {
            b.AppendLine("Recent comments, oldest first:");
            foreach (var c in recent)
                b.AppendLine($"- {c.Author?.DisplayName ?? "?"}: {Cut(c.Text, CommentWriter.MaxCommentChars)}");
        }
        if (!string.IsNullOrWhiteSpace(draft))
        {
            b.AppendLine();
            b.AppendLine("Lead's description:");
            b.AppendLine(draft.Trim());
        }
        return b.ToString();
    }

    /// <summary>Image tokens the AI dropped are put back at the end, so no image is lost.</summary>
    public static string KeepImages(string draft, string written)
    {
        var missing = Adf.ImageTokens.Matches(draft).Select(m => m.Value)
            .Where(t => !written.Contains(t, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        return missing.Count == 0 ? written : written.TrimEnd() + "\n\n" + string.Join("\n", missing);
    }

    public static bool TryParse(AskResult r, out string? text)
    {
        text = null;
        try
        {
            if (r.Json is { ValueKind: JsonValueKind.Object } j && j.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String)
                text = d.GetString();
            else if (r.Answer is { } a)
            {
                using var doc = JsonDocument.Parse(RelayTargets.StripFence(a));
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("description", out var d2) && d2.ValueKind == JsonValueKind.String) text = d2.GetString();
            }
        }
        catch (JsonException) { return false; }
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) { text = null; return false; }
        if (text.Length > DescriptionService.MaxLength) text = text[..DescriptionService.MaxLength];
        return true;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s.Trim() : s[..max].TrimEnd() + "…";
}
