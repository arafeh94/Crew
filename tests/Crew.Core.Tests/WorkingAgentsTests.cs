using Crew.Core.Ai;

namespace Crew.Core.Tests;

public class WorkingAgentsTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    private static WorkingAgent Agent(string key, int minute, RelayQuestion? asks = null, bool outside = false, string? conversation = null)
    {
        var run = AgentRun.Of(key, "Check the lockdown", T.AddMinutes(minute), "Mona", "opus");
        run.Now("t-" + key, asks);
        return new WorkingAgent(key, run) { Outside = outside, Conversation = conversation ?? key };
    }

    private static readonly RelayQuestion Asks = new("Bash", "Wants to run a command", "pytest -q");

    [Fact]
    public void Those_that_need_an_answer_come_first_then_the_oldest()
    {
        var all = WorkingAgents.Order([Agent("a", 5), Agent("b", 1), Agent("c", 9, Asks)]);
        Assert.Equal(["c", "b", "a"], all.Select(a => a.Key));
        Assert.Equal("2 working \u00B7 1 needs you", WorkingAgents.Summary(all));
        Assert.Equal("2 need you", WorkingAgents.Summary([Agent("a", 1, Asks), Agent("b", 1, Asks)]));
        Assert.Equal("", WorkingAgents.Summary([]));
    }

    [Fact]
    public void What_it_does_is_its_question_then_its_step_then_its_part()
    {
        var a = Agent("a", 0);
        Assert.Equal("Check the lockdown", a.Doing);
        a.Run.Steps.Add("Reading src/app.py");
        Assert.Equal("Read app.py", a.Doing.Replace("src/", ""));
        a.Run.Now(null, Asks);
        Assert.Equal("Wants to run a command", a.Doing);
        Assert.Equal("t-a", a.Run.Task); // kept
    }

    [Fact]
    public void Relays_other_tasks_leave_out_the_conversations_own_and_the_brand_new()
    {
        var rows = RelayTaskRow.Parse("""
            [{"task_id":"own","state":"running","model":"m","created":"2026-12-27T09:00:00.429207900+00:00","parent":null,"prompt":"x"},
             {"task_id":"child","state":"running","model":"m","created":"2026-12-27T09:00:00+00:00","parent":"own","prompt":"x"},
             {"task_id":"new","state":"running","model":"m","created":"2026-12-27T09:59:58+00:00","parent":null,"prompt":"x"},
             {"task_id":"other","state":"running","model":null,"provider":"codex","created":"2026-12-27T09:00:00+00:00","parent":null,"prompt":"\n# Fix the import\nmore"}]
            """);
        var left = Assert.Single(WorkingAgents.NotOwn(rows, new HashSet<string> { "own" }, T));
        Assert.Equal(("other", "codex", "Fix the import"), (left.Id, left.Model, left.Title));
    }

    [Fact]
    public void A_task_says_where_it_works_and_what_it_asks()
    {
        var p = RelayTaskPlace.Parse("""{"cwd":"C:\\code\\web","caller":"claude","pending_question":{"tool":"Bash","input":{"command":"npm test"}}}""");
        Assert.Equal((@"C:\code\web", "claude", "npm test"), (p.Folder, p.By, p.Asks!.On));
        Assert.Null(RelayTaskPlace.Parse("""{"cwd":"C:\\code","pending_question":null}""").Asks);
    }

    [Fact]
    public void Stop_all_says_what_else_it_ends()
    {
        var (question, note) = WorkingAgents.StopAllWords([Agent("a", 0, conversation: "t"), Agent("b", 0, conversation: "t"), Agent("c", 0, outside: true)]);
        Assert.Equal("Stop 3 agents?", question);
        Assert.Equal("The answer they work on stops too. 1 of them isn't from Ask Claude.", note);
    }
}
