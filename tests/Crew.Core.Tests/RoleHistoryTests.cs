using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>
/// Auto assign with the team's history: the team (INSTRUCT, Dec 2026) has two usual leads, one main QA, many
/// developers each with their usual lead, and almost never one person in two roles. Jeff alone, judging by issue
/// titles, put the same person in Lead, QA and Developer.
/// </summary>
public class RoleHistoryTests
{
    private const string Lead = "customfield_10126", Qa = "customfield_10124", Dev = "customfield_10125";

    private static JiraIssue Past(int n, string? lead, string? qa, string? dev)
    {
        var roles = new Dictionary<string, IReadOnlyList<string>>();
        if (lead is not null) roles[Lead] = [lead];
        if (qa is not null) roles[Qa] = [qa];
        if (dev is not null) roles[Dev] = [dev];
        return new JiraIssue($"I-{n}", "past", "Done", null, null, DateTimeOffset.UnixEpoch, null, 0, 0, Roles: roles);
    }

    /// <summary>
    /// ahmad leads aya's and said's issues; dab leads fouad's and leads and tests his own; nour tests most, mazhar some.
    /// </summary>
    private static RoleHistory Team()
    {
        var issues = new List<JiraIssue>();
        var n = 0;
        for (var i = 0; i < 8; i++) issues.Add(Past(n++, "ahmad", "nour", "aya"));
        for (var i = 0; i < 6; i++) issues.Add(Past(n++, "ahmad", "mazhar", "said"));
        for (var i = 0; i < 9; i++) issues.Add(Past(n++, "dab", "nour", "fouad"));
        for (var i = 0; i < 5; i++) issues.Add(Past(n++, "dab", "dab", "yehya"));
        for (var i = 0; i < 10; i++) issues.Add(Past(n++, null, "nour", null)); // QA only: issues nour checks herself
        issues.Add(Past(n++, null, "ahmad", null)); // ahmad was QA once
        return RoleHistory.From(issues, [Lead, Qa, Dev, AssignmentFields.Assignee]);
    }

    private static readonly IReadOnlyDictionary<string, TeamMember> Keys = new Dictionary<string, TeamMember>
    {
        ["ahmad"] = new("ahmad", "Mohammad Ahmad"),
        ["dab"] = new("dab", "Dabberni"),
        ["nour"] = new("nour", "Nour"),
        ["mazhar"] = new("mazhar", "Mazhar"),
    };

    private static Func<string, double> Jeff(params (string Key, double P)[] scores) =>
        key => scores.FirstOrDefault(s => s.Key == key).P;

    private static AutoAssign.Issue Asking(string field, IReadOnlyDictionary<string, string>? held = null) =>
        new("I-99", "Investigate duplicate answers", "", "Task", Role: "role", FieldId: field, Held: held);

    [Fact]
    public void Counts_who_held_each_role()
    {
        var h = Team();
        Assert.Equal(39, h.Issues);
        Assert.Equal(27, h.Held(Qa, "nour"));
        Assert.Equal(14, h.Held(Lead, "ahmad"));
        Assert.True(h.Knows(Dev));
        Assert.False(h.Knows(AssignmentFields.Assignee)); // its holder changes with the issue's stage: not counted
        Assert.True(h.Share(Qa, "nour", 4) > 10 * h.Share(Qa, "ahmad", 4));
    }

    [Fact]
    public void A_developer_goes_with_their_usual_lead_and_nobody_is_their_own_qa_unless_they_do_that()
    {
        var h = Team();
        Assert.True(h.Lift(Dev, "fouad", Lead, "dab", 4) > 1.5);
        Assert.True(h.Lift(Dev, "fouad", Lead, "ahmad", 4) < 0.6);
        Assert.True(h.Lift(Lead, "ahmad", Qa, "ahmad", 4) < 0.2); // ahmad never tests what he leads
        Assert.True(h.Lift(Lead, "dab", Qa, "dab", 4) > 1); // dab does
        Assert.Equal(1, h.Lift(Dev, "newcomer", Lead, "dab", 4)); // nothing to go by
    }

    [Fact]
    public void The_history_outweighs_jeff_reading_titles_for_a_role_one_person_rarely_holds()
    {
        // Jeff, by titles, said ahmad for QA with 0.86 (INSTRUCT-381); ahmad was QA once, nour on most issues.
        var chances = AutoAssign.Weigh(Asking(Qa), Keys, Jeff(("ahmad", 0.86), ("nour", 0.10), ("mazhar", 0.04)), Team());
        Assert.Equal("nour", chances.MaxBy(c => c.Value).Key);
        Assert.Equal(1, chances.Values.Sum(), 6);
    }

    [Fact]
    public void Who_holds_the_other_roles_moves_the_pick()
    {
        // Fouad develops it: his usual lead is dab, even if Jeff leans to ahmad.
        var chances = AutoAssign.Weigh(Asking(Lead, new Dictionary<string, string> { [Dev] = "fouad" }), Keys,
            Jeff(("ahmad", 0.55), ("dab", 0.40)), Team());
        Assert.Equal("dab", chances.MaxBy(c => c.Value).Key);
    }

    [Fact]
    public void The_assignee_and_a_role_without_history_are_jeffs_alone()
    {
        var jeff = Jeff(("ahmad", 0.7), ("nour", 0.3));
        var assignee = AutoAssign.Weigh(Asking(AssignmentFields.Assignee), Keys, jeff, Team());
        var fresh = AutoAssign.Weigh(Asking("customfield_99999"), Keys, jeff, Team());
        Assert.Equal("ahmad", assignee.MaxBy(c => c.Value).Key);
        Assert.Equal("ahmad", fresh.MaxBy(c => c.Value).Key);
        Assert.Equal("ahmad", AutoAssign.Weigh(Asking(Qa), Keys, jeff, null).MaxBy(c => c.Value).Key);
    }

    [Fact]
    public void Roles_chosen_together_dont_put_one_person_in_every_role()
    {
        // Each role alone leans to ahmad (as Auto did on INSTRUCT-198 and 381).
        var chances = new Dictionary<string, IReadOnlyDictionary<string, double>>
        {
            [Lead] = new Dictionary<string, double> { ["ahmad"] = 0.55, ["dab"] = 0.45 },
            [Qa] = new Dictionary<string, double> { ["ahmad"] = 0.50, ["nour"] = 0.40, ["mazhar"] = 0.10 },
        };
        var picks = AutoAssign.Joint(chances, Team());
        Assert.Equal("ahmad", picks[Lead]);
        Assert.NotEqual("ahmad", picks[Qa]);
        // Without a history each role takes its own best.
        Assert.Equal("ahmad", AutoAssign.Joint(chances, null)[Qa]);
    }

    [Fact]
    public void Roles_chosen_together_keep_a_pair_the_team_really_has()
    {
        // dab leads and tests his own issues: chosen together, that stays possible.
        var chances = new Dictionary<string, IReadOnlyDictionary<string, double>>
        {
            [Lead] = new Dictionary<string, double> { ["dab"] = 0.8, ["ahmad"] = 0.2 },
            [Qa] = new Dictionary<string, double> { ["dab"] = 0.6, ["nour"] = 0.4 },
        };
        var picks = AutoAssign.Joint(chances, Team());
        Assert.Equal("dab", picks[Lead]);
        Assert.Equal("dab", picks[Qa]);
    }

    /// <summary>The team, plus mh: a developer who led one issue and tested it himself (INSTRUCT-162's mix-up).</summary>
    private static RoleHistory TeamWithMh()
    {
        var list = new List<JiraIssue>();
        var k = 0;
        for (var i = 0; i < 8; i++) list.Add(Past(k++, "ahmad", "nour", "aya"));
        for (var i = 0; i < 6; i++) list.Add(Past(k++, "ahmad", "mazhar", "said"));
        for (var i = 0; i < 9; i++) list.Add(Past(k++, "dab", "nour", "fouad"));
        for (var i = 0; i < 5; i++) list.Add(Past(k++, "dab", "dab", "yehya"));
        for (var i = 0; i < 6; i++) list.Add(Past(k++, "ahmad", "nour", "mh"));
        list.Add(Past(k++, "mh", "mh", "layla"));
        return RoleHistory.From(list, [Lead, Qa, Dev]);
    }

    [Fact]
    public void Once_in_two_roles_is_an_exception_not_a_habit()
    {
        var h = TeamWithMh();
        Assert.True(h.Lift(Lead, "mh", Qa, "mh", 4) <= 1); // led and tested one issue: not boosted
        Assert.True(h.Lift(Lead, "dab", Qa, "dab", 4) > 1); // five times: his habit
        Assert.InRange(h.Lift(Dev, "fouad", Lead, "dab", 4), 1.01, 3); // boosts stay bounded
    }

    [Fact]
    public void Jeff_sure_of_a_rare_lead_doesnt_outweigh_the_usual_ones()
    {
        // INSTRUCT-162: Jeff said mh for Lead with 0.99; mh led one issue of 35, ahmad 20.
        var keys = new Dictionary<string, TeamMember> { ["mh"] = new("mh", "mohamad.hammoud"), ["ahmad"] = new("ahmad", "Mohammad Ahmad"), ["dab"] = new("dab", "Dabberni") };
        var chances = AutoAssign.Weigh(Asking(Lead), keys, Jeff(("mh", 0.99), ("ahmad", 0.005), ("dab", 0.005)), TeamWithMh());
        Assert.NotEqual("mh", chances.MaxBy(c => c.Value).Key);
    }

    [Fact]
    public void A_role_is_offered_to_everyone_who_held_it()
    {
        var qa = TeamWithMh().Holders(Qa);
        Assert.Equal(["dab", "mazhar", "mh", "nour"], qa.Keys.Order());
        Assert.Equal(23, qa["nour"].Count);
    }

    [Fact]
    public void The_history_search_finds_issues_with_any_role_filled() =>
        Assert.Equal("(cf[10126] is not EMPTY OR cf[10124] is not EMPTY OR labels is not EMPTY)",
            AutoAssign.FilledJql([Lead, Qa, "labels"]));
}
