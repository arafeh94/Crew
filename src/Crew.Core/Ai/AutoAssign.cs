using System.Text;
using System.Text.Json;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Ai;

/// <summary>
/// Auto assign: the decision provider (Jeff) picks who should take an issue. The candidates are the people of the group
/// set for it (Settings → Models; the whole team when none), the 12 most recently active, each described by the titles of the last 20 issues assigned to them; Jeff gets
/// the issue (title, type, description; no comments), the position being filled (Assignee, Lead, QA…) and who already
/// holds the issue's other people fields, the project in words and its open issues, and answers with one
/// candidate's key, how sure it is, and every candidate's probability. Its first choice is always taken, labelled with
/// how well it fits (<see cref="Fit"/>); the lead confirms.
/// </summary>
public static class AutoAssign
{
    /// <summary>Jeff's function for "who on the team owns this new issue".</summary>
    public const string Function = "jeff.engineering.issue-route.owner";

    /// <summary>The most people one question can name (the function takes up to 12 options).</summary>
    public const int MaxPeople = 12;

    /// <summary>How many of a person's latest issues describe them (by title).</summary>
    public const int RecentPerPerson = 20;

    /// <summary>Someone is active when one of their issues changed within this long.</summary>
    public static readonly TimeSpan ActiveWithin = TimeSpan.FromDays(30);

    /// <summary>The issue to assign: an existing one (with its key) or one being written.</summary>
    /// <param name="Role">The people field being filled (QA, Dev, Lead…); null for the assignee.</param>
    /// <param name="People">
    /// Who is already in the issue's other people fields (field name → name, e.g. Lead → Aya), for Jeff to predict from.
    /// </param>
    /// <param name="FieldId">The role's Jira field (customfield_10050): each candidate's history is their issues in it.</param>
    /// <param name="Held">The same people by field id → account id (roles only), for the team's history (<see cref="Weigh"/>).</param>
    public sealed record Issue(string? Key, string Title, string Description, string? Type, string? Role = null,
        IReadOnlyDictionary<string, string>? People = null, string? FieldId = null, IReadOnlyDictionary<string, string>? Held = null)
    {
        /// <summary>The people field being filled, by its name: the role, or "Assignee".</summary>
        public string Position => Role is { Length: > 0 } r ? r : "Assignee";
    }

    /// <summary>A dev Jeff may pick, with their latest issues (newest first) and the position they held in them.</summary>
    public sealed record Candidate(TeamMember Member, IReadOnlyList<JiraIssue> Recent, string As = "Assignee");

    /// <summary>
    /// JQL for the issues where <paramref name="accountId"/> holds a people field: the assignee, or a role's custom
    /// field (customfield_10050 → cf[10050], which also matches a field holding several people).
    /// </summary>
    public static string HeldJql(string? fieldId, string accountId)
    {
        var who = '"' + accountId.Replace("\"", "") + '"';
        if (fieldId is null || fieldId == AssignmentFields.Assignee) return "assignee = " + who;
        return fieldId.StartsWith("customfield_", StringComparison.Ordinal)
            ? $"cf[{fieldId["customfield_".Length..]}] = {who}"
            : $"{fieldId} = {who}";
    }

    /// <summary>Jeff's pick and how sure it is (0 to 1).</summary>
    public sealed record Pick(TeamMember Member, double Confidence)
    {
        /// <summary>How well the pick fits, in words (<see cref="AutoAssign.Fit"/>).</summary>
        public string Fit => AutoAssign.Fit(Confidence);
    }

    /// <summary>One auto assign: what Jeff was given and what it answered, for the More tab.</summary>
    /// <param name="Final">
    /// Each candidate's chance (by key) once the team's history is weighed in (<see cref="Weigh"/>); null when there was
    /// no history: then Jeff's own.
    /// </param>
    public sealed record Run(Issue Issue, string Project, IReadOnlyList<string> OpenIssues, IReadOnlyList<Candidate> Candidates,
        IReadOnlyDictionary<string, TeamMember> Keys, DecisionEngine.Answer? Answer, Pick? Pick, string Provider, DateTimeOffset At,
        IReadOnlyDictionary<string, double>? Final = null)
    {
        /// <summary>Every candidate with their chance (the history weighed in, else Jeff's), highest first.</summary>
        public IReadOnlyList<(Candidate Candidate, string Key, double Probability)> Ranking =>
            Keys.Select(kv => (Candidates.First(c => c.Member == kv.Value), kv.Key, Final?.GetValueOrDefault(kv.Key) ?? JeffScore(kv.Key)))
                .OrderByDescending(x => x.Item3).ToList();

        /// <summary>Jeff's own probability for a candidate (0 for one it gave none).</summary>
        public double JeffScore(string key) =>
            Answer?.Scores?.FirstOrDefault(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value ?? 0;
    }

    /// <summary>
    /// Jeff's probabilities for a role (by candidate key) with the team's history weighed in: each person's share of
    /// the role, and how they go with who holds the issue's other roles (<see cref="RoleHistory.Lift"/>), so a lead
    /// isn't made the QA of their own issue unless they do that. Jeff alone for the assignee (who holds it changes with
    /// the issue's stage) or when the role has no history. Sums to 1.
    /// </summary>
    public static IReadOnlyDictionary<string, double> Weigh(Issue issue, IReadOnlyDictionary<string, TeamMember> keys,
        Func<string, double> jeff, RoleHistory? history)
    {
        var field = issue.FieldId;
        var useHistory = history is not null && field is { Length: > 0 } && field != AssignmentFields.Assignee && history.Knows(field);
        var raw = keys.ToDictionary(kv => kv.Key, kv =>
        {
            var p = jeff(kv.Key) + 0.02; // a little for everyone: Jeff's zero is a guess too
            if (!useHistory) return p;
            var who = kv.Value.AccountId;
            // Softened: Jeff reads titles, and its 0.99 for someone who is rarely the Lead must not outweigh the team's
            // habit; it still orders people the history can't tell apart (developers, spread evenly).
            p = Math.Sqrt(p) * history!.Share(field!, who, keys.Count);
            foreach (var (other, them) in issue.Held ?? new Dictionary<string, string>())
                if (!other.Equals(field, StringComparison.OrdinalIgnoreCase) && them.Length > 0)
                    p *= history.Lift(other, them, field!, who, keys.Count);
            return p;
        }, StringComparer.OrdinalIgnoreCase);
        var sum = raw.Values.Sum();
        return raw.ToDictionary(kv => kv.Key, kv => sum > 0 ? kv.Value / sum : 0, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Auto for several roles at once: the people for <paramref name="chances"/> (field id → account id → chance, each
    /// already weighed against the roles held before) chosen together, the best combination of each role's chance and
    /// how the picks go with each other in the team's history (<see cref="RoleHistory.Lift"/>). Asked one by one, each
    /// role's best was taken alone and one person could end up Lead, QA and Developer. Each role's
    /// <paramref name="top"/> best are tried.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Joint(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> chances,
        RoleHistory? history, int top = 6)
    {
        var fields = chances.Where(c => c.Value.Count > 0).Select(c => c.Key).ToList();
        var options = fields.Select(f => chances[f].OrderByDescending(kv => kv.Value).Take(top).ToList()).ToList();
        var best = new Dictionary<string, string>();
        var bestScore = double.NegativeInfinity;
        var pick = new int[fields.Count];
        void Try(int i, double score)
        {
            if (i == fields.Count)
            {
                if (score <= bestScore) return;
                bestScore = score;
                best = fields.Select((f, n) => (f, options[n][pick[n]].Key)).ToDictionary(x => x.f, x => x.Key);
                return;
            }
            for (var c = 0; c < options[i].Count; c++)
            {
                pick[i] = c;
                var (who, chance) = options[i][c];
                var s = score + Math.Log(Math.Max(chance, 1e-9));
                if (history is not null)
                    for (var j = 0; j < i; j++)
                    {
                        var (them, _) = options[j][pick[j]];
                        if (history.Knows(fields[j]) && history.Knows(fields[i]))
                            s += Math.Log(history.Lift(fields[j], them, fields[i], who, chances[fields[i]].Count));
                    }
                Try(i + 1, s);
            }
        }
        Try(0, 0);
        return best;
    }

    /// <summary>JQL for issues where any of <paramref name="fields"/> (role field ids) is filled: the history's search.</summary>
    public static string FilledJql(IEnumerable<string> fields) =>
        "(" + string.Join(" OR ", fields.Select(f => f.StartsWith("customfield_", StringComparison.Ordinal)
            ? $"cf[{f["customfield_".Length..]}] is not EMPTY" : $"{f} is not EMPTY")) + ")";

    /// <summary>
    /// How well a pick fits, from Jeff's confidence: Strong fit (70% and up), Good fit (45%), Possible fit (25%),
    /// Weak fit below that.
    /// </summary>
    public static string Fit(double confidence) => confidence switch
    {
        >= 0.70 => "Strong fit",
        >= 0.45 => "Good fit",
        >= 0.25 => "Possible fit",
        _ => "Weak fit",
    };

    /// <summary>
    /// Who Auto assign picks from: the members of <paramref name="group"/> (the group set for it), or the whole team
    /// when none is set or the group has no one (renamed, emptied).
    /// </summary>
    public static IReadOnlyList<TeamMember> People(IReadOnlyList<TeamMember> team, string? group)
    {
        var members = string.IsNullOrWhiteSpace(group) ? [] : TeamGroups.Members(team, group);
        return members.Count > 0 ? members : team;
    }

    /// <summary>
    /// The candidates: the people with an issue changed in the last 30 days, most recently active first, at most 12.
    /// When none is active, the ones with any issue at all are used the same way. <paramref name="skip"/> leaves the
    /// issue being assigned out of everyone's history. For a role (<paramref name="held"/>: each person's issues in that
    /// role's field), only the people who have held it are candidates, each described by those issues: someone who was
    /// never the QA isn't offered as the QA. Only when nobody has ever held it (a new field) are the assignee issues used.
    /// </summary>
    public static IReadOnlyList<Candidate> Candidates(IReadOnlyDictionary<TeamMember, IReadOnlyList<JiraIssue>> recent,
        DateTimeOffset now, string? skip = null, IReadOnlyDictionary<TeamMember, IReadOnlyList<JiraIssue>>? held = null,
        string? position = null)
    {
        List<JiraIssue> Latest(IReadOnlyList<JiraIssue> issues) => issues
            .Where(i => skip is null || !i.Key.Equals(skip, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.Updated).Take(RecentPerPerson).ToList();
        var inRole = position is { Length: > 0 } && held is not null
            ? held.Select(kv => new Candidate(kv.Key, Latest(kv.Value), position)).Where(c => c.Recent.Count > 0).ToList()
            : [];
        var all = (inRole.Count > 0 ? inRole : recent.Select(kv => new Candidate(kv.Key, Latest(kv.Value))))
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

    /// <summary>What a candidate's option says: their name and the titles of their latest issues, newest first.</summary>
    public static string Describe(Candidate c)
    {
        var sb = new StringBuilder(c.Member.DisplayName).Append($". Latest issues as {c.As}: ");
        sb.AppendJoin("; ", c.Recent.Select(i => Short(i.Summary.Trim(), 80)));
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
                // The people field being filled, always (Assignee, Lead, QA, Developer…): who should take that part.
                position = issue.Position,
                role = issue.Role is { Length: > 0 } r
                    ? $"Pick who should be the {r} on this issue (Jira's \"{r}\" field), not its owner."
                    : "Pick who should be the Assignee on this issue: its owner, who does the work.",
                // Who already holds the issue's other people fields, to predict from (a lead's usual QA, a dev pair).
                people_on_issue = issue.People is { Count: > 0 } people ? people : null,
            },
            context = new { project = project.Trim(), open_issues = OpenLines(issue, openIssues) },
            labels,
        };
        // No "people_on_issue" when none is known.
        return JsonSerializer.Serialize(prompt, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
    }

    /// <summary>The open issues as Jeff reads them ("#KEY [Type] title"), without the one being assigned.</summary>
    public static IReadOnlyList<string> OpenLines(Issue issue, IReadOnlyList<JiraIssue> openIssues) => openIssues
        .Where(i => issue.Key is null || !i.Key.Equals(issue.Key, StringComparison.OrdinalIgnoreCase))
        .Select(i => $"#{i.Key} [{i.Type ?? "Issue"}] {Short(i.Summary, 120)}").ToList();

    /// <summary>The project in words for Jeff: the lead's own words (the Decision context), else the projects' keys.</summary>
    public static string Project(CrewSettings s) =>
        s.DecisionContexts.GetValueOrDefault(Function)?.GetValueOrDefault("project") is { Length: > 0 } own ? own
        : s.DecisionContextText is { Length: > 0 } words ? words
        : "Jira project" + (s.ProjectKeys.Count == 1 ? " " : "s ") + string.Join(", ", s.ProjectKeys) + ".";

    /// <summary>
    /// Jeff's first choice, however sure (even when it held back: the fit says how sure): the candidate it names, or
    /// when it named something else ("other"), the candidate it scored highest. Null when there's neither.
    /// </summary>
    public static Pick? Read(DecisionEngine.Answer? a, IReadOnlyDictionary<string, TeamMember> keys)
    {
        if (a is null) return null;
        if (keys.TryGetValue(a.Value.Trim(), out var member))
            return new Pick(member, a.Confidence ?? a.Scores?.FirstOrDefault(s => s.Key.Equals(a.Value, StringComparison.OrdinalIgnoreCase)).Value ?? 1);
        foreach (var (key, p) in a.Scores ?? [])
            if (keys.TryGetValue(key, out var best)) return new Pick(best, p);
        return null;
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd() + "…";
}
