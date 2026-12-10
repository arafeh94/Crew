using System.Text;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.Core.Changes;

/// <summary>
/// The lightning button in Settings → Notifications: turns the lead's words ("replies to me, and my tasks moving to review")
/// into Inbox rules through Relay. The AI sees real notifications from the Inbox so its words match how Crew writes them.
/// </summary>
public static class InboxRuleWriter
{
    /// <summary>At most this many rules, each with at most this many conditions, from one answer.</summary>
    public const int MaxRules = 10, MaxConditions = 5;

    /// <summary>Notifications shown to the AI as examples (distinct titles, newest first).</summary>
    public const int MaxSamples = 40;

    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "rules": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "conditions": { "type": "array", "items": { "type": "string" } },
                  "actions": { "type": "array", "items": { "type": "string" } }
                },
                "required": ["conditions"]
              }
            }
          },
          "required": ["rules"]
        }
        """).RootElement;

    public static async Task<(List<InboxRule>? Rules, string? Error)> WriteAsync(IRelay relay, string description,
        IReadOnlyList<(string Title, string Body)> notifications, string? myName, CrewSettings s, CancellationToken ct, IModelHealth? health = null)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Inbox rules");
        var (ok, error) = await RelayTargets.AskFirstAsync<List<InboxRule>>(relay, Prompt(description, notifications, myName), Schema, s, TryParse, ct, health);
        if (ok is not { } r) return (null, error);
        var rules = Keep(r.Parsed);
        return rules.Count > 0 ? (rules, null) : (null, "The AI wrote no usable rule; try describing it differently.");
    }

    public static string Prompt(string description, IReadOnlyList<(string Title, string Body)> notifications, string? myName)
    {
        var b = new StringBuilder();
        b.AppendLine("You write Inbox rules for Crew, a Jira dashboard for a software team lead. Crew shows the lead a notification for each change to the team's issues.");
        b.AppendLine("A rule is a list of conditions. Each condition is a few words; it matches when the notification's title or text contains those words (ignoring case).");
        b.AppendLine("There are three more kinds of condition, written exactly like this:");
        b.AppendLine("- \"{not} <words>\": the notification does NOT contain those words. For \"except\", \"but not\", \"without\", \"unless\" (\"replies, except from bots\": [\"replied on\", \"{not} bot\"]). On its own it matches every notification without them, so use it alone only when the lead wants exactly that.");
        b.AppendLine($"- \"{InboxRule.AboutMe}\": the notification is about the lead (their own task started, moved, assigned to them or unassigned, a reply to them, their review) or has their name in it.");
        b.AppendLine($"- \"{InboxRule.NotAboutMe}\": a change to the team's issues that isn't about the lead; never Crew's own messages to them (\"mute everything that isn't about me\": [\"{InboxRule.NotAboutMe}\"] with ignore).");
        b.AppendLine($"Use these two for \"me\", \"mine\", \"my tasks\", \"other people's\" instead of the lead's name, with words when they narrow it (\"my tasks moving to review\": [\"{InboxRule.AboutMe}\", \"→ In Review\"]). Never put {{not}} before them.");
        b.AppendLine("A notification matches a rule when it matches EVERY condition of that rule. For \"this OR that\", write separate rules.");
        b.AppendLine("A rule also has actions, done to every notification it matches (one or more; leave them out and it goes to Focused):");
        b.AppendLine("- \"focus\": goes to the Inbox's Focused tab; \"tab:Favorites\": goes to the Favorites tab; \"tab:<name>\": goes to a tab with that name");
        b.AppendLine("- \"read\": marked read as it arrives; \"important\": flagged important");
        b.AppendLine("- \"quiet\": its Windows notification plays no sound; \"ignore\": no Windows notification, still kept in the Inbox; \"delete\": not shown or kept at all");
        b.AppendLine("- \"stop\": the rules after this one don't apply to what it matches");
        b.AppendLine("Pick the actions the lead's words ask for (\"mute\" or \"don't notify me\" is ignore; \"hide\" or \"drop\" is delete). When they only say what they want to see, use focus.");
        b.AppendLine();
        b.AppendLine("How Crew words notification titles (KEY is an issue key such as PROJ-12):");
        b.AppendLine("- \"<person> started KEY\"");
        b.AppendLine("- \"<person> moved KEY: <from status> → <to status>\" (the assignee moved their own task)");
        b.AppendLine("- \"<someone> moved <person>'s KEY: <from status> → <to status>\"");
        b.AppendLine("- \"KEY assigned to <person>\" and \"<person> unassigned from KEY\"");
        b.AppendLine("- \"<someone> replied on KEY\": a comment that @mentions the lead or answers a thread the lead commented on");
        b.AppendLine("- \"<someone> commented on KEY\": any other comment on a teammate's task");
        b.AppendLine("The text under the title is the issue's summary (for comments: the comment's start, then the summary).");
        b.AppendLine("Good conditions: \"→ In Review\" (moved into a status), \"replied on\", a person's name as written in the titles, an issue key, a word from summaries.");
        b.AppendLine("Use status and people names exactly as they appear in the examples. Keep each condition short; don't add conditions the lead didn't ask for.");
        if (!string.IsNullOrWhiteSpace(myName))
            b.AppendLine($"The lead is {myName.Trim()}. Write that name only for one exact event (\"when something is assigned to me\": \"assigned to {myName.Trim()}\"); \"replied on\" is how comments to the lead are worded.");
        b.AppendLine("Answer as JSON: {\"rules\": [{\"conditions\": [\"...\"], \"actions\": [\"focus\"]}]}");
        b.AppendLine();
        b.AppendLine("Recent notifications (title | text):");
        var samples = notifications.DistinctBy(n => n.Title).Take(MaxSamples).ToList();
        if (samples.Count == 0) b.AppendLine("(none yet)");
        foreach (var (title, body) in samples) b.AppendLine($"- {title} | {Cut(body, 120)}");
        b.AppendLine();
        b.AppendLine("Lead's description:");
        b.AppendLine(string.IsNullOrWhiteSpace(description)
            ? "(empty) Suggest a few rules for what a lead most needs to see first: replies to them, work moving into review, work assigned to them."
            : description.Trim());
        return b.ToString();
    }

    /// <summary>Drops blank conditions, unknown actions, empty rules and repeats; caps how many come back.</summary>
    public static List<InboxRule> Keep(IEnumerable<InboxRule> rules) =>
        rules
            .Select(r => InboxRule.Of(r.Conditions.Take(MaxConditions), r.Actions))
            .OfType<InboxRule>()
            .DistinctBy(r => string.Join("\n", r.Conditions.Concat(r.Actions)).ToLowerInvariant())
            .Take(MaxRules)
            .ToList();

    public static bool TryParse(AskResult r, out List<InboxRule>? rules)
    {
        rules = null;
        try
        {
            JsonElement root;
            JsonDocument? doc = null;
            if (r.Json is { ValueKind: JsonValueKind.Object } j) root = j;
            else if (r.Answer is { } a) { doc = JsonDocument.Parse(RelayTargets.StripFence(a)); root = doc.RootElement; }
            else return false;
            using (doc)
            {
                if (!root.TryGetProperty("rules", out var list) || list.ValueKind != JsonValueKind.Array) return false;
                rules = list.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("conditions", out var c) && c.ValueKind == JsonValueKind.Array)
                    .Select(x => InboxRule.Of(Strings(x.GetProperty("conditions")),
                        x.TryGetProperty("actions", out var a) ? Strings(a) : null))
                    .OfType<InboxRule>()
                    .ToList();
                return rules.Count > 0;
            }
        }
        catch (JsonException) { return false; }
    }

    private static List<string> Strings(JsonElement list) =>
        list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToList()
            : [];

    private static string Cut(string s, int max)
    {
        s = (s ?? "").Replace('\n', ' ').Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }
}
