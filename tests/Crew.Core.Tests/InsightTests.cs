using System.Net;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public class InsightTests
{
    private static readonly List<TeamMember> Team = [new("a1", "Sara"), new("a2", "Fred")];
    private static CrewSettings Settings() => new() { Team = Team };

    private static IssueContext Ctx(JiraUser? assignee = null) => new(
        new IssueDetail("PROJ-836", "Report sync", "In Progress", "indeterminate", "Task", assignee ?? new JiraUser("a1", "Sara J"), new JiraUser("a2", "Fred"),
            "High", T0.AddDays(-40), T0.AddDays(-28), T0.AddDays(-28), "Sync copies when the report changes.",
            [new IssueComment(new JiraUser("a2", "Fred"), T0.AddDays(-30), "Any news on this?")], 1),
        [new ChangeHistory("h1", new JiraUser("a1", "Sara J"), T0.AddDays(-28), [new ChangeItem("status", "1", "To Do", "3", "In Progress"), new ChangeItem("summary", null, "a", null, "b")])],
        [new Transition("31", "Done", "Done", "done"), new Transition("21", "Review", "In Review", "indeterminate")]);

    private static IssueContext Merged(string into, string status = "In Progress") =>
        Ctx() with
        {
            Issue = Ctx().Issue with { Status = status },
            Git = new Crew.Core.Git.GitFacts("PROJ-836", [new Crew.Core.Git.GitBranch("web", "PROJ-836-sync", T0, [into])], [], []),
        };

    private static readonly IssueInsight NoActions = new("s", "ok", [], "m", null);

    [Fact]
    public void ReviewRule_MergedIntoDev_SuggestsInReviewFirst()
    {
        var ask = new SuggestedAction(SupportedActions.Comment, "Ask", "r", "hi", null, null);
        var r = InsightService.WithReviewRule(NoActions with { Actions = [ask] }, Merged("dev"));
        Assert.Equal(["Move to In Review", "Ask"], r.Actions.Select(a => a.Label).ToArray());
        Assert.Equal("21", r.Actions[0].Transition?.Id);
    }

    [Fact]
    public void ReviewRule_MovesTheAisOwnReviewPickUp_WithoutADuplicate()
    {
        var ask = new SuggestedAction(SupportedActions.Comment, "Ask", "r", "hi", null, null);
        var review = new SuggestedAction(SupportedActions.Transition, "Ready for review", "r", null, new Transition("21", "Review", "In Review", "indeterminate"), null);
        var r = InsightService.WithReviewRule(NoActions with { Actions = [ask, review] }, Merged("dev"));
        Assert.Equal(["Ready for review", "Ask"], r.Actions.Select(a => a.Label).ToArray());
    }

    [Fact]
    public void ReviewRule_LeavesIt_WhenNotMergedIntoDev_OrAlreadyInReview()
    {
        Assert.Empty(InsightService.WithReviewRule(NoActions, Merged("uat")).Actions);
        Assert.Empty(InsightService.WithReviewRule(NoActions, Merged("dev", "In Review")).Actions);
        Assert.Empty(InsightService.WithReviewRule(NoActions, Merged("dev", "QA")).Actions);
        Assert.Empty(InsightService.WithReviewRule(NoActions, Ctx()).Actions);
    }

    private static AskResult Answer(string json) => new(null, JsonDocument.Parse(json).RootElement.Clone(), "opencode", "beam-free", null, 1);

    [Fact]
    public async Task Analyze_KeepsOnlySupportedAndValidActions()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Answer("""
            {"summary":"Sync work stalled for 28 days.","health":"critical","actions":[
              {"type":"comment","label":"Ask Sara","reason":"No reply","comment":"@Sara what is blocking this?","transition":null,"assignee":null},
              {"type":"transition","label":"","reason":"done?","comment":null,"transition":"done","assignee":null},
              {"type":"transition","label":"x","reason":"x","comment":null,"transition":"Archived","assignee":null},
              {"type":"assign","label":"x","reason":"x","comment":null,"transition":null,"assignee":"Sara"},
              {"type":"delete","label":"x","reason":"x","comment":null,"transition":null,"assignee":null},
              {"type":"assign","label":"Give to Fred","reason":"free","comment":null,"transition":null,"assignee":"fred"}]}
            """));
        var r = await new InsightService(new FakeJira(), relay).AnalyzeAsync(Ctx(), Settings(), T0, CancellationToken.None);
        Assert.Equal(("Sync work stalled for 28 days.", "critical", "opencode/beam-free"), (r.Summary, r.Health, r.DraftedBy));
        // invalid transition, assigning the current assignee, and unknown type are dropped; max 3
        Assert.Equal(new[] { "comment", "transition", "assign" }, r.Actions.Select(a => a.Type));
        Assert.Equal("@Sara what is blocking this?", r.Actions[0].Comment);
        Assert.Equal(("31", "Move to Done"), (r.Actions[1].Transition!.Id, r.Actions[1].Label));
        Assert.Equal("a2", r.Actions[2].Assignee!.AccountId);
        var req = Assert.Single(relay.Requests);
        Assert.Equal("readonly", req.Mode);
    }

    [Fact]
    public async Task Explain_ReturnsSections_FromFacts()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Answer("""
            {"about":"Sync report copies.","state":"Sara has it, stalled.","history":"Started 28 days ago.","openQuestions":["- Which copies?"],"nextSteps":["Ask Sara for status"]}
            """));
        var x = await new InsightService(new FakeJira(), relay).ExplainAsync(Ctx(), Settings(), T0, CancellationToken.None);
        Assert.Equal(("Sync report copies.", "Which copies?", "Ask Sara for status"), (x.About, x.OpenQuestions[0], x.NextSteps[0]));
        var p = Assert.Single(relay.Requests).Prompt;
        Assert.Contains("openQuestions", p);
        Assert.Contains("ISSUE PROJ-836", p);
        Assert.Contains("Fred: Any news on this?", p);
    }

    [Fact]
    public async Task NullItemsInTheAnswer_AreSkipped()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Answer("""
            {"summary":"Stalled.","health":"critical","actions":[null,{"type":"unassign","label":"","reason":"x","comment":null,"transition":null,"assignee":null}]}
            """));
        relay.Results.Enqueue(Answer("""
            {"about":"Sync.","state":"Stalled.","history":"Old.","openQuestions":[null,"Which copies?"],"nextSteps":null,"signals":[null]}
            """));
        var svc = new InsightService(new FakeJira(), relay);
        var r = await svc.AnalyzeAsync(Ctx(), Settings(), T0, CancellationToken.None);
        Assert.Equal("unassign", Assert.Single(r.Actions).Type);
        var x = await svc.ExplainAsync(Ctx(), Settings(), T0, CancellationToken.None);
        Assert.Equal(["Which copies?"], x.OpenQuestions);
        Assert.Empty(x.NextSteps);
        Assert.Empty(x.Signals!);
    }

    [Fact]
    public void Highlights_TwoLevels()
    {
        var runs = Crew.Core.Ai.Highlights.Parse("Owner is **Amy**; !!asked three times!! to stop.");
        Assert.Equal(new[] { "Owner is ", "Amy", "; ", "asked three times", " to stop." }, runs.Select(r => r.Text));
        Assert.Equal(Crew.Core.Ai.Highlights.Level.Important, runs[1].Level);
        Assert.Equal(Crew.Core.Ai.Highlights.Level.Urgent, runs[3].Level);
        Assert.Equal("a b", Crew.Core.Ai.Highlights.Strip("**a** !!b!!"));
    }

    [Fact]
    public void LeadComments_AreMarked()
    {
        var lead = new Crew.Core.Jira.JiraUser("me1", "Mohamad");
        Assert.Equal("Mohamad (THE LEAD)", Crew.Core.Ai.BriefPrompt.Who(lead, "me1"));
        Assert.Equal("Mohamad", Crew.Core.Ai.BriefPrompt.Who(lead, "other"));
        Assert.Equal("someone", Crew.Core.Ai.BriefPrompt.Who(null, "me1"));
    }

    [Fact]
    public void Highlights_Nested_NoMarkersLeft()
    {
        var runs = Crew.Core.Ai.Highlights.Parse("or **!!it is stalled!!**.");
        Assert.Equal(new[] { "or ", "it is stalled", "." }, runs.Select(r => r.Text));
        Assert.Equal(Crew.Core.Ai.Highlights.Level.Urgent, runs[1].Level);
    }

    [Fact]
    public void Short_CutsAtSentence()
    {
        var longText = string.Join(" ", Enumerable.Repeat("This sentence is about twelve words long and keeps going on.", 8));
        var s = InsightService.Short(longText);
        Assert.True(s.Length <= InsightService.SummaryMax);
        Assert.EndsWith(".", s);
        Assert.Equal("Short one.", InsightService.Short("Short one."));
    }

    [Fact]
    public async Task Analyze_AiDown_Unavailable_NoActions()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult(null, null, null, null, "quota", 1));
        var r = await new InsightService(new FakeJira(), relay).AnalyzeAsync(Ctx(), Settings(), T0, CancellationToken.None);
        Assert.Equal("AI unavailable: quota", r.Unavailable);
        Assert.Empty(r.Actions);
    }

    [Fact]
    public void Prompt_HasFactsHistoryCommentsTransitionsAndTeam()
    {
        var p = InsightService.Prompt(Ctx(), Settings(), T0);
        Assert.Contains("ISSUE PROJ-836 (Task): Report sync", p);
        Assert.Contains("Sync copies when the report changes.", p);
        Assert.Contains("status To Do → In Progress", p);
        Assert.DoesNotContain("summary a → b", p); // only status/assignee/priority/resolution
        Assert.Contains("Fred: Any news on this?", p);
        Assert.Contains("- Review → In Review", p);
        Assert.Contains("- Fred", p);
        Assert.Contains("ONLY from these types", p);
    }

    [Fact]
    public async Task Load_FetchesIssueHistoryAndTransitions()
    {
        var jira = new FakeJira();
        jira.Details["PROJ-836"] = Ctx().Issue;
        jira.AvailableTransitions.AddRange(Ctx().Transitions);
        var ctx = await new InsightService(jira, new FakeRelay()).LoadAsync("proj-836", CancellationToken.None);
        Assert.Equal("PROJ-836", ctx.Issue.Key);
        Assert.Equal(2, ctx.Transitions.Count);
    }

    [Fact]
    public async Task JiraClient_GetIssue_ParsesCommentsAndAdfDescription()
    {
        var h = new FakeHttpHandler().Respond("""
            {"key":"PROJ-1","fields":{"summary":"S","status":{"name":"In Progress","statusCategory":{"key":"indeterminate"}},
             "issuetype":{"name":"Bug"},"assignee":{"accountId":"a1","displayName":"Sara"},"priority":{"name":"High"},
             "created":"2026-11-01T10:00:00.000+0000","updated":"2026-11-02T10:00:00.000+0000",
             "description":{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Steps:"}]},
               {"type":"bulletList","content":[{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"open page"}]}]}]}]},
             "comment":{"total":1,"comments":[{"author":{"accountId":"a2","displayName":"Fred"},"created":"2026-11-03T10:00:00.000+0000",
               "body":{"type":"doc","content":[{"type":"paragraph","content":[{"type":"mention","attrs":{"id":"a1","text":"@Sara"}},{"type":"text","text":" update?"}]}]}}]}}}
            """);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        var d = await c.GetIssueAsync("PROJ-1", CancellationToken.None);
        Assert.Equal(("Bug", "In Progress", "indeterminate", "High"), (d.Type, d.Status, d.StatusCategory, d.Priority));
        Assert.Equal("Steps:\n\n- open page", d.Description); // Markup: blocks keep Jira's structure
        Assert.Equal("@Sara update?", Assert.Single(d.Comments).Text);
        Assert.Equal("Fred", d.Comments[0].Author!.DisplayName);
    }

    [Fact]
    public async Task JiraClient_Transitions_ListAndPost()
    {
        var h = new FakeHttpHandler()
            .Respond("""{"transitions":[{"id":"31","name":"Done","isGlobal":true,"to":{"name":"Done","statusCategory":{"key":"done"}}}]}""")
            .Respond("", HttpStatusCode.NoContent);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        var t = Assert.Single(await c.TransitionsAsync("PROJ-1", CancellationToken.None));
        Assert.Equal(("31", "Done", "Done", "done", true), (t.Id, t.Name, t.ToStatus, t.ToCategory, t.IsGlobal));
        await c.TransitionAsync("PROJ-1", "31", CancellationToken.None);
        Assert.Equal("31", JsonDocument.Parse(h.Bodies[1]!).RootElement.GetProperty("transition").GetProperty("id").GetString());
    }
}
