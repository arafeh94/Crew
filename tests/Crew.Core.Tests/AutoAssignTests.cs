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
    public void Devs_are_the_dev_group_else_everyone()
    {
        TeamMember a = new("1", "Aya", "Dev"), b = new("2", "Bob", "QA"), c = new("3", "Cy", "Developers");
        Assert.Equal([a, c], AutoAssign.Devs([a, b, c]));
        Assert.Equal([b], AutoAssign.Devs([b]));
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
        Assert.Equal("Aya. Latest issues: P-3 [Bug, In Progress] Fix Safari checkout", root.GetProperty("labels").GetProperty("aya").GetString());
    }

    [Fact]
    public void Read_takes_a_sure_answer_naming_a_candidate()
    {
        var aya = new TeamMember("a", "Aya");
        var keys = new Dictionary<string, TeamMember>(StringComparer.OrdinalIgnoreCase) { ["aya"] = aya };
        Assert.Equal(new AutoAssign.Pick(aya, 0.92), AutoAssign.Read("aya (confidence 0.92)", keys, 0.6));
        Assert.Null(AutoAssign.Read("aya (confidence 0.40)", keys, 0.6));
        Assert.Null(AutoAssign.Read("aya (confidence 0.90) [abstained: low confidence]", keys, 0.6));
        Assert.Null(AutoAssign.Read("bob (confidence 0.99)", keys, 0.6));
        Assert.Null(AutoAssign.Read("", keys, 0.6));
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
