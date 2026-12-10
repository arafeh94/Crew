using System.Text.RegularExpressions;
using Crew.Core.Settings;

namespace Crew.Core.Changes;

/// <summary>
/// The Inbox's rules, like an email client's: a notification whose title or text contains a rule's words gets the
/// rule's actions. Where it goes and whether it's important are read from the stored title and text, so a new rule
/// also sorts the notifications already in the Inbox; read, quiet, ignore and delete happen as it arrives.
/// </summary>
public static partial class InboxRules
{
    /// <summary>
    /// Every condition of the rule is met: its words appear in the title or the text (each condition on its own),
    /// ignoring case and extra spaces. A move's arrow also reads as "to" ("In Progress → In Review" matches
    /// "to In Review"), and "->" in a rule is the arrow. Blank conditions are left out; a rule with none matches nothing.
    /// A "not" condition is met when its words are in neither.
    /// The about-me conditions (<see cref="InboxMine.IsAbout"/>, <see cref="InboxMine.IsOthers"/>) go by
    /// <paramref name="me"/>, your name; "not about me" matches only the team's changes, and nothing while your name
    /// isn't known.
    /// </summary>
    public static bool Matches(InboxRule rule, string title, string body, string? me = null)
    {
        var conditions = rule.Conditions.Select(c => c ?? "")
            .Select(c => InboxRule.IsAboutMe(c) ? (Words: c, Not: false) : (Words: Collapse(InboxRule.WordsOf(c).Replace("->", "→")), Not: InboxRule.IsNot(c)))
            .Where(c => c.Words.Length > 0).ToList();
        return conditions.Count > 0 && conditions.All(c => c.Words switch
        {
            InboxRule.AboutMe => InboxMine.IsAbout(title, body, me),
            InboxRule.NotAboutMe => InboxMine.IsOthers(title, body, me),
            _ => (Has(title, c.Words) || Has(body, c.Words)) != c.Not,
        });
    }

    private static bool Has(string text, string words)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = Collapse(text);
        return t.Contains(words, StringComparison.OrdinalIgnoreCase)
            || t.Replace("→", "to").Contains(words, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A rule puts this notification in Focused.</summary>
    public static bool IsFocused(string title, string body, IReadOnlyList<InboxRule> rules, string? me = null) =>
        Apply(title, body, rules, me).Tabs.Contains("Focused");

    /// <summary>
    /// What the rules do to a notification. Tabs: the Inbox tabs it goes to (besides All), by name ("Focused",
    /// "Favorites" or one the lead named).
    /// </summary>
    public sealed record Outcome(IReadOnlyList<string> Tabs, bool Read, bool Important, bool Quiet, bool Ignore, bool Delete)
    {
        public static readonly Outcome None = new([], false, false, false, false, false);

        /// <summary>No Windows notification for it: ignored or deleted.</summary>
        public bool Silent => Ignore || Delete;
    }

    /// <summary>
    /// Every matching rule's actions, in the rules' order, until one that matches says Stop. A notification can go
    /// to several tabs, like an email's labels.
    /// </summary>
    public static Outcome Apply(string title, string body, IReadOnlyList<InboxRule> rules, string? me = null)
    {
        List<string>? tabs = null;
        bool read = false, important = false, quiet = false, ignore = false, delete = false, any = false;
        foreach (var rule in rules)
        {
            if (!rule.Enabled || !Matches(rule, title, body, me)) continue;
            any = true;
            foreach (var action in rule.Actions)
            {
                if (InboxRule.TabOf(action) is { } tab) { tabs ??= []; if (!tabs.Contains(tab, StringComparer.OrdinalIgnoreCase)) tabs.Add(tab); }
                else if (action == InboxRule.Read) read = true;
                else if (action == InboxRule.Important) important = true;
                else if (action == InboxRule.Quiet) quiet = true;
                else if (action == InboxRule.Ignore) ignore = true;
                else if (action == InboxRule.Delete) delete = true;
            }
            if (rule.Actions.Contains(InboxRule.Stop)) break;
        }
        return any ? new Outcome(tabs ?? [], read, important, quiet, ignore, delete) : Outcome.None;
    }

    /// <summary>The tabs the rules send notifications to, besides Focused (which the Inbox always has), in the rules' order.</summary>
    public static IReadOnlyList<string> Tabs(IReadOnlyList<InboxRule> rules) =>
        rules.Where(r => r.Enabled).SelectMany(r => r.Actions).Select(InboxRule.TabOf).OfType<string>()
            .Where(t => t != "Focused").Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Which notifications each rule catches, as the Inbox applies them: rules in order, switched-off ones catching
    /// nothing, and a notification a matching Stop rule caught going no further down. One list per rule (indexes into
    /// <paramref name="notifications"/>), in the rules' order. Settings → Notifications counts and previews with it.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<int>> MatchRules(IReadOnlyList<InboxRule> rules, IReadOnlyList<(string Title, string Body)> notifications, string? me = null)
    {
        var caught = rules.Select(_ => new List<int>()).ToList();
        for (var n = 0; n < notifications.Count; n++)
        {
            var (title, body) = notifications[n];
            for (var r = 0; r < rules.Count; r++)
            {
                var rule = rules[r];
                if (!rule.Enabled || !Matches(rule, title, body, me)) continue;
                caught[r].Add(n);
                if (rule.Actions.Contains(InboxRule.Stop)) break;
            }
        }
        return caught;
    }

    /// <summary>
    /// The words a new rule starts with, from a notification's title (EventText): what kind of change it is, not
    /// who or which issue, so the rule catches the next ones like it. A move: its new status ("→ In Review").
    /// </summary>
    public static string Suggest(string title)
    {
        title = (title ?? "").Trim();
        if (MovePattern().Match(title) is { Success: true } move) return "→ " + move.Groups["to"].Value.Trim();
        if (AssignedPattern().Match(title) is { Success: true } assigned) return "assigned to " + assigned.Groups["who"].Value.Trim();
        foreach (var kind in new[] { " replied on ", " commented on ", " unassigned from ", " started " })
            if (title.Contains(kind, StringComparison.Ordinal)) return kind.Trim();
        return title;
    }

    private static string Collapse(string s) => Spaces().Replace(s.Trim(), " ");

    [GeneratedRegex(@": (?<from>[^:→]+?) → (?<to>.+)$")]
    private static partial Regex MovePattern();

    [GeneratedRegex(@"^\S+ assigned to (?<who>.+)$")]
    private static partial Regex AssignedPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
