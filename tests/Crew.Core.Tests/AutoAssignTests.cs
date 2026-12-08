using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

public class AutoAssignTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static JiraIssue Issue(string key, string summary, int daysAgo, string type = "Task") =>
        new(key, summary, "In Progress", null, null, Now.AddDays(-daysAgo), null, 0, 0, Type: type);

    [Fact]
    public void People_are_the_chosen_group_else_everyone()
    {
        TeamMember a = new("1", "Aya", "Dev"), b = new("2", "Bob", "QA"), c = new("3", "Cy", "Developers");
        Assert.Equal([b], AutoAssign.People([a, b, c], " qa "));
        Assert.Equal([a, b, c], AutoAssign.People([a, b, c], null));
        Assert.Equal([a, b, c], AutoAssign.People([a, b, c], "Gone"));
    }

    [Fact]
    public void Candidates_are_the_active_most_recent_first_at_most_twelve_and_skip_the_issue()
    {
        var recent = new Dictionary<TeamMember, IReadOnlyList<JiraIssue>>();
        for (var n = 0; n < 15; n++)
            recent[new TeamMember($"id{n}", $"Dev {n}")] = [Issue($"P-{n}", "work", daysAgo: n)];
        var idle = new TeamMember("idle", "Idle");
        recent[idle] = [Issue("P-99", "old", daysAgo: 90)];
        var nobody = new TeamMember("none", "Nobody");
        recent[nobody] = [];

        var list = AutoAssign.Candidates(recent, Now);
        Assert.Equal(AutoAssign.MaxPeople, list.Count);
        Assert.Equal("id0", list[0].Member.AccountId);
        Assert.DoesNotContain(list, c => c.Member == idle || c.Member == nobody);

        // The issue being assigned isn't anyone's history.
        var one = new Dictionary<TeamMember, IReadOnlyList<JiraIssue>> { [idle] = [Issue("P-7", "this one", 0), Issue("P-8", "older", 2)] };
        Assert.Equal(["P-8"], AutoAssign.Candidates(one, Now, skip: "p-7")[0].Recent.Select(i => i.Key));
    }

    [Fact]
    public void Nobody_active_falls_back_to_anyone_with_history()
    {
        var old = new TeamMember("o", "Old");
        var list = AutoAssign.Candidates(new Dictionary<TeamMember, IReadOnlyList<JiraIssue>> { [old] = [Issue("P-1", "x", 200)] }, Now);
        Assert.Equal([old], list.Select(c => c.Member));
    }

    [Fact]
    public void Keys_are_one_lower_case_word_each_unique()
    {
        var cs = new[] { "Mohamad Hammoud", "mohamad.yehya", "aya.shahal", "Ünal" }
            .Select((n, i) => new AutoAssign.Candidate(new TeamMember($"{i}", n), [])).ToList();
        var keys = AutoAssign.Keys(cs);
        Assert.Equal(["mohamad", "mohamad2", "aya", "nal"], keys.Keys);
        Assert.All(keys.Keys, k => Assert.Matches("^[a-z0-9]+$", k));
    }

    [Fact]
    public void Prompt_has_the_issue_the_context_and_one_option_per_candidate()
    {
        var aya = new TeamMember("a", "Aya");
        var cs = new[] { new AutoAssign.Candidate(aya, [Issue("P-3", "Fix Safari checkout", 1, "Bug")]) };
        var keys = AutoAssign.Keys(cs);
        var prompt = AutoAssign.Prompt(new AutoAssign.Issue("P-9", "Pay button dead on iOS", "Nothing happens on tap.", "Bug"),
            "A bakery shop app.", [Issue("P-9", "self", 0), Issue("P-4", "Cart badge", 3)], cs, keys);
        using var doc = JsonDocument.Parse(prompt);
        var root = doc.RootElement;
        Assert.Equal("bug", root.GetProperty("input").GetProperty("type").GetString());
        Assert.Equal("Pay button dead on iOS", root.GetProperty("input").GetProperty("title").GetString());
        Assert.Equal("A bakery shop app.", root.GetProperty("context").GetProperty("project").GetString());
        Assert.Equal(["#P-4 [Task] Cart badge"], root.GetProperty("context").GetProperty("open_issues").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("Aya. Latest issues as Assignee: Fix Safari checkout", root.GetProperty("labels").GetProperty("aya").GetString());
    }

    [Fact]
    public void Prompt_names_the_position_always_and_who_holds_the_other_roles()
    {
        var aya = new TeamMember("a", "Aya");
        var cs = new[] { new AutoAssign.Candidate(aya, [Issue("P-3", "Fix Safari checkout", 1, "Bug")]) };
        var keys = AutoAssign.Keys(cs);
        JsonElement Input(AutoAssign.Issue i) =>
            JsonDocument.Parse(AutoAssign.Prompt(i, "A shop.", [], cs, keys)).RootElement.GetProperty("input");

        // The assignee: named as the position too, with no one else known.
        var owner = Input(new AutoAssign.Issue("P-9", "Pay button dead", "", "Bug"));
        Assert.Equal("Assignee", owner.GetProperty("position").GetString());
        Assert.Contains("Assignee", owner.GetProperty("role").GetString());
        Assert.False(owner.TryGetProperty("people_on_issue", out _));

        // QA, with the lead and the developer already chosen.
        var qa = Input(new AutoAssign.Issue("P-9", "Pay button dead", "", "Bug", Role: "QA",
            People: new Dictionary<string, string> { ["Lead"] = "Aya Shaheen", ["Developer"] = "Mohammad Ahmad" }));
        Assert.Equal("QA", qa.GetProperty("position").GetString());
        Assert.Contains("QA", qa.GetProperty("role").GetString());
        var people = qa.GetProperty("people_on_issue");
        Assert.Equal("Aya Shaheen", people.GetProperty("Lead").GetString());
        Assert.Equal("Mohammad Ahmad", people.GetProperty("Developer").GetString());
    }

    [Fact]
    public void A_role_offers_only_the_people_who_held_it_described_by_those_issues()
    {
        TeamMember qa = new("q", "Quinn"), dev = new("d", "Dana");
        var assigned = new Dictionary<TeamMember, IReadOnlyList<JiraIssue>>
        {
            [qa] = [Issue("P-1", "Build login", 1)],
            [dev] = [Issue("P-2", "Build cart", 2)],
        };
        var asQa = new Dictionary<TeamMember, IReadOnlyList<JiraIssue>>
        {
            [qa] = [Issue("P-3", "Test checkout", 1), Issue("P-9", "This one", 0)],
            [dev] = [],
        };

        // Dana was never the QA: not offered as the QA, however many issues she was assigned.
        var q = Assert.Single(AutoAssign.Candidates(assigned, Now, skip: "P-9", held: asQa, position: "QA"));
        Assert.Equal(qa, q.Member);
        Assert.Equal("QA", q.As);
        Assert.Equal(["P-3"], q.Recent.Select(i => i.Key));
        Assert.Equal("Quinn. Latest issues as QA: Test checkout", AutoAssign.Describe(q));

        // Nobody ever held it (a new field): everyone, by their assignee issues.
        var none = new Dictionary<TeamMember, IReadOnlyList<JiraIssue>> { [qa] = [], [dev] = [] };
        var fallback = AutoAssign.Candidates(assigned, Now, held: none, position: "QA");
        Assert.Equal(2, fallback.Count);
        Assert.Equal("Dana. Latest issues as Assignee: Build cart", AutoAssign.Describe(fallback.Single(c => c.Member == dev)));

        Assert.Equal("assignee = \"q\"", AutoAssign.HeldJql(null, "q"));
        Assert.Equal("assignee = \"q\"", AutoAssign.HeldJql(AssignmentFields.Assignee, "q"));
        Assert.Equal("cf[10050] = \"q\"", AutoAssign.HeldJql("customfield_10050", "q"));
    }

    [Fact]
    public void Read_always_takes_the_first_choice_however_sure()
    {
        TeamMember aya = new("a", "Aya"), said = new("s", "Said");
        var keys = new Dictionary<string, TeamMember>(StringComparer.OrdinalIgnoreCase) { ["aya"] = aya, ["said"] = said };
        Assert.Equal(new AutoAssign.Pick(aya, 0.92), AutoAssign.Read(new DecisionEngine.Answer("aya", 0.92, false), keys));
        // Held back (low confidence) still names the person; the fit says how sure.
        var unsure = AutoAssign.Read(new DecisionEngine.Answer("aya", 0.33, true), keys);
        Assert.Equal(aya, unsure!.Member);
        Assert.Equal("Possible fit", unsure.Fit);
        // An answer that isn't a candidate: the highest-scored candidate.
        var other = new DecisionEngine.Answer("other", 0.5, false, [new("other", 0.5), new("said", 0.3), new("aya", 0.2)]);
        Assert.Equal(new AutoAssign.Pick(said, 0.3), AutoAssign.Read(other, keys));
        Assert.Null(AutoAssign.Read(new DecisionEngine.Answer("bob", 0.9, false), keys));
        Assert.Null(AutoAssign.Read(null, keys));
    }

    [Theory]
    [InlineData(0.95, "Strong fit")]
    [InlineData(0.70, "Strong fit")]
    [InlineData(0.50, "Good fit")]
    [InlineData(0.33, "Possible fit")]
    [InlineData(0.10, "Weak fit")]
    public void Fit_names_how_well_a_pick_fits(double confidence, string fit) => Assert.Equal(fit, AutoAssign.Fit(confidence));

    [Fact]
    public void Run_ranks_everyone_by_jeffs_probability()
    {
        TeamMember aya = new("a", "Aya"), said = new("s", "Said");
        var cs = new[] { new AutoAssign.Candidate(aya, []), new AutoAssign.Candidate(said, []) };
        var keys = AutoAssign.Keys(cs);
        var answer = new DecisionEngine.Answer("said", 0.7, false, [new("said", 0.7), new("aya", 0.3)]);
        var run = new AutoAssign.Run(new AutoAssign.Issue(null, "t", "", null), "p", [], cs, keys, answer, AutoAssign.Read(answer, keys), "jeff", DateTimeOffset.Now);
        Assert.Equal([("Said", 0.7), ("Aya", 0.3)], run.Ranking.Select(r => (r.Candidate.Member.DisplayName, r.Probability)));
    }

    [Fact]
    public void Project_words_come_from_the_decision_context_else_the_project_keys()
    {
        var s = new CrewSettings { ProjectKeys = ["INSTRUCT"] };
        Assert.Equal("Jira project INSTRUCT.", AutoAssign.Project(s));
        s.DecisionContextText = "We build a tutoring app.";
        Assert.Equal("We build a tutoring app.", AutoAssign.Project(s));
        s.DecisionContexts[AutoAssign.Function] = new() { ["project"] = "Tutoring app; web and API." };
        Assert.Equal("Tutoring app; web and API.", AutoAssign.Project(s));
    }
}
