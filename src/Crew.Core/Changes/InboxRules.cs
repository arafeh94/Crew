using System.Text.RegularExpressions;
using Crew.Core.Settings;

namespace Crew.Core.Changes;

/// <summary>
/// The Inbox's rules, like an email client's: a notification whose title or text contains a rule's words goes where
/// the rule says (for now: the Focused tab). Read from the stored title and text, so a new rule also sorts the
/// notifications already in the Inbox.
/// </summary>
public static partial class InboxRules
{
    /// <summary>
    /// Every condition of the rule is met: its words appear in the title or the text (each condition on its own),
    /// ignoring case and extra spaces. A move's arrow also reads as "to" ("In Progress → In Review" matches
    /// "to In Review"), and "->" in a rule is the arrow. Blank conditions are left out; a rule with none matches nothing.
    /// </summary>
    public static bool Matches(InboxRule rule, string title, string body)
    {
        var conditions = rule.Conditions.Select(c => Collapse((c ?? "").Replace("->", "→"))).Where(c => c.Length > 0).ToList();
        return conditions.Count > 0 && conditions.All(words => Has(title, words) || Has(body, words));
    }

    private static bool Has(string text, string words)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = Collapse(text);
        return t.Contains(words, StringComparison.OrdinalIgnoreCase)
            || t.Replace("→", "to").Contains(words, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A rule puts this notification in Focused.</summary>
    public static bool IsFocused(string title, string body, IReadOnlyList<InboxRule> rules) =>
        rules.Any(r => r.Action == InboxRule.Focus && Matches(r, title, body));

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
