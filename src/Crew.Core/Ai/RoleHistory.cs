using Crew.Core.Jira;

namespace Crew.Core.Ai;

/// <summary>
/// Who held which role on the project's past issues (Lead, QA, Developer: Jira's people fields), counted for Auto
/// assign. Jeff judges people by their issue titles only, so on its own it put one person in every role. The team's
/// own habits say otherwise: each role is held by a few people, a developer has their usual lead and QA, and one
/// person almost never holds two roles on an issue (a lead who tests their own issues does, and the counts show it).
/// </summary>
public sealed class RoleHistory
{
    private readonly Dictionary<string, Dictionary<string, int>> _held = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _filled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Field, string Person, string Other), Dictionary<string, int>> _with = [];

    /// <summary>How many past issues were counted.</summary>
    public int Issues { get; private set; }

    /// <summary>
    /// Counts <paramref name="issues"/>: for each of <paramref name="fields"/> (role field ids, not the assignee, whose
    /// holder changes with the issue's stage), who held it (the first person in it), and beside whom in the others.
    /// </summary>
    public static RoleHistory From(IEnumerable<JiraIssue> issues, IEnumerable<string> fields)
    {
        var ids = fields.Where(f => f != AssignmentFields.Assignee).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var h = new RoleHistory();
        foreach (var issue in issues)
        {
            var holders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in ids)
                if (issue.Roles?.GetValueOrDefault(f) is [var first, ..] && first.Length > 0) holders[f] = first;
            if (holders.Count == 0) continue;
            h.Issues++;
            foreach (var (f, who) in holders)
            {
                h._filled[f] = h._filled.GetValueOrDefault(f) + 1;
                var row = h._held.TryGetValue(f, out var r) ? r : h._held[f] = [];
                row[who] = row.GetValueOrDefault(who) + 1;
                foreach (var (other, them) in holders)
                {
                    if (other.Equals(f, StringComparison.OrdinalIgnoreCase)) continue;
                    var key = (f.ToLowerInvariant(), who, other.ToLowerInvariant());
                    var with = h._with.TryGetValue(key, out var w) ? w : h._with[key] = [];
                    with[them] = with.GetValueOrDefault(them) + 1;
                }
            }
        }
        return h;
    }

    /// <summary>Whether anyone held <paramref name="field"/> on the counted issues.</summary>
    public bool Knows(string field) => _filled.GetValueOrDefault(field) > 0;

    /// <summary>How many issues <paramref name="person"/> held <paramref name="field"/> on.</summary>
    public int Held(string field, string person) => _held.GetValueOrDefault(field)?.GetValueOrDefault(person) ?? 0;

    /// <summary>
    /// <paramref name="person"/>'s share of <paramref name="field"/>, smoothed (one issue added for each of the
    /// <paramref name="candidates"/>), so someone who never held it has a small chance, not none.
    /// </summary>
    public double Share(string field, string person, int candidates) =>
        (Held(field, person) + 1.0) / (_filled.GetValueOrDefault(field) + Math.Max(1, candidates));

    /// <summary>
    /// How much likelier <paramref name="person"/> holds <paramref name="field"/> when <paramref name="otherPerson"/>
    /// holds <paramref name="otherField"/>, than in general: above 1 for a usual pair (a developer and their usual
    /// lead), well under 1 for one never seen, the same person in both included (someone who is never their own QA).
    /// 1 when <paramref name="otherPerson"/> was never seen in <paramref name="otherField"/> beside it (nothing to go by).
    /// </summary>
    public double Lift(string otherField, string otherPerson, string field, string person, int candidates)
    {
        var share = Share(field, person, candidates);
        if (!_with.TryGetValue((otherField.ToLowerInvariant(), otherPerson, field.ToLowerInvariant()), out var with)) return 1;
        const double prior = 3; // issues' worth of the general share mixed in, so a pair seen once or twice doesn't decide alone
        var p = (with.GetValueOrDefault(person) + prior * share) / (with.Values.Sum() + prior);
        return p / share;
    }
}
