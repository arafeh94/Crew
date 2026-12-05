using System.Text;
using System.Text.Json;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Ai;

/// <summary>
/// Auto assign: the decision provider (Jeff) picks who should take an issue. The candidates are the active devs (the
/// team's Dev group), the 12 most recently active, each described by the last 10 issues assigned to them; Jeff gets
/// the issue (title, type, description; no comments), the project in words and its open issues, and answers with one
/// candidate's key and how sure it is.
/// </summary>
public static class AutoAssign
{
    /// <summary>Jeff's function for "who on the team owns this new issue".</summary>
    public const string Function = "jeff.engineering.issue-route.owner";

    /// <summary>The most people one question can name (the function takes up to 12 options).</summary>
    public const int MaxPeople = 12;

    /// <summary>How many of a person's latest issues describe them.</summary>
    public const int RecentPerPerson = 10;

    /// <summary>Someone is active when one of their issues changed within this long.</summary>
    public static readonly TimeSpan ActiveWithin = TimeSpan.FromDays(30);

    /// <summary>The issue to assign: an existing one (with its key) or one being written.</summary>
    public sealed record Issue(string? Key, string Title, string Description, string? Type);

    /// <summary>A dev Jeff may pick, with their latest issues (newest first).</summary>
    public sealed record Candidate(TeamMember Member, IReadOnlyList<JiraIssue> Recent);

    /// <summary>Jeff's pick and how sure it is (0 to 1).</summary>
    public sealed record Pick(TeamMember Member, double Confidence);

    /// <summary>
    /// The devs: everyone in a group whose name starts with "dev" (Dev, Devs, Developers, Development), or the whole
    /// team when there's no such group.
    /// </summary>
    public static IReadOnlyList<TeamMember> Devs(IReadOnlyList<TeamMember> team)
    {
        var devs = team.Where(m => m.Group?.Trim().StartsWith("dev", StringComparison.OrdinalIgnoreCase) == true).ToList();
        return devs.Count > 0 ? devs : team;
    }

    /// <summary>
    /// The candidates: the devs with an issue changed in the last 30 days, most recently active first, at most 12.
    /// When none is active, the ones with any issue at all are used the same way. <paramref name="skip"/> leaves the
    /// issue being assigned out of everyone's history.
    /// </summary>
    public static IReadOnlyList<Candidate> Candidates(IReadOnlyDictionary<TeamMember, IReadOnlyList<JiraIssue>> recent,
        DateTimeOffset now, string? skip = null)
    {
        var all = recent
            .Select(kv => new Candidate(kv.Key, kv.Value
                .Where(i => skip is null || !i.Key.Equals(skip, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i => i.Updated).Take(RecentPerPerson).ToList()))
            .Where(c => c.Recent.Count > 0)
            .OrderByDescending(c => c.Recent[0].Updated)
            .ToList();
        var active = all.Where(c => now - c.Recent[0].Updated <= ActiveWithin).ToList();
        return (active.Count > 0 ? active : all).Take(MaxPeople).ToList();
    }

    /// <summary>One lower-case word per candidate (first name, letters and digits only; "2", "3" … on a clash).</summary>
    public static IReadOnlyDictionary<string, TeamMember> Keys(IReadOnlyList<Candidate> candidates)
    {
        var keys = new Dictionary<string, TeamMember>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates)
        {
            var first = c.Member.DisplayName.Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var word = new string(first.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
            if (word.Length == 0) word = "person";
            var key = word;
            for (var n = 2; keys.ContainsKey(key); n++) key = word + n;
            keys[key] = c.Member;
        }
        return keys;
    }

    /// <summary>What a candidate's option says: their name and their latest issues ("KEY [Type, Status] title").</summary>
    public static string Describe(Candidate c)
    {
        var sb = new StringBuilder(c.Member.DisplayName).Append(". Latest issues: ");
        sb.AppendJoin("; ", c.Recent.Select(i => $"{i.Key} [{(i.Type is { Length: > 0 } t ? t + ", " : "")}{i.Status}] {Short(i.Summary, 90)}"));
        return sb.ToString();
    }

    /// <summary>
    /// The ask prompt for <see cref="Function"/>: the issue as input, the project and its open issues as context, and
    /// one option per candidate.
    /// </summary>
    public static string Prompt(Issue issue, string project, IReadOnlyList<JiraIssue> openIssues,
        IReadOnlyList<Candidate> candidates, IReadOnlyDictionary<string, TeamMember> keys)
    {
        var labels = new Dictionary<string, string>();
        foreach (var (key, member) in keys)
            labels[key] = Describe(candidates.First(c => c.Member == member));
        var prompt = new
        {
            input = new
            {
                type = issue.Type is { Length: > 0 } t ? t.ToLowerInvariant() : "issue",
                number = issue.Key ?? "new",
                title = issue.Title.Trim(),
                body = Short(issue.Description.Trim(), 3000),
            },
            context = new
            {
                project = project.Trim(),
                open_issues = openIssues
                    .Where(i => issue.Key is null || !i.Key.Equals(issue.Key, StringComparison.OrdinalIgnoreCase))
                    .Select(i => $"#{i.Key} [{i.Type ?? "Issue"}] {Short(i.Summary, 120)}").ToList(),
            },
            labels,
        };
        return JsonSerializer.Serialize(prompt);
    }

    /// <summary>The project in words for Jeff: the lead's own words (the Decision context), else the projects' keys.</summary>
    public static string Project(CrewSettings s) =>
        s.DecisionContexts.GetValueOrDefault(Function)?.GetValueOrDefault("project") is { Length: > 0 } own ? own
        : s.DecisionContextText is { Length: > 0 } words ? words
        : "Jira project" + (s.ProjectKeys.Count == 1 ? " " : "s ") + string.Join(", ", s.ProjectKeys) + ".";

    /// <summary>
    /// Reads Jeff's answer: the member it names, when it named a candidate and is at least <paramref name="min"/>
    /// sure; null otherwise (unsure, abstained, or an answer that isn't one of the keys).
    /// </summary>
    public static Pick? Read(string? answer, IReadOnlyDictionary<string, TeamMember> keys, double min)
    {
        if (DecisionEngine.ParseAnswer(answer) is not { } a || !DecisionEngine.Sure(a, min)) return null;
        return keys.TryGetValue(a.Value.Trim(), out var member) ? new Pick(member, a.Confidence ?? 1) : null;
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd() + "…";
}
