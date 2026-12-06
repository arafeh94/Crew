using Crew.Core.Settings;

namespace Crew.Core.Teams;

/// <summary>
/// A person on the Microsoft Teams team: their Graph id, display name, every address they go by (the member's email,
/// the directory's mail and sign-in name) and, when the directory gave them, first and last name.
/// </summary>
public record TeamsPerson(string UserId, string DisplayName, IReadOnlyList<string> Emails, string? Given = null, string? Surname = null);

/// <summary>
/// People's names as Microsoft Teams has them, for Crew's people dropdowns: "First Las." (<see cref="Label"/>),
/// matched to the Jira team by email, else by the email's name part or the name itself.
/// </summary>
public static class TeamsNames
{
    /// <summary>
    /// "Layla Ham.": the first name, then the last name's first three letters and a dot (a last name of three letters
    /// or fewer stays whole). From the display name when the directory has no first and last name: its first word,
    /// then its last word.
    /// </summary>
    public static string Label(TeamsPerson p)
    {
        var given = p.Given?.Trim();
        var surname = p.Surname?.Trim();
        if (string.IsNullOrEmpty(given) || string.IsNullOrEmpty(surname))
        {
            var name = p.DisplayName.Trim();
            if (name.Contains(',')) // "Last, First"
            {
                var parts = name.Split(',', 2, StringSplitOptions.TrimEntries);
                (surname, given) = (parts[0], parts[1]);
            }
            else
            {
                var words = Words(name);
                if (words.Length < 2) return name;
                (given, surname) = (words[0], words[^1]);
            }
        }
        return given.Length == 0 ? surname : $"{given} {Short(surname)}";
    }

    /// <summary>"Hammoud" → "Ham."; "Ali" stays "Ali".</summary>
    private static string Short(string surname) => surname.Length <= 3 ? surname : surname[..3].TrimEnd() + ".";

    /// <summary>
    /// Each Jira person's Teams label, by account id. A Jira email (<paramref name="jiraEmails"/>, when Jira shows it)
    /// matches any of the person's addresses; without one, a Jira name such as "aya.shahal" or "Layla Hammoud" matches
    /// the person whose email or name it is (<see cref="MatchName"/>). Someone not found keeps their Jira name.
    /// </summary>
    public static Dictionary<string, string> Map(IEnumerable<TeamMember> team, IReadOnlyDictionary<string, string> jiraEmails, IReadOnlyList<TeamsPerson> people)
    {
        var result = new Dictionary<string, string>();
        // Matching by name also tries each address's name part ("aya.shahal@x" reads as "aya shahal").
        var byName = people.SelectMany(p => p.Emails.Select(e => new Member(p.UserId, LocalPart(e))).Prepend(new Member(p.UserId, p.DisplayName))).ToList();
        foreach (var m in team)
        {
            TeamsPerson? hit = null;
            if (jiraEmails.TryGetValue(m.AccountId, out var mail) && mail.Trim().Length > 0)
                hit = people.FirstOrDefault(p => p.Emails.Any(e => e.Trim().Equals(mail.Trim(), StringComparison.OrdinalIgnoreCase)));
            if (hit is null && MatchName(m.DisplayName, byName) is { } id) hit = people.First(p => p.UserId == id);
            if (hit is not null) result[m.AccountId] = Label(hit);
        }
        return result;
    }

    /// <summary>
    /// Stricter than <see cref="WorkHours.Match"/>, since a wrong match would show someone else's name: the same words
    /// (in any order), or the same first and last word; a one-word Jira name ("Marwa") matches by first name. Only a
    /// match to exactly one person counts.
    /// </summary>
    private static string? MatchName(string jiraName, IReadOnlyList<Member> members)
    {
        var want = WorkHours.Words(jiraName);
        if (want.Length == 0) return null;
        string? One(Func<string[], bool> test)
        {
            var hits = members.Where(m => test(WorkHours.Words(m.Name))).Select(m => m.UserId).Distinct().ToList();
            return hits.Count == 1 ? hits[0] : null;
        }
        return One(w => w.Order().SequenceEqual(want.Order()))
            ?? (want.Length > 1 ? One(w => w.Length > 1 && w[0] == want[0] && w[^1] == want[^1]) : One(w => w.Length > 0 && w[0] == want[0]));
    }

    private static string LocalPart(string email) => email.Split('@')[0];

    private static string[] Words(string? s) => (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
