using System.Globalization;
using System.Text;
using System.Text.Json;
using Crew.Core.Changes;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Ai;

/// <summary>Prompt and schema for the action cards.</summary>
public static class BriefPrompt
{
    public const int MaxCards = 8;

    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["headline", "cards"],
          "properties": {
            "headline": { "type": "string" },
            "cards": {
              "type": "array",
              "maxItems": 8,
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["issueKey", "person", "issue", "action", "comment", "priority"],
                "properties": {
                  "issueKey": { "type": ["string", "null"] },
                  "person": { "type": "string" },
                  "issue": { "type": "string" },
                  "action": { "type": "string" },
                  "comment": { "type": ["string", "null"] },
                  "priority": { "type": "string", "enum": ["high", "medium", "low"] }
                }
              }
            }
          }
        }
        """).RootElement.Clone();

    public static string Build(IReadOnlyList<JiraIssue> board, IReadOnlyList<CrewEvent> events, IReadOnlyList<TeamMember> team, int staleDays, DateTimeOffset now)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("You help a team lead decide what to follow up on in Jira today.");
        sb.AppendLine($"Today is {now.ToLocalTime().ToString("dddd yyyy-MM-dd HH:mm", inv)}.");
        sb.AppendLine();
        sb.AppendLine("Return JSON matching the schema:");
        sb.AppendLine("- headline: one short sentence on what needs attention most.");
        sb.AppendLine($"- cards: at most {MaxCards} concrete follow-ups, most important first. Each card:");
        sb.AppendLine("  issueKey = the issue it is about (copy the key exactly from the data), or null if it is about a person with nothing in progress;");
        sb.AppendLine("  person = the team member's name as given below;");
        sb.AppendLine("  issue = what is wrong, one sentence with the facts (e.g. \"In Progress for 51 days with no update\", \"no description\");");
        sb.AppendLine("  action = what the lead should do, one imperative sentence (e.g. \"Ask Sam what is left on it\", \"Ask Mona to add acceptance criteria\");");
        sb.AppendLine("  comment = a short, friendly Jira comment the lead can paste on the issue, starting with @ and the person's first name; null if no comment fits;");
        sb.AppendLine("  priority = high (stale a long time, blocking, or empty task), medium, or low.");
        sb.AppendLine("Good reasons for a card: STALE work; NO DESCRIPTION or a very short one (ask what is in the task);");
        sb.AppendLine("many tasks in progress at once; work moved back (e.g. In Review → In Progress); someone with nothing in progress.");
        sb.AppendLine("Only use issues and people listed below. Never invent keys, people or facts. If nothing needs attention, return no cards.");
        sb.AppendLine();
        sb.AppendLine($"TEAM MEMBERS AND IN-PROGRESS WORK (STALE = no update for more than {staleDays} days):");
        foreach (var m in team)
        {
            var mine = board.Where(i => i.Assignee?.AccountId == m.AccountId).ToList();
            sb.AppendLine($"* {m.DisplayName}");
            if (mine.Count == 0) sb.AppendLine("  - nothing in progress");
            foreach (var i in mine)
            {
                var since = i.StatusCategoryChanged ?? i.Updated;
                var flags = new List<string>();
                if (now - i.Updated > TimeSpan.FromDays(staleDays)) flags.Add("STALE");
                if (i.DescriptionChars == 0) flags.Add("NO DESCRIPTION");
                else if (i.DescriptionChars is > 0 and < 80) flags.Add($"SHORT DESCRIPTION ({i.DescriptionChars} chars)");
                var subs = i.SubtasksTotal > 0 ? $", subtasks {i.SubtasksDone}/{i.SubtasksTotal}" : "";
                var prio = i.Priority is null ? "" : $", priority {i.Priority}";
                sb.AppendLine($"  - {i.Key} \"{i.Summary}\" [{i.Status} for {(now - since).TotalDays.ToString("0.#", inv)}d, last update {(now - i.Updated).TotalDays.ToString("0.#", inv)}d ago{prio}{subs}]{(flags.Count > 0 ? " " + string.Join(" ", flags) : "")}");
            }
        }
        sb.AppendLine();
        sb.AppendLine("CHANGES IN THE LAST 24 HOURS (oldest first):");
        var ordered = events.Where(e => e.Kind != EventKind.Notice).OrderBy(e => e.At).ToList();
        if (ordered.Count == 0) sb.AppendLine("- none");
        foreach (var e in ordered)
        {
            var (title, body) = EventText.For(e);
            sb.AppendLine($"- {e.At.ToLocalTime().ToString("MM-dd HH:mm", inv)} {title} — {body}");
        }
        return sb.ToString();
    }
}
