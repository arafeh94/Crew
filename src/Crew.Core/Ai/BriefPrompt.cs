using System.Globalization;
using System.Text;
using System.Text.Json;
using Crew.Core.Board;
using Crew.Core.Changes;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Ai;

/// <summary>
/// Prompt and schema for the action cards. Everyone on the team runs Crew, so the cards are about the person using it:
/// only their own issues are given (<see cref="Pick"/>), with the role they hold on each, never the whole team's board.
/// </summary>
public static class BriefPrompt
{
    public const int MaxCards = 5;

    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["headline", "cards"],
          "properties": {
            "headline": { "type": "string" },
            "cards": {
              "type": "array",
              "maxItems": 5,
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["issueKey", "role", "person", "issue", "action", "priority", "actions"],
                "properties": {
                  "issueKey": { "type": "string" },
                  "role": { "type": "string" },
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
                        "type": { "type": "string", "enum": ["comment", "transition", "assign", "unassign"] },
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
    public const int CommentChars = 500;
    /// <summary>The last day's changes in the prompt: the latest ones only (the issue lines already show where work is).</summary>
    public const int ChangesShown = 25;
    public const int ChangeChars = 120;
    /// <summary>Git facts per issue: the branch and the latest real commits (merges of dev into a branch say nothing).</summary>
    public const int GitLines = 3;
    /// <summary>How far back the git facts go (branches and commits of these days).</summary>
    public const int GitDays = 30;

    public const string Brief =
        "BE QUICK AND BRIEF: decide fast, no long reasoning; issue and action at most 12 words each; comments at most 20 words.";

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

    /// <summary>The most issues the prompt holds: the ones likeliest to need the person first.</summary>
    public const int MaxIssues = 30;
    /// <summary>A comment on an issue someone else has to act on, this recent, may need the person's answer.</summary>
    public const int FreshCommentDays = 14;
    /// <summary>Their own comment was the last word: nobody is asked again sooner than this.</summary>
    public const int AskAgainAfterDays = 7;

    /// <summary>
    /// Which of the person's issues the AI reads, the likeliest to need them first: someone else wrote last lately; its
    /// status names a role they hold ("Ready For QA" for the QA, whatever the roles are called) or it's being worked on
    /// and they're the assignee; the rest they're the assignee of; then the others, latest change first.
    /// </summary>
    public static IReadOnlyList<MyDeadline> Pick(IReadOnlyList<MyDeadline> mine, IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>? comments, string me, DateTimeOffset now)
    {
        bool Answerable(MyDeadline d) => Last(comments, d.Issue.Key) is { } c && c.Author?.AccountId != me && (now - c.Created).TotalDays <= FreshCommentDays;
        int Rank(MyDeadline d) =>
            Answerable(d) ? 0
            : NamedBy(d) is not null || (d.WaitingForMe && d.Issue.StatusCategory == "indeterminate") ? 1
            : d.WaitingForMe ? 2 : 3;
        return mine.OrderBy(Rank).ThenByDescending(d => d.Issue.Updated).Take(MaxIssues).ToList();
    }

    /// <summary>The role of theirs that the issue's status names, as a word of it ("QA" in "Ready For QA"); null for none.</summary>
    private static string? NamedBy(MyDeadline d)
    {
        var words = d.Issue.Status.Split([' ', '-', '_', '/'], StringSplitOptions.RemoveEmptyEntries);
        return d.Roles.FirstOrDefault(r => words.Contains(r, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The role a card is for: the one the AI named when they hold it, else the one the status names, else a people
    /// field over Jira's own Assignee and Reporter (it says more about what they do). "Assignee" from the AI counts only
    /// when it's all they are: it often answers that for a Lead.
    /// </summary>
    public static string RoleOf(MyDeadline d, string? named) =>
        d.Roles.FirstOrDefault(r => r != "Assignee" && r.Equals(named?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? NamedBy(d)
        ?? d.Roles.FirstOrDefault(r => r is not ("Assignee" or "Reporter"))
        ?? d.Roles[0];

    private static IssueComment? Last(IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>? comments, string key) =>
        comments is not null && comments.TryGetValue(key, out var list) ? list.MaxBy(c => c.Created) : null;

    /// <summary>The person had the last word on the issue under <see cref="AskAgainAfterDays"/> days ago: another comment would only repeat it.</summary>
    public static bool AlreadyAsked(string key, IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>? comments, string me, DateTimeOffset now) =>
        Last(comments, key) is { } c && c.Author?.AccountId == me && (now - c.Created).TotalDays < AskAgainAfterDays;

    /// <param name="mine">The person's issues to look at (<see cref="Pick"/>), with their roles.</param>
    /// <param name="me">The person using Crew.</param>
    /// <param name="comments">Latest comments per issue key.</param>
    /// <param name="moves">The statuses an issue can go to from where it is; null when Crew doesn't know them.</param>
    public static string Build(IReadOnlyList<MyDeadline> mine, TeamMember me, IReadOnlyList<CrewEvent> events, IReadOnlyList<TeamMember> team, DateTimeOffset now,
        IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>? comments = null, IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>? git = null,
        Func<JiraIssue, IReadOnlyList<string>?>? moves = null)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"You help {me.DisplayName} (YOU below), a member of a software team, see what they themselves should do next on the Jira issues they have a role on.");
        sb.AppendLine("YOUR ROLE is per issue, never per person: YOU can lead one, test another and have reported a third. Role names are the people fields of this team's Jira project;");
        sb.AppendLine("work out what a role does from its name, the issue's status and the statuses it can move to. Assignee = the issue is at YOUR step now. Reporter = YOU asked for it.");
        sb.AppendLine($"Today is {now.ToLocalTime().ToString("dddd yyyy-MM-dd HH:mm", inv)}.");
        sb.AppendLine();
        // Most of the wait is the model writing: brief and quick took it from ~3,000 output tokens to ~1,300 (14 s → 8 s).
        sb.AppendLine(Brief);
        sb.AppendLine("Return JSON matching the schema:");
        sb.AppendLine("- headline: one short sentence on what needs YOU most.");
        sb.AppendLine($"- cards: at most {MaxCards}, most important first; fewer is better, none is fine. Each card:");
        sb.AppendLine("  issueKey = the issue (copy the key exactly from the data);");
        sb.AppendLine("  role = the one of YOUR roles on it this is for (copy it exactly); with several, the one its status waits on, and a people field's name (Lead, QA) over Assignee or Reporter when both fit;");
        sb.AppendLine("  person = the teammate it involves (who asked, who takes over), else YOUR name;");
        sb.AppendLine("  issue = why it needs YOU now, one sentence with the fact (e.g. \"Nour asked you 2 days ago if it still fails\", \"merged into dev, still In Progress\");");
        sb.AppendLine("  action = what YOU do, one imperative sentence (e.g. \"Answer Nour\", \"Move it to QA\");");
        sb.AppendLine("  priority = high (someone is blocked on YOU, or it's late and YOURS), medium, or low;");
        sb.AppendLine("  actions = 1 to 3 buttons YOU can click, best first. Each: type, label (button text, imperative, max 5 words), and only the fields that type needs (others null):");
        sb.AppendLine("    comment    = post a comment; \"comment\" = the full text in YOUR voice: short, friendly, specific, starting with the @tag of who it is for.");
        sb.AppendLine("      Tags (write exactly, no spaces): " + string.Join(", ", Crew.Core.Issues.Handles.For(team).Select(kv => $"@{kv.Key} = {kv.Value.DisplayName}")) + ".");
        sb.AppendLine("      Never make up an answer to a question only YOU can answer: write what the facts below show, or that YOU will look at it. Never promise a day or a time.");
        sb.AppendLine("    transition = move the issue; \"transition\" = one status copied exactly from the issue's \"can move to\"; none listed, none suggested.");
        sb.AppendLine("    assign     = hand it over; \"assignee\" = a team member's name exactly as in the tags.");
        sb.AppendLine("    unassign   = remove the assignee.");
        sb.AppendLine("GOOD CARDS, in this order:");
        sb.AppendLine("  1. someone asked YOU something, or reported a problem YOUR role deals with, and YOU haven't answered;");
        sb.AppendLine("  2. the issue reached the step YOUR role does (its status, a merge or a comment shows it): do that step, then pass it on or send it back;");
        sb.AppendLine("  3. its code is merged, or a comment says it's finished or tested, but its status is behind, and moving it is YOUR role's part;");
        sb.AppendLine("  4. the comments leave something open that YOUR role decides, or nobody is on it and YOUR role picks who.");
        sb.AppendLine("NEVER a card that:");
        sb.AppendLine("  - asks someone for a status, an update, an ETA or a description, unless YOUR role on that issue oversees others' work and a comment or git line shows it is stuck;");
        sb.AppendLine("  - is another role's part (a status naming a role YOU don't hold there, like Ready For QA, waits on them: don't start it for them), answers a question put to somebody else, or repeats what YOU already said (YOU WROTE LAST = it's their turn);");
        sb.AppendLine("  - has only a due date, a priority or a long wait behind it: YOU see those elsewhere, and being late is no reason to change a status;");
        sb.AppendLine("  - says a comment is unanswered when a later comment or commit shows it was dealt with.");
        if (git is not null) sb.AppendLine(GitRule);
        sb.AppendLine("Only use the issues and people below. Never invent keys, people or facts.");
        sb.AppendLine(Highlights.Instruction("headline, issue and action"));
        sb.AppendLine();
        sb.AppendLine("YOUR ISSUES:");
        var today = Deadline.Today(now);
        foreach (var d in mine)
        {
            var i = d.Issue;
            var since = i.StatusCategoryChanged ?? i.Updated;
            var flags = new List<string>();
            if (moves?.Invoke(i) is { Count: > 0 } to) flags.Add("can move to: " + string.Join(", ", to));
            if (i.Due is { } due) flags.Add("due " + Deadline.Far(due, today));
            if (i.DescriptionChars == 0) flags.Add("NO DESCRIPTION");
            if (Last(comments, i.Key) is { } last && last.Author?.AccountId == me.AccountId) flags.Add("YOU WROTE LAST");
            // No git activity is a flag on the line, not two lines of its own.
            var gitLines = git is not null && git.TryGetValue(i.Key, out var g)
                ? (g.Any ? g.ForPrompt(now).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'))
                    .Where(l => !l.Contains(": \"Merge ", StringComparison.Ordinal)).Take(GitLines).ToList() : [])
                : null;
            if (gitLines is { Count: 0 }) flags.Add("NO GIT ACTIVITY");
            var subs = i.SubtasksTotal > 0 ? $", subtasks {i.SubtasksDone}/{i.SubtasksTotal}" : "";
            var prio = i.Priority is null ? "" : $", priority {i.Priority}";
            sb.AppendLine($"- {i.Key} \"{i.Summary}\" [{i.Status} for {(now - since).TotalDays.ToString("0.#", inv)}d{prio}{subs}] YOUR ROLE: {string.Join(", ", d.Roles)}; assignee: {(d.WaitingForMe ? "YOU" : i.Assignee?.DisplayName ?? "nobody")}{(flags.Count > 0 ? "; " + string.Join("; ", flags) : "")}");
            if (gitLines is { Count: > 0 })
            {
                sb.AppendLine("  git:");
                foreach (var l in gitLines) sb.AppendLine("  " + l);
            }
            if (comments is not null && comments.TryGetValue(i.Key, out var list) && list.Count > 0)
            {
                sb.AppendLine("  latest comments (oldest first):");
                foreach (var c in list.OrderBy(c => c.Created).TakeLast(CommentsPerIssue))
                {
                    var text = c.Text.Replace('\n', ' ').Trim();
                    if (text.Length > CommentChars) text = text[..CommentChars] + "…";
                    sb.AppendLine($"  - {(now - c.Created).TotalDays.ToString("0.#", inv)}d ago {(c.Author?.AccountId == me.AccountId ? "YOU" : c.Author?.DisplayName ?? "someone")}: {text}");
                }
            }
        }
        sb.AppendLine();
        sb.AppendLine("WHAT OTHERS CHANGED ON THEM IN THE LAST 24 HOURS (oldest first):");
        var keys = mine.Select(d => d.Issue.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ordered = events.Where(e => e.Kind != EventKind.Notice && !e.ByMe && keys.Contains(e.IssueKey)).OrderBy(e => e.At).ToList();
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
