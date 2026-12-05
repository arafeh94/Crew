using System.Net;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class QuickIssueTests
{
    private static readonly List<TeamMember> Team =
    [
        new("s1", "sam.astor"),
        new("m1", "mark.hughes"),
        new("m2", "mike.young"),
        new("l1", "Lena Hart"),
        new("x1", "Mark Ali"),
    ];

    private static CrewSettings Settings() => new() { Team = Team };

    [Fact]
    public void Handles_UseFirstNameWhenUnique_FullOtherwise()
    {
        var h = Handles.For(Team);
        Assert.Equal("s1", h["sam"].AccountId);
        Assert.Equal("l1", h["lena"].AccountId);
        Assert.Equal("m2", h["mike"].AccountId);
        Assert.Equal("m1", h["markhughes"].AccountId); // two "mark"s
        Assert.Equal("x1", h["markali"].AccountId);
    }

    [Fact]
    public void Suggest_TypesFirst_ThenPeople_FilteredByPrefix()
    {
        var all = Handles.Suggest("", Team);
        Assert.Equal(new[] { "bug", "task" }, all.Take(2).Select(s => s.Handle));
        Assert.Equal(2 + Team.Count, all.Count);
        Assert.Equal(new[] { "sam" }, Handles.Suggest("sa", Team).Select(s => s.Handle));
        Assert.Equal(new[] { "bug" }, Handles.Suggest("b", Team).Select(s => s.Handle));
        Assert.Contains(Handles.Suggest("hart", Team), s => s.Handle == "lena"); // matches inside the name
    }

    [Fact]
    public void Parse_TheExampleFromTheLead()
    {
        var (cmd, error) = QuickIssueParser.Parse("add @bug to @sam \"login fails on Safari after the update\"", Team);
        Assert.Null(error);
        Assert.Equal(("bug", "s1", "login fails on Safari after the update"), (cmd!.Type, cmd.Assignee!.AccountId, cmd.Text));
    }

    [Fact]
    public void Parse_WithoutQuotes_UsesRemainingWords_DefaultTask_NoAssignee()
    {
        var (cmd, _) = QuickIssueParser.Parse("create export to PDF for reports", Team);
        Assert.Equal(("task", (TeamMember?)null, "export to PDF for reports"), (cmd!.Type, cmd.Assignee, cmd.Text));
        var (c2, _) = QuickIssueParser.Parse("@task @lena, write the onboarding copy", Team);
        Assert.Equal(("task", "l1", "write the onboarding copy"), (c2!.Type, c2.Assignee!.AccountId, c2.Text));
    }

    [Fact]
    public void Parse_Errors()
    {
        Assert.Contains("No one called @zed", QuickIssueParser.Parse("@bug @zed \"x\"", Team).Error);
        Assert.Contains("matches", QuickIssueParser.Parse("@bug @mar\"x\"", Team).Error);
        Assert.Contains("one person", QuickIssueParser.Parse("@bug @sam @lena \"x\"", Team).Error);
        Assert.Contains("one type", QuickIssueParser.Parse("@bug @task \"x\"", Team).Error);
        Assert.Contains("description", QuickIssueParser.Parse("@bug @sam", Team).Error);
    }

    [Fact]
    public void Parse_FullHandleAndSmartQuotes()
    {
        var (cmd, _) = QuickIssueParser.Parse("@bug @markhughes “crash on save”", Team);
        Assert.Equal(("m1", "crash on save"), (cmd!.Assignee!.AccountId, cmd.Text));
    }

    [Fact]
    public async Task Draft_UsesAi_ReadonlyWithSchema()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult(null, JsonDocument.Parse("""{"summary":"Fix Safari login","description":"Users can't log in on Safari.\n\nActual: spinner forever.","points":3,"days":2}""").RootElement.Clone(), "opencode", "beam-free", null, 1));
        var svc = new QuickIssueService(new FakeJira(), relay);
        var (d, error) = await svc.DraftAsync("@bug @sam \"login fails on safari\"", Settings(), CancellationToken.None);
        Assert.Null(error);
        Assert.Equal(("PROJ", "bug", "s1", "Fix Safari login", "opencode/beam-free"), (d!.ProjectKey, d.Type, d.Assignee!.AccountId, d.Summary, d.DraftedBy));
        Assert.Equal(3, d.Points); // the AI's tier, as the note gave none
        Assert.Equal(QuickIssueService.CalendarDays(DateOnly.FromDateTime(DateTime.Today), 2), d.Days);
        var req = Assert.Single(relay.Requests);
        Assert.Equal("readonly", req.Mode);
        Assert.NotNull(req.Schema);
        Assert.Contains("login fails on safari", req.Prompt);
        Assert.Contains("Never invent", req.Prompt);
    }

    [Fact]
    public async Task Draft_NoteTierAndDaysWinOverTheAi()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult(null, JsonDocument.Parse("""{"summary":"Fix Safari login","description":"d","points":8,"days":5}""").RootElement.Clone(), "opencode", "beam-free", null, 1));
        var (d, _) = await new QuickIssueService(new FakeJira(), relay).DraftAsync("@bug @sam @2 @3days \"login fails on safari\"", Settings(), CancellationToken.None);
        Assert.Equal((2, 3), (d!.Points, d.Days));
        Assert.Contains("agents", relay.Requests[0].Prompt);
    }

    [Fact]
    public void Titles_stay_short_and_cut_at_a_word()
    {
        Assert.Equal("Fix Safari login", QuickIssueService.Clip("Fix Safari login."));
        Assert.Equal("Login fails on", QuickIssueService.Clip("Login fails on Safari after update"));
        Assert.True(QuickIssueService.Clip("Supercalifragilisticexpialidocious").Length <= QuickIssueService.SummaryMax);
    }

    [Fact]
    public void Working_days_skip_the_weekend()
    {
        var friday = new DateOnly(2026, 12, 4);
        Assert.Equal(3, QuickIssueService.CalendarDays(friday, 1)); // Monday
        Assert.Equal(1, QuickIssueService.CalendarDays(friday.AddDays(-1), 1)); // Thursday → Friday
        Assert.Equal(7, QuickIssueService.CalendarDays(friday, 5));
    }

    [Fact]
    public async Task Draft_AiDown_FallsBackToTheNote()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult(null, null, null, null, "Relay is not running", 1));
        var (d, _) = await new QuickIssueService(new FakeJira(), relay).DraftAsync("@bug @sam \"checkout button does nothing. Happens on mobile only\"", Settings(), CancellationToken.None);
        Assert.Equal("Checkout button does", d!.Summary); // the first sentence, cut at a word to 20 characters
        Assert.Equal("checkout button does nothing. Happens on mobile only", d.Description);
        Assert.Null(d.DraftedBy);
    }

    [Fact]
    public async Task Create_ResolvesTypeId_AndSendsAssignee()
    {
        var jira = new FakeJira();
        jira.IssueTypes.AddRange([new IssueTypeInfo("10001", "Task", false), new IssueTypeInfo("10004", "Bug", false), new IssueTypeInfo("10005", "Sub-task", true)]);
        var d = new IssueDraft("PROJ", "bug", Team[0], "Login fails", "desc", "note", null);
        var created = await new QuickIssueService(jira, new FakeRelay()).CreateAsync(d, CancellationToken.None);
        Assert.Equal("PROJ-2000", created.Key);
        var sent = Assert.Single(jira.Created);
        Assert.Equal(("PROJ", "10004", "Login fails", "s1"), (sent.ProjectKey, sent.IssueTypeId, sent.Summary, sent.AssigneeAccountId));
    }

    [Fact]
    public async Task Create_WithImages_UploadsAndShowsThemInDescription()
    {
        var jira = new FakeJira();
        jira.IssueTypes.Add(new IssueTypeInfo("10001", "Task", false));
        var d = new IssueDraft("PROJ", "task", null, "Edit details", "Users should edit details.", "note", null);
        var created = await new QuickIssueService(jira, new FakeRelay()).CreateAsync(d, CancellationToken.None, null,
            [new UploadFile("shot.png", [1, 2, 3], "image/png")]);
        var up = Assert.Single(jira.Uploaded);
        Assert.Equal(created.Key, up.Key);
        var (key, body) = Assert.Single(jira.WikiDescriptions);
        Assert.Equal(created.Key, key);
        Assert.StartsWith("Users should edit details.", body);
        Assert.Contains("!" + up.File.FileName + "|thumbnail!", body);
    }

    [Fact]
    public async Task Create_UnknownType_ListsWhatExists()
    {
        var jira = new FakeJira();
        jira.IssueTypes.Add(new IssueTypeInfo("1", "Story", false));
        var d = new IssueDraft("PROJ", "bug", null, "x", "y", "y", null);
        var ex = await Assert.ThrowsAsync<JiraException>(() => new QuickIssueService(jira, new FakeRelay()).CreateAsync(d, CancellationToken.None));
        Assert.Contains("no \"bug\" issue type. It has: Story", ex.Message);
    }

    [Fact]
    public async Task JiraClient_CreateIssue_PostsAdfAndParsesKey()
    {
        var h = new FakeHttpHandler().Respond("""{"id":"1","key":"PROJ-77","self":"x"}""", HttpStatusCode.Created);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        var created = await c.CreateIssueAsync(new NewIssue("PROJ", "10004", "Login fails", "Line one\nline two\n\nPara two", "s1"), CancellationToken.None);
        Assert.Equal(("PROJ-77", "https://x.atlassian.net/browse/PROJ-77"), (created.Key, created.Url));
        var req = h.Requests[0];
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.EndsWith("/rest/api/3/issue", req.RequestUri!.AbsolutePath);
        var body = JsonDocument.Parse(h.Bodies[0]!).RootElement.GetProperty("fields");
        Assert.Equal("10004", body.GetProperty("issuetype").GetProperty("id").GetString());
        Assert.Equal("s1", body.GetProperty("assignee").GetProperty("accountId").GetString());
        var doc = body.GetProperty("description");
        Assert.Equal("doc", doc.GetProperty("type").GetString());
        Assert.Equal(2, doc.GetProperty("content").GetArrayLength());
        Assert.Equal("hardBreak", doc.GetProperty("content")[0].GetProperty("content")[1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task Create_SendsTheParent()
    {
        var jira = new FakeJira();
        jira.IssueTypes.Add(new IssueTypeInfo("10001", "Task", false));
        var d = new IssueDraft("PROJ", "task", null, "Date column", "desc", "note", null, Parent: "PROJ-12");
        await new QuickIssueService(jira, new FakeRelay()).CreateAsync(d, CancellationToken.None);
        Assert.Equal("PROJ-12", Assert.Single(jira.Created).ParentKey);
    }

    [Fact]
    public async Task JiraClient_CreateIssue_SendsParentOnlyWhenSet()
    {
        var h = new FakeHttpHandler()
            .Respond("""{"id":"1","key":"PROJ-80","self":"x"}""", HttpStatusCode.Created)
            .Respond("""{"id":"2","key":"PROJ-81","self":"x"}""", HttpStatusCode.Created);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        await c.CreateIssueAsync(new NewIssue("PROJ", "10001", "Child", "", null, ParentKey: "PROJ-12"), CancellationToken.None);
        await c.CreateIssueAsync(new NewIssue("PROJ", "10001", "Alone", "", null), CancellationToken.None);
        var first = JsonDocument.Parse(h.Bodies[0]!).RootElement.GetProperty("fields");
        Assert.Equal("PROJ-12", first.GetProperty("parent").GetProperty("key").GetString());
        Assert.False(JsonDocument.Parse(h.Bodies[1]!).RootElement.GetProperty("fields").TryGetProperty("parent", out _));
    }

    [Fact]
    public async Task JiraClient_CreateIssue_KeepsCodeBlocksAndSendsLabels()
    {
        var h = new FakeHttpHandler().Respond("""{"id":"1","key":"PROJ-78","self":"x"}""", HttpStatusCode.Created);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        await c.CreateIssueAsync(new NewIssue("PROJ", "1", "Upload fails", "What failed:\n\n```json\n{\n  \"a\": 1\n}\n```", null, ["connect"]), CancellationToken.None);
        var fields = JsonDocument.Parse(h.Bodies[0]!).RootElement.GetProperty("fields");
        Assert.Equal("connect", Assert.Single(fields.GetProperty("labels").EnumerateArray()).GetString());
        var code = fields.GetProperty("description").GetProperty("content")[1];
        Assert.Equal("codeBlock", code.GetProperty("type").GetString());
        Assert.Equal("json", code.GetProperty("attrs").GetProperty("language").GetString());
        Assert.Equal("{\n  \"a\": 1\n}", code.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task JiraClient_CreateIssue_WithoutLabels_SendsNone()
    {
        var h = new FakeHttpHandler().Respond("""{"id":"1","key":"PROJ-79","self":"x"}""", HttpStatusCode.Created);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        await c.CreateIssueAsync(new NewIssue("PROJ", "1", "s", "d", null), CancellationToken.None);
        Assert.False(JsonDocument.Parse(h.Bodies[0]!).RootElement.GetProperty("fields").TryGetProperty("labels", out _));
    }

    [Fact]
    public async Task Create_PassesTheDraftsLabels()
    {
        var jira = new FakeJira();
        jira.IssueTypes.Add(new IssueTypeInfo("10002", "Bug", false));
        var d = new IssueDraft("PROJ", "bug", null, "Upload fails", "d", "d", null, Labels: ["connect"]);
        await new QuickIssueService(jira, new FakeRelay()).CreateAsync(d, CancellationToken.None);
        var created = Assert.Single(jira.Created);
        Assert.Equal("10002", created.IssueTypeId);
        Assert.Equal(["connect"], created.Labels!);
    }

    [Fact]
    public async Task Create_WithoutALabelsField_CreatesWithoutLabels()
    {
        var jira = new FakeJira { CreateFails = i => i.Labels is null ? null : new JiraException(400, "Jira refused the request: labels: Field 'labels' cannot be set.") };
        jira.IssueTypes.Add(new IssueTypeInfo("10002", "Bug", false));
        var d = new IssueDraft("PROJ", "bug", null, "Upload fails", "d", "d", null, Labels: ["connect"]);
        var created = await new QuickIssueService(jira, new FakeRelay()).CreateAsync(d, CancellationToken.None);
        Assert.Null(Assert.Single(jira.Created).Labels);
        Assert.Equal("PROJ-2000", created.Key);
    }

    [Fact]
    public async Task Create_OtherErrors_AreNotRetried()
    {
        var jira = new FakeJira { CreateFails = _ => new JiraException(400, "Jira refused the request: summary: too long") };
        jira.IssueTypes.Add(new IssueTypeInfo("10002", "Bug", false));
        var d = new IssueDraft("PROJ", "bug", null, "Upload fails", "d", "d", null, Labels: ["connect"]);
        await Assert.ThrowsAsync<JiraException>(() => new QuickIssueService(jira, new FakeRelay()).CreateAsync(d, CancellationToken.None));
        Assert.Empty(jira.Created);
    }

    [Fact]
    public async Task ProjectNames_ReadsEachNameOnceInSettingsOrder()
    {
        var jira = new FakeJira { RawAnswer = (200, """{"key":"X","name":"Connect"}""") };
        var names = new ProjectNames(() => jira);
        var first = await names.ForAsync(["PROJ", "CONN"], CancellationToken.None);
        Assert.Equal([new JiraProject("PROJ", "Connect"), new JiraProject("CONN", "Connect")], first);
        Assert.Equal(["/rest/api/3/project/PROJ", "/rest/api/3/project/CONN"], jira.RawCalls.Select(c => c.Path).ToList());
        await names.ForAsync(["CONN", "PROJ"], CancellationToken.None);
        Assert.Equal(2, jira.RawCalls.Count);
    }

    [Fact]
    public async Task ProjectNames_AFailedLookupGivesTheKeyAndIsTriedAgain()
    {
        var jira = new FakeJira { RawAnswer = (404, """{"errorMessages":["No project"]}""") };
        var names = new ProjectNames(() => jira);
        Assert.Equal([new JiraProject("PROJ", "PROJ")], await names.ForAsync(["PROJ"], CancellationToken.None));
        jira.RawAnswer = (200, "not json");
        Assert.Equal("PROJ", (await names.ForAsync(["PROJ"], CancellationToken.None))[0].Name);
        jira.RawAnswer = (200, """{"name":"Project"}""");
        Assert.Equal("Project", (await names.ForAsync(["PROJ"], CancellationToken.None))[0].Name);
        Assert.Equal(3, jira.RawCalls.Count);
    }

    [Fact]
    public async Task JiraClient_400_ShowsJiraFieldErrors()
    {
        var h = new FakeHttpHandler().Respond("""{"errorMessages":[],"errors":{"assignee":"User cannot be assigned issues."}}""", HttpStatusCode.BadRequest);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        var ex = await Assert.ThrowsAsync<JiraException>(() => c.CreateIssueAsync(new NewIssue("I", "1", "s", "d", "a"), CancellationToken.None));
        Assert.Equal("Jira refused the request: assignee: User cannot be assigned issues.", ex.Message);
    }

    [Fact]
    public void Adf_TextLength_CountsNestedText()
    {
        var adf = JsonDocument.Parse("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Hello "},{"type":"text","text":"world"}]}]}""").RootElement;
        Assert.Equal(10, Adf.TextLength(adf));
        Assert.Equal(0, Adf.TextLength(JsonDocument.Parse("null").RootElement));
    }
}
