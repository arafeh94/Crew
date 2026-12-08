using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>The people fields an issue has (Assignee, QA, Dev, Lead, Reviewer… whatever the site made), read from Jira.</summary>
public class AssignmentFieldsTests
{
    // Jira's create screen for a Task (trimmed from a real site): Reviewer, QA, Dev and Lead are lists of people.
    private const string CreateMeta = """
        {"fields":[
          {"fieldId":"reporter","name":"Reporter","schema":{"type":"user"}},
          {"fieldId":"customfield_10043","name":"Reviewer","schema":{"type":"array","items":"user"}},
          {"fieldId":"customfield_10124","name":"QA","schema":{"type":"array","items":"user"}},
          {"fieldId":"assignee","name":"Assignee","schema":{"type":"user"}},
          {"fieldId":"customfield_10126","name":"Lead","schema":{"type":"user"}},
          {"fieldId":"labels","name":"Labels","schema":{"type":"array","items":"string"}},
          {"fieldId":"summary","name":"Summary","schema":{"type":"string"}}]}
        """;

    [Fact]
    public void People_fields_come_from_the_create_screen_assignee_first_without_the_reporter()
    {
        using var doc = JsonDocument.Parse(CreateMeta);
        Assert.Equal(
            [new("assignee", "Assignee", false), new("customfield_10043", "Reviewer", true), new("customfield_10124", "QA", true), new AssignmentField("customfield_10126", "Lead", false)],
            AssignmentFields.Read(doc.RootElement));
    }

    [Fact]
    public void People_fields_come_from_the_edit_screen_too()
    {
        using var doc = JsonDocument.Parse("""
            {"fields":{"assignee":{"name":"Assignee","schema":{"type":"user"}},
                       "creator":{"name":"Creator","schema":{"type":"user"}},
                       "customfield_10125":{"name":"Dev","schema":{"type":"array","items":"user"}},
                       "priority":{"name":"Priority","schema":{"type":"priority"}}}}
            """);
        Assert.Equal([new("assignee", "Assignee", false), new AssignmentField("customfield_10125", "Dev", true)], AssignmentFields.Read(doc.RootElement));
    }

    [Fact]
    public void A_value_is_one_person_or_a_list_and_is_written_back_the_same_way()
    {
        using var doc = JsonDocument.Parse("""{"one":{"accountId":"a1","displayName":"Aya"},"many":[{"accountId":"b1","displayName":"Bilal"},{"accountId":"c1"}],"none":null}""");
        var r = doc.RootElement;
        Assert.Equal([new JiraUser("a1", "Aya")], AssignmentFields.People(r.GetProperty("one")));
        Assert.Equal([new JiraUser("b1", "Bilal"), new JiraUser("c1", "c1")], AssignmentFields.People(r.GetProperty("many")));
        Assert.Empty(AssignmentFields.People(r.GetProperty("none")));

        AssignmentField qa = new("customfield_10124", "QA", true), lead = new("customfield_10126", "Lead", false);
        Assert.Equal("""[{"accountId":"a1"}]""", JsonSerializer.Serialize(AssignmentFields.Value(qa, "a1")));
        Assert.Equal("""{"accountId":"a1"}""", JsonSerializer.Serialize(AssignmentFields.Value(lead, "a1")));
        Assert.Equal("[]", JsonSerializer.Serialize(AssignmentFields.Value(qa, null)));
        Assert.Null(AssignmentFields.Value(lead, ""));
    }

    [Fact]
    public async Task The_create_screen_is_read_for_the_issue_type_by_name()
    {
        var jira = new FakeJira { RawAnswer = (200, CreateMeta) };
        jira.IssueTypes.AddRange([new IssueTypeInfo("10008", "Task", false), new IssueTypeInfo("10010", "Bug", false)]);
        IJiraClient client = jira;
        var fields = await client.AssignmentFieldsAsync("PROJ", "task", CancellationToken.None);
        Assert.Equal(4, fields.Count);
        Assert.Equal("/rest/api/3/issue/createmeta/PROJ/issuetypes/10008?maxResults=200", Assert.Single(jira.RawCalls).Path);
        Assert.Empty(await client.AssignmentFieldsAsync("PROJ", "Story", CancellationToken.None)); // no such type: nothing to ask
    }

    [Fact]
    public async Task Setting_a_field_puts_one_person_in_it_and_says_why_when_jira_refuses()
    {
        var jira = new FakeJira { RawAnswer = (204, "") };
        IJiraClient client = jira;
        await client.SetAssignmentAsync("PROJ-1", new AssignmentField("customfield_10124", "QA", true), "a1", CancellationToken.None);
        var call = Assert.Single(jira.RawCalls);
        Assert.Equal(("PUT", "/rest/api/3/issue/PROJ-1"), (call.Method, call.Path));
        Assert.Equal("""{"fields":{"customfield_10124":[{"accountId":"a1"}]}}""", call.Body);

        jira.RawAnswer = (400, """{"errorMessages":[],"errors":{"customfield_10124":"Field 'QA' cannot be set."}}""");
        var ex = await Assert.ThrowsAsync<JiraException>(() => client.SetAssignmentAsync("PROJ-1", new AssignmentField("customfield_10124", "QA", true), "a1", CancellationToken.None));
        Assert.Equal("Field 'QA' cannot be set.", ex.Message);
    }

    [Fact]
    public async Task A_new_issue_carries_the_people_chosen_for_each_field()
    {
        var jira = new FakeJira();
        jira.IssueTypes.Add(new IssueTypeInfo("10008", "Task", false));
        AssignmentField qa = new("customfield_10124", "QA", true), lead = new("customfield_10126", "Lead", false);
        var d = new IssueDraft("PROJ", "Task", new TeamMember("s1", "Sam"), "Hide deleted users", "desc", "note", null,
            Roles: [(qa, "q1"), (lead, "l1"), (new AssignmentField("customfield_10125", "Dev", true), "")]);
        await new QuickIssueService(jira, new FakeRelay()).CreateAsync(d, CancellationToken.None);
        var sent = Assert.Single(jira.Created);
        Assert.Equal("s1", sent.AssigneeAccountId);
        Assert.Equal(["customfield_10124", "customfield_10126"], sent.Fields!.Keys.Order());
        Assert.Equal("""{"customfield_10124":[{"accountId":"q1"}],"customfield_10126":{"accountId":"l1"}}""", JsonSerializer.Serialize(sent.Fields.OrderBy(f => f.Key).ToDictionary()));
    }

    [Fact]
    public void Jeff_is_told_which_field_it_fills_the_assignee_included()
    {
        var aya = new TeamMember("a", "Aya");
        var cs = new[] { new AutoAssign.Candidate(aya, []) };
        var keys = AutoAssign.Keys(cs);
        using var qa = JsonDocument.Parse(AutoAssign.Prompt(new AutoAssign.Issue(null, "Hide deleted users", "", "Task", Role: "QA"), "An app.", [], cs, keys));
        Assert.Contains("QA", qa.RootElement.GetProperty("input").GetProperty("role").GetString());
        using var owner = JsonDocument.Parse(AutoAssign.Prompt(new AutoAssign.Issue(null, "Hide deleted users", "", "Task"), "An app.", [], cs, keys));
        Assert.Contains("Assignee", owner.RootElement.GetProperty("input").GetProperty("role").GetString());
        Assert.Equal("Assignee", owner.RootElement.GetProperty("input").GetProperty("position").GetString());
    }
}
