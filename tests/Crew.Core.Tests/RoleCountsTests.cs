using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class RoleCountsTests
{
    private static JiraIssue Issue(string key, string? assignee = null, string? lead = null, string category = "indeterminate", bool leadRead = true) =>
        new(key, "s", "In Progress", assignee is null ? null : new JiraUser(assignee, assignee), null, DateTimeOffset.UtcNow, null, 0, 0,
            StatusCategory: category,
            Roles: leadRead ? new Dictionary<string, IReadOnlyList<string>> { ["customfield_1"] = lead is null ? [] : [lead] } : null);

    [Fact]
    public void Counts_open_issues_per_person_in_the_role_leaving_out_the_issue_being_edited()
    {
        var issues = new[]
        {
            Issue("A-1", assignee: "sam", lead: "ana"),
            Issue("A-2", assignee: "sam", lead: "ana"),
            Issue("A-3", lead: "bo"),
            Issue("A-4", lead: "ana", category: "done"), // done: not a load
            Issue("A-5", lead: "bo", leadRead: false),    // read without the field: counts for nobody
            Issue("A-6", assignee: "sam", lead: "ana"),   // the issue being edited
        };

        var leads = RoleCounts.Of(issues, "customfield_1", exceptKey: "a-6");
        Assert.Equal(2, leads["ana"]);
        Assert.Equal(1, leads["bo"]);
        Assert.False(leads.ContainsKey("sam"));

        Assert.Equal(2, RoleCounts.Of(issues, AssignmentFields.Assignee, "A-6")["sam"]);
        Assert.False(RoleCounts.Knows(issues[4], "customfield_1"));
        Assert.True(RoleCounts.Knows(issues[4], AssignmentFields.Assignee));
    }

    [Fact]
    public void A_role_change_made_in_Crew_follows_on_the_kept_copy()
    {
        var moved = RoleCounts.With(Issue("A-1", lead: "ana"), "customfield_1", "bo");
        Assert.Equal(1, RoleCounts.Of([moved], "customfield_1")["bo"]);
        Assert.Empty(RoleCounts.Of([RoleCounts.With(moved, "customfield_1", null)], "customfield_1"));
        Assert.Equal("cy", RoleCounts.With(moved, AssignmentFields.Assignee, "cy").Assignee?.AccountId);
    }

    [Fact]
    public async Task Searches_read_the_people_fields_the_client_knows()
    {
        const string issue = """
            {"key":"A-1","fields":{"summary":"s","status":{"name":"In Progress","statusCategory":{"key":"indeterminate"}},
             "updated":"2026-12-01T10:00:00.000+0000","customfield_1":{"accountId":"ana","displayName":"Ana"},
             "customfield_2":[{"accountId":"bo","displayName":"Bo"},{"accountId":"cy","displayName":"Cy"}],"customfield_3":null}}
            """;
        var h = new FakeHttpHandler().Respond($$"""{"issues":[{{issue}}],"isLast":true}""");
        IJiraClient c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        c.KnowPeopleFields(["customfield_1", "customfield_2", "customfield_3", "assignee", "bad field&x=1"]);

        var found = Assert.Single(await c.SearchAsync("project = A", CancellationToken.None));

        var url = Uri.UnescapeDataString(h.Requests[0].RequestUri!.Query);
        Assert.Contains("parent,duedate,customfield_1,customfield_2,customfield_3&", url);
        Assert.DoesNotContain("bad field", url);
        Assert.Equal(["ana"], found.Roles!["customfield_1"]);
        Assert.Equal(["bo", "cy"], found.Roles["customfield_2"]);
        Assert.Empty(found.Roles["customfield_3"]);
    }
}
