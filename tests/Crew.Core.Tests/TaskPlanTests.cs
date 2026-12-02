using System.Net;
using System.Text.Json;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class TaskPlanTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Theory]
    [InlineData(null, "2026-12-05", "Pick a difficulty tier.")]
    [InlineData(4, "2026-12-05", "4 is not a tier (1, 2, 3, 5, 8, 13, 21).")]
    [InlineData(5, null, "Pick an expected completion date.")]
    [InlineData(5, "2026-11-30", "The expected completion date is in the past.")]
    [InlineData(5, "2026-12-01", null)]
    [InlineData(21, "2027-01-10", null)]
    public void Problem_ValidatesTierAndDate(int? points, string? due, string? expected) =>
        Assert.Equal(expected, TaskPlan.Problem(points, due is null ? null : DateOnly.Parse(due), Today));

    [Fact]
    public async Task Assign_WritesPlanThenAssigns()
    {
        var jira = new FakeJira();
        await new AssignmentService(jira).AssignAsync("proj-5", new TeamMember("t1", "Tom"), CancellationToken.None, new TaskPlan(8, new DateOnly(2026, 12, 12)));
        var (key, fields) = Assert.Single(jira.Updated);
        Assert.Equal("PROJ-5", key);
        Assert.Equal(8, fields["customfield_10016"]);
        Assert.Equal("2026-12-12", fields["duedate"]);
        Assert.Equal(("PROJ-5", "t1"), jira.Assigned[0]);
    }

    [Fact]
    public async Task Assign_SetsEveryPointsField_WhenBothExist()
    {
        var jira = new FakeJira();
        jira.Editable["customfield_10028"] = "Story Points";
        await new AssignmentService(jira).AssignAsync("P-1", new TeamMember("t1", "Tom"), CancellationToken.None, new TaskPlan(3, Today));
        var fields = jira.Updated[0].Fields;
        Assert.Equal(3, fields["customfield_10016"]);
        Assert.Equal(3, fields["customfield_10028"]);
    }

    [Fact]
    public async Task Assign_NoPointsField_FailsWithoutAssigning()
    {
        var jira = new FakeJira();
        jira.Editable.Remove("customfield_10016");
        var ex = await Assert.ThrowsAsync<JiraException>(() =>
            new AssignmentService(jira).AssignAsync("P-1", new TeamMember("t1", "Tom"), CancellationToken.None, new TaskPlan(3, Today)));
        Assert.Contains("Story Points", ex.Message);
        Assert.Empty(jira.Assigned);
        Assert.Empty(jira.Updated);
    }

    [Fact]
    public async Task Create_AppliesPlanToNewIssue()
    {
        var jira = new FakeJira();
        jira.IssueTypes.Add(new IssueTypeInfo("10", "Task", false));
        var d = new IssueDraft("PROJ", "task", new TeamMember("t1", "Tom"), "Do it", "desc", "do it", null);
        var created = await new QuickIssueService(jira, new FakeRelay()).CreateAsync(d, CancellationToken.None, new TaskPlan(13, new DateOnly(2026, 12, 20)));
        Assert.Equal(created.Key, jira.Updated[0].Key);
        Assert.Equal(13, jira.Updated[0].Fields["customfield_10016"]);
    }

    [Fact]
    public async Task JiraClient_EditMetaAndUpdate()
    {
        var h = new FakeHttpHandler()
            .Respond("""{"fields":{"duedate":{"name":"Due date"},"customfield_10016":{"name":"Story point estimate"}}}""")
            .Respond("", HttpStatusCode.NoContent);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        var f = await c.EditableFieldsAsync("P-1", CancellationToken.None);
        Assert.Equal("Story point estimate", f["customfield_10016"]);
        Assert.EndsWith("/rest/api/3/issue/P-1/editmeta", h.Requests[0].RequestUri!.AbsolutePath);

        await c.UpdateFieldsAsync("P-1", new Dictionary<string, object?> { ["duedate"] = "2026-12-12", ["customfield_10016"] = 5 }, CancellationToken.None);
        Assert.Equal(HttpMethod.Put, h.Requests[1].Method);
        Assert.EndsWith("/rest/api/3/issue/P-1", h.Requests[1].RequestUri!.AbsolutePath);
        var body = JsonDocument.Parse(h.Bodies[1]!).RootElement.GetProperty("fields");
        Assert.Equal(5, body.GetProperty("customfield_10016").GetInt32());
        Assert.Equal("2026-12-12", body.GetProperty("duedate").GetString());
    }

    [Fact]
    public async Task JiraClient_PeopleFields_ReadsUserPickers()
    {
        var h = new FakeHttpHandler()
            .Respond("""{"fields":{"assignee":{"name":"Assignee","schema":{"type":"user"}},"customfield_1":{"name":"QA","schema":{"type":"array","items":"user"}},"customfield_2":{"name":"Reviewer","schema":{"type":"user"}},"customfield_3":{"name":"Story points","schema":{"type":"number"}}}}""")
            .Respond("""{"fields":{"customfield_1":[{"accountId":"a1","displayName":"Aya"},{"accountId":"t1","displayName":"Tarek"}],"customfield_2":null}}""");
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        var f = await c.PeopleFieldsAsync("P-1", CancellationToken.None);
        Assert.Equal(["QA", "Reviewer"], f.Select(x => x.Name));
        Assert.True(f[0].Multi);
        Assert.Equal(["Aya", "Tarek"], f[0].People.Select(p => p.DisplayName));
        Assert.Empty(f[1].People);
        Assert.Contains("fields=customfield_1,customfield_2", h.Requests[1].RequestUri!.Query);
        Assert.Equal("""[{"accountId":"a1"}]""", JsonSerializer.Serialize(PeopleField.Value(true, ["a1"])));
        Assert.Null(PeopleField.Value(false, []));
    }
}

public class TaskPlanSyntaxTests
{
    private static readonly List<TeamMember> Team = [new("s1", "sam.astor"), new("l1", "lena.berg")];

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(4, 3)]
    [InlineData(5, 5)]
    [InlineData(12, 8)]
    [InlineData(20, 13)]
    [InlineData(99, 21)]
    public void RoundDown_ToNearestTierBelow(int n, int expected) => Assert.Equal(expected, TaskPlan.RoundDown(n));

    [Fact]
    public void Parse_TierAndDays()
    {
        var (cmd, error) = QuickIssueParser.Parse("@task @sam @4 @3days \"write the docs\"", Team);
        Assert.Null(error);
        Assert.Equal(3, cmd!.Points);
        Assert.Equal(3, cmd.Days);
        Assert.Equal("sam.astor", cmd.Assignee!.DisplayName);
        Assert.Equal("write the docs", cmd.Text);
    }

    [Theory]
    [InlineData("@1day", 1)]
    [InlineData("@10d", 10)]
    [InlineData("@7Days", 7)]
    public void Parse_DayForms(string token, int days) =>
        Assert.Equal(days, QuickIssueParser.Parse($"@sam {token} \"x\"", Team).Command!.Days);

    [Fact]
    public void Parse_WithoutTierOrDays_LeavesThemEmpty()
    {
        var cmd = QuickIssueParser.Parse("@sam \"x\"", Team).Command!;
        Assert.Null(cmd.Points);
        Assert.Null(cmd.Days);
    }

    [Fact]
    public void Parse_ConflictingTiersOrDays_Error()
    {
        Assert.Contains("one difficulty", QuickIssueParser.Parse("@sam @2 @8 \"x\"", Team).Error);
        Assert.Contains("one due date", QuickIssueParser.Parse("@sam @2days @5days \"x\"", Team).Error);
    }

    [Fact]
    public void Suggest_Number_OffersTierAndDays()
    {
        var s = Handles.Suggest("4", Team);
        Assert.Equal(["3", "4days"], s.Select(x => x.Handle));
        Assert.Contains("rounded down from 4", s[0].Label);
        Assert.Equal(["2days"], Handles.Suggest("2d", Team).Select(x => x.Handle));
    }
}

public class TaskPlanLeadWordTests
{
    private static readonly List<TeamMember> Team = [new("s1", "said.asfour")];

    [Theory]
    [InlineData("@task @said fix the bug in chat timer in @2days @5", "fix the bug in chat timer")]
    [InlineData("@task @said fix the timer within @3days and tier @5", "fix the timer")]
    [InlineData("@task @said @5 @2days fix the timer", "fix the timer")]
    [InlineData("@said fix the timer in @2days for the release", "fix the timer for the release")]
    public void Parse_DropsWordsLeadingIntoTokens(string input, string text) =>
        Assert.Equal(text, QuickIssueParser.Parse(input, Team).Command!.Text);
}

public class TaskPlanLeadWordKeepTests
{
    [Fact]
    public void Parse_KeepsOrdinaryLastWords_WithoutTokens() =>
        Assert.Equal("recalculate the points", QuickIssueParser.Parse("@task recalculate the points", []).Command!.Text);
}

public class TypePrefixTests
{
    private static readonly List<TeamMember> Team = [new("s1", "said.asfour"), new("t1", "tamer.haddad")];

    [Fact]
    public void Parse_TypePrefix_WhenNoPersonMatches() =>
        Assert.Equal("bug", QuickIssueParser.Parse("@said @bu fix ai tutor", Team).Command!.Type);

    [Fact]
    public void Parse_PersonWinsOverTypePrefix() =>
        Assert.Equal("tamer.haddad", QuickIssueParser.Parse("@ta fix ai tutor", Team).Command!.Assignee!.DisplayName);
}
