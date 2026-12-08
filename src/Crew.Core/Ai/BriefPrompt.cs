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
                "required": ["issueKey", "person", "issue", "action", "priority", "actions"],
                "properties": {
                  "issueKey": { "type": ["string", "null"] },
                  "person": { "type": "string" },
                  "issue": { "type": "string" },
                  "action": { "type": "string" },
                  "priority": { "type": "string", "enum": ["high", "medium", "low"] },
                  "actions": {
                    "type": "array",
                    "minItems": 1,
                    "maxItems": 3,
                    "items": {
                      "type": "object",
                      "additionalProperties": false,
                      "required": ["type", "label", "comment", "transition", "assignee"],
                      "properties": {
                        "type": { "type": "string", "enum": ["comment", "transition", "assign", "unassign", "assign_work", "new_task"] },
                        "label": { "type": "string" },
                        "comment": { "type": ["string", "null"] },
                        "transition": { "type": ["string", "null"] },
                        "assignee": { "type": ["string", "null"] }
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """).RootElement.Clone();

    // The prompt's size (it reached 90,000 characters, then 36,600): the latest of each kind, each cut short.
    public const int CommentsPerIssue = 2;
    public const int CommentChars = 200;
    /// <summary>The last day's changes in the prompt: the latest ones only (the issue lines already show where work is).</summary>
    public const int ChangesShown = 25;
    public const int ChangeChars = 120;
    /// <summary>Git facts per issue: the branch and the latest real commits (merges of dev into a branch say nothing).</summary>
    public const int GitLines = 3;

    /// <summary>The file the team's data is handed in (in the model's working folder).</summary>
    public const string DataFile = "TEAM.md";
    private const string DataStart = "TEAM MEMBERS AND IN-PROGRESS WORK";

    /// <summary>A built prompt as its instructions and its data (from the team section on), for the data to go in a file.</summary>
    public static (string Instructions, string Data) Split(string built)
    {
        var at = built.IndexOf(DataStart, StringComparison.Ordinal);
        return at < 0 ? (built, "") : (built[..at].TrimEnd(), built[at..]);
    }

    /// <summary>How far back <see cref="GitFile"/> goes.</summary>
    public const int GitDays = 30;

    /// <summary>The file the repos' recent history is handed in, beside <see cref="DataFile"/>.</summary>
    public const string GitFile = "GIT.md";

    /// <summary>How to use <see cref="GitFile"/>.</summary>
    public const string GitFileRule =
        "GIT.md is the team's repositories' recent history and is reliable. Search it for an issue's key: a branch named after it " +
        "'merged into dev' (or app, uat), or a commit naming it on such a branch, means the coding is done (suggest moving it on, " +
        "e.g. to review/testing/Done, citing the merge); a branch 'not merged' means work is still open (say how long since its " +
        "last commit); no branch or commit with the key means no code mentions it yet. Never say merged without a line in GIT.md showing it.";

    /// <summary>The instructions, pointing the model at the data file (its full path, and in its working folder) and the git file, if any.</summary>
    public static string WithDataFile(string instructions, string file, string? gitFile = null) =>
        instructions + "\n\n" +
        $"THE DATA: the team members, their in-progress work (with latest comments) and the last 24 hours' " +
        $"changes are in the file {file} (also {DataFile} in your working folder). " +
        (gitFile is null ? "" : $"The repositories' recent branches and commits are in {gitFile} (also {GitFile} in your working folder). ") +
        "The files are big: don't read them all, search them for what you need (STALE, NO DESCRIPTION, a person's name, an " +
        "issue key, comments saying the work is done or blocked) and read around what you find. Use your file tools to search " +
        "and read them (a grep or search tool, a view or read tool): you can't run commands, and a command is refused. " +
        (gitFile is null ? "" : GitFileRule + " ") +
        "Use only the issues and people in them. Answer with the JSON only.";

    /// <param name="comments">Latest comments per issue key (optional; read from Jira when generating).</param>
    /// <summary>The lead's own comments are questions or instructions (often AI-drafted), never proof the work is done.</summary>
    public const string LeadRule =
        "Comments marked THE LEAD were written by the lead you are advising (often drafted with AI help). They are questions or instructions, " +
        "NOT evidence: never conclude work is finished, merged or blocked from the lead's own words; only the assignee or another teammate can confirm that. " +
        "If the lead already asked and nobody answered, say it is unanswered and suggest a follow-up instead of repeating the claim.";

    /// <summary>How to use the git facts Crew reads from the lead's local repos.</summary>
    public const string GitRule =
        "GIT lines come from the team's repositories and are reliable: code MERGED into a branch (or a commit in one, e.g. 'in dev') means the coding is done " +
        "(suggest moving it on, e.g. to review/testing/Done, citing the merge); a branch not merged means work is still open (say how long since its last commit); " +
        "no branch or commit means no code mentions the key yet (the work may not have started, or the commits don't name the key). Never say merged without a GIT line showing it.";

    /// <summary>Comment author for the prompt; the lead's own comments are marked.</summary>
    public static string Who(Crew.Core.Jira.JiraUser? author, string? leadAccountId) =>
        author is null ? "someone"
        : leadAccountId is not null && author.AccountId == leadAccountId ? $"{author.DisplayName} (THE LEAD)"
        : author.DisplayName;

    public static string Build(IReadOnlyList<JiraIssue> board, IReadOnlyList<CrewEvent> events, IReadOnlyList<TeamMember> team, int staleDays, DateTimeOffset now,
        IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>? comments = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>? openWork = null, string? leadAccountId = null,
        IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>? git = null)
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
        sb.AppendLine("  priority = high (stale a long time, blocking, or empty task), medium, or low;");
        sb.AppendLine("  actions = 1 to 3 buttons the lead can click, best first. Each: type, label (button text, imperative, max 5 words), and only the fields that type needs (others null).");
        sb.AppendLine("    For a card WITH an issueKey, choose only from:");
        sb.AppendLine("      comment    = post a comment on the issue; \"comment\" = the full text: short, friendly, specific, starting with the @tag of who should answer.");
        sb.AppendLine("        Tags (write exactly, no spaces): " + string.Join(", ", Crew.Core.Issues.Handles.For(team).Select(kv => $"@{kv.Key} = {kv.Value.DisplayName}")) + ".");
        sb.AppendLine("      transition = move the issue to a status; \"transition\" = the target status, e.g. Done (to close), In Review, To Do.");
        sb.AppendLine("      assign     = reassign; \"assignee\" = a team member's name exactly as listed below.");
        sb.AppendLine("      unassign   = remove the assignee (e.g. to put the work back in the pool).");
        sb.AppendLine("    For a card WITHOUT an issueKey (a person who is truly idle), choose only from:");
        sb.AppendLine("      assign_work = give them an existing unassigned task (the lead picks which);");
        sb.AppendLine("      new_task    = create a new task for them.");
        sb.AppendLine("    READ THE COMMENTS: if a recent comment says the work is finished, tested, merged, deployed, verified or no longer needed,");
        sb.AppendLine("    make a card whose first action is a transition to Done (or In Review / Testing if the comment says only testing is left),");
        sb.AppendLine("    and quote that comment briefly in \"issue\". Otherwise suggest closing only if the data shows the work is finished or abandoned.");
        sb.AppendLine("    Also use comments to spot blockers or unanswered questions (then a comment action to the right person).");
        sb.AppendLine("    " + LeadRule);
        if (git is not null) sb.AppendLine("    " + GitRule);
        sb.AppendLine("A person is idle ONLY if they have nothing in progress AND no other open work in review, testing, paused or blocked.");
        sb.AppendLine("If someone has nothing in progress but has work in review / paused / blocked, do not suggest giving them work; mention that work instead.");
        sb.AppendLine("Good reasons for a card: STALE work; NO DESCRIPTION or a very short one (ask what is in the task);");
        sb.AppendLine("many tasks in progress at once; work moved back (e.g. In Review → In Progress); someone with nothing in progress.");
        sb.AppendLine("Only use issues and people listed below. Never invent keys, people or facts. If nothing needs attention, return no cards.");
        sb.AppendLine(Highlights.Instruction("headline, issue and action"));
        sb.AppendLine();
        sb.AppendLine($"TEAM MEMBERS AND IN-PROGRESS WORK (STALE = no update for more than {staleDays} days):");
        foreach (var m in team)
        {
            var mine = board.Where(i => i.Assignee?.AccountId == m.AccountId).ToList();
            sb.AppendLine($"* {m.DisplayName}");
            var other = openWork is not null && openWork.TryGetValue(m.AccountId, out var byStatus)
                ? string.Join(", ", byStatus.Where(kv => !mine.Any(i => i.Status.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))
                : "";
            if (mine.Count == 0) sb.AppendLine(other.Length > 0 ? $"  - nothing in progress (other open work: {other})" : "  - nothing in progress and no other open work");
            else if (other.Length > 0) sb.AppendLine($"  - other open work: {other}");
            foreach (var i in mine)
            {
                var since = i.StatusCategoryChanged ?? i.Updated;
                var flags = new List<string>();
                if (now - i.Updated > TimeSpan.FromDays(staleDays)) flags.Add("STALE");
                if (i.DescriptionChars == 0) flags.Add("NO DESCRIPTION");
                else if (i.DescriptionChars is > 0 and < 80) flags.Add($"SHORT DESCRIPTION ({i.DescriptionChars} chars)");
                var subs = i.SubtasksTotal > 0 ? $", subtasks {i.SubtasksDone}/{i.SubtasksTotal}" : "";
                var prio = i.Priority is null ? "" : $", priority {i.Priority}";
                // No git activity is a flag on the line, not two lines of its own.
                var gitLines = git is not null && git.TryGetValue(i.Key, out var g)
                    ? (g.Any ? g.ForPrompt(now).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'))
                        .Where(l => !l.Contains(": \"Merge ", StringComparison.Ordinal)).Take(GitLines).ToList() : [])
                    : null;
                if (gitLines is { Count: 0 }) flags.Add("NO GIT ACTIVITY");
                sb.AppendLine($"  - {i.Key} \"{i.Summary}\" [{i.Status} for {(now - since).TotalDays.ToString("0.#", inv)}d, last update {(now - i.Updated).TotalDays.ToString("0.#", inv)}d ago{prio}{subs}]{(flags.Count > 0 ? " " + string.Join(" ", flags) : "")}");
                if (gitLines is { Count: > 0 })
                {
                    sb.AppendLine("      git:");
                    foreach (var l in gitLines) sb.AppendLine("      " + l);
                }
                if (comments is not null && comments.TryGetValue(i.Key, out var list) && list.Count > 0)
                {
                    sb.AppendLine("      latest comments (oldest first):");
                    foreach (var c in list.OrderBy(c => c.Created).TakeLast(CommentsPerIssue))
                    {
                        var text = c.Text.Replace('\n', ' ').Trim();
                        if (text.Length > CommentChars) text = text[..CommentChars] + "…";
                        sb.AppendLine($"      - {(now - c.Created).TotalDays.ToString("0.#", inv)}d ago {Who(c.Author, leadAccountId)}: {text}");
                    }
                }
            }
        }
        sb.AppendLine();
        sb.AppendLine("CHANGES IN THE LAST 24 HOURS (oldest first):");
        var ordered = events.Where(e => e.Kind != EventKind.Notice).OrderBy(e => e.At).ToList();
        if (ordered.Count == 0) sb.AppendLine("- none");
        // The latest ones, each cut like the comments above: a comment change carries the whole comment, and a day of
        // long comments (pasted logs, specs) made a 90,000-character prompt.
        if (ordered.Count > ChangesShown) sb.AppendLine($"- ({ordered.Count - ChangesShown} earlier changes left out)");
        foreach (var e in ordered.TakeLast(ChangesShown))
        {
            var (title, body) = EventText.For(e);
            body = body.Replace('\n', ' ').Trim();
            if (body.Length > ChangeChars) body = body[..ChangeChars] + "…";
            sb.AppendLine($"- {e.At.ToLocalTime().ToString("MM-dd HH:mm", inv)} {title} — {body}");
        }
        return sb.ToString();
    }
}
