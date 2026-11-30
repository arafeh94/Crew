using System.Globalization;
using System.Text;
using System.Text.Json;
using Crew.Core.Changes;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Ai;

public static class BriefPrompt
{
    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["headline", "members", "risks"],
          "properties": {
            "headline": { "type": "string" },
            "members": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["name", "now", "moved", "risk"],
                "properties": {
                  "name": { "type": "string" },
                  "now": { "type": "string" },
                  "moved": { "type": "string" },
                  "risk": { "type": ["string", "null"] }
                }
              }
            },
            "risks": { "type": "array", "items": { "type": "string" } }
          }
        }
        """).RootElement.Clone();

    public static string Build(IReadOnlyList<JiraIssue> board, IReadOnlyList<CrewEvent> events, IReadOnlyList<TeamMember> team, int staleDays, DateTimeOffset now)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("You write a short daily brief for a team lead about their team's Jira work.");
        sb.AppendLine($"Today is {now.ToLocalTime().ToString("dddd yyyy-MM-dd HH:mm", inv)}.");
        sb.AppendLine();
        sb.AppendLine("Return JSON matching the schema:");
        sb.AppendLine("- headline: one sentence on the state of the team.");
        sb.AppendLine("- members: one entry per team member listed below, in that order. name = the member's name as given;");
        sb.AppendLine("  now = what they are working on (issue keys + a few words), or \"Nothing in progress\";");
        sb.AppendLine("  moved = what changed for them in the last 24 hours, or \"No changes\";");
        sb.AppendLine("  risk = a short risk for this member (stale work, too many tasks in progress, work bouncing back) or null.");
        sb.AppendLine("- risks: team-level risks, at most 3, may be empty.");
        sb.AppendLine("Use only the data below. Do not invent issues or people. Be terse.");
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
                var stale = now - i.Updated > TimeSpan.FromDays(staleDays) ? " STALE" : "";
                var subs = i.SubtasksTotal > 0 ? $", subtasks {i.SubtasksDone}/{i.SubtasksTotal}" : "";
                var prio = i.Priority is null ? "" : $", priority {i.Priority}";
                sb.AppendLine($"  - {i.Key} \"{i.Summary}\" [{i.Status} for {(now - since).TotalDays.ToString("0.#", inv)}d, last update {i.Updated.ToLocalTime().ToString("yyyy-MM-dd HH:mm", inv)}{prio}{subs}]{stale}");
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
