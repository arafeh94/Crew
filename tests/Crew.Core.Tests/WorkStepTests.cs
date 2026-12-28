using Crew.Core.Ai;
using Crew.Core.Git;

namespace Crew.Core.Tests;

public class WorkStepTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData("Check the Dockerfile\u001fRunning git log -1 -- Dockerfile", "Check the Dockerfile", "git log -1 -- Dockerfile", WorkStepKind.Run)]
    [InlineData("Find callers\u001fRunning cd \"C:/a b\" && git grep -n foo", "Find callers", "git grep -n foo", WorkStepKind.Search)]
    [InlineData("Running cargo test\nmore", "Run cargo test \u2026", "cargo test\nmore", WorkStepKind.Run)]
    [InlineData("Reading \u2026/src/app.rs", "Read \u2026/src/app.rs", null, WorkStepKind.Read)]
    [InlineData("Searching for foo", "Search for foo", null, WorkStepKind.Search)]
    [InlineData("Searching the web for foo", "Search the web for foo", null, WorkStepKind.Web)]
    [InlineData("Using crew: jira get issue", "Use crew: jira get issue", null, WorkStepKind.Tool)]
    public void A_step_in_plain_words(string told, string title, string? command, WorkStepKind kind)
    {
        var step = new WorkStep(told, T0);
        Assert.Equal((title, command, kind), (step.Title, step.Command, step.Kind));
    }

    [Theory]
    [InlineData("Running \"C:\\\\WINDOWS\\\\System32\\\\WindowsPowerShell\\\\v1.0\\\\powershell.exe\" -Command 'npm test'", "Run npm test")]
    [InlineData("Running bash -lc \"git status\"", "Run git status")]
    [InlineData("Running python bash.py -c x", "Run python bash.py -c x")]
    [InlineData("Running \"C:\\Program Files\\Git\\bin\\bash.exe\" -lc 'git status'", "Run git status")]
    [InlineData("Running /usr/bin/bash -c 'git status'", "Run git status")]
    [InlineData("Running docker exec web bash -c \"rm -rf /data\"", "Run docker exec web bash -c \"rm -rf /data\"")]
    [InlineData("Running wsl bash -lc 'ls'", "Run wsl bash -lc 'ls'")]
    [InlineData("Using relay: assign", "Give the agents their parts")]
    public void A_step_names_the_command_not_the_shell_around_it(string told, string title) => Assert.Equal(title, new WorkStep(told, T0).Title);

    [Fact]
    public void An_answer_keeps_its_steps_and_their_times()
    {
        var steps = new List<WorkStep> { new("Reading a", T0), new("Reading b", T0.AddSeconds(3)) };
        steps[0].End(T0.AddSeconds(3));
        steps[0].End(T0.AddSeconds(9)); // it ended once
        var back = WorkStep.From(WorkStep.Keep(steps, T0.AddSeconds(5))!);
        Assert.Equal([3.0, 2.0], back.Select(s => s.Took!.Value.TotalSeconds));
        Assert.Equal("Read b", back[1].Title);
        Assert.Null(WorkStep.Keep([], T0));
    }

    private static RelayEvent Told(string json) => StreamedText.Event(json)!;
    private const string Tests = "Run the tests\u001fRunning pytest";
    private static readonly RelayEvent TestsRun = Told("{\"command\":\"c1\",\"state\":\"running\",\"step\":\"Run the tests\\u001fRunning pytest\",\"stop\":\"b1\",\"log\":\"C:/t/b1.output\"}");

    [Fact]
    public void A_command_can_be_stopped_while_it_runs_also_when_the_model_went_on()
    {
        var steps = new List<WorkStep> { new("Reading a", T0), new(Tests, T0), new("Running git status", T0) };
        Assert.True(WorkStep.Apply(steps, TestsRun, T0.AddSeconds(3)));
        Assert.Equal([false, true, false], steps.Select(s => s.Runs));
        Assert.Equal("c1", steps[1].Id);
        steps[1].End(T0.AddSeconds(5)); // the next step began; it runs on in the background
        Assert.True(steps[1].Runs);
        Assert.True(WorkStep.Apply(steps, Told("{\"command\":\"c1\",\"state\":\"stopped\"}"), T0.AddSeconds(60)));
        Assert.Equal((false, true, TimeSpan.FromSeconds(60), "Stopped: Run the tests"), (steps[1].Runs, steps[1].Stopped, steps[1].Took!.Value, steps[1].Title));
        // Told again after a lost connection: nothing new, and it doesn't run again.
        Assert.False(WorkStep.Apply(steps, TestsRun, T0.AddSeconds(70)));
        Assert.False(WorkStep.Apply(steps, Told("{\"command\":\"c1\",\"state\":\"done\"}"), T0.AddSeconds(70)));
        Assert.False(steps[1].Runs);
        Assert.Equal("Stopped: Run the tests", WorkStep.From(WorkStep.Keep(steps, T0.AddSeconds(70))!)[1].Title);
        Assert.False(WorkStep.Apply(steps, Told("{\"command\":\"c9\",\"state\":\"running\",\"step\":\"Running other\",\"stop\":\"b9\"}"), T0));
    }

    [Fact]
    public void One_that_ended_by_itself_is_not_stopped()
    {
        var steps = new List<WorkStep> { new(Tests, T0) };
        WorkStep.Apply(steps, TestsRun, T0);
        WorkStep.Apply(steps, Told("{\"command\":\"c1\",\"state\":\"failed\"}"), T0.AddSeconds(9));
        Assert.Equal(("Run the tests", false, 9.0), (steps[0].Title, steps[0].Stopped, steps[0].Took!.Value.TotalSeconds));
        var plain = new List<WorkStep> { new("Running cat > /dev/null", T0) };
        WorkStep.Apply(plain, Told("{\"command\":\"c2\",\"state\":\"running\",\"step\":\"Running cat > /dev/null\",\"stop\":\"b2\"}"), T0);
        WorkStep.Apply(plain, Told("{\"command\":\"c2\",\"state\":\"stopped\"}"), T0);
        Assert.Equal("Stopped: cat > /dev/null", plain[0].Title);
    }

    [Fact]
    public void A_command_that_writes_nothing_for_two_minutes_says_so()
    {
        var steps = new List<WorkStep> { new(Tests, T0) };
        WorkStep.Apply(steps, TestsRun, T0.AddSeconds(3));
        steps[0].Wrote(0, T0.AddSeconds(100));
        Assert.Null(steps[0].Quiet(T0.AddSeconds(119)));
        Assert.Equal(TimeSpan.FromMinutes(2), steps[0].Quiet(T0.AddMinutes(2)));
        steps[0].Wrote(40, T0.AddMinutes(2));
        Assert.Null(steps[0].Quiet(T0.AddMinutes(3)));
        steps[0].Wrote(40, T0.AddMinutes(5));
        Assert.Equal(TimeSpan.FromMinutes(3), steps[0].Quiet(T0.AddMinutes(5)));
        WorkStep.Apply(steps, Told("{\"command\":\"c1\",\"state\":\"done\"}"), T0.AddMinutes(6));
        Assert.Null(steps[0].Quiet(T0.AddMinutes(9)));
        // Without a file to look at nobody can tell.
        var blind = new List<WorkStep> { new("Running x", T0) };
        WorkStep.Apply(blind, Told("{\"command\":\"c2\",\"state\":\"running\",\"step\":\"Running x\",\"stop\":\"b2\",\"log\":null}"), T0);
        Assert.Null(blind[0].Quiet(T0.AddHours(1)));
    }

    private sealed class Relay(params AskResult[] answers) : IRelay
    {
        public List<AskRequest> Asked { get; } = [];
        public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct) { Asked.Add(r); return Task.FromResult(answers[Asked.Count - 1]); }
    }

    private static AskResult Said(string? answer, string? error = null) => new(answer, null, "claude", "sonnet", error, 5);

    [Fact]
    public async Task A_side_question_asks_a_copy_of_the_session_and_changes_nothing()
    {
        var relay = new Relay(Said("Running the tests."));
        var session = new GitSession("s1", "claude", "sonnet", "auto", T0, 1000);
        var (answer, error) = await GitSide.AskAsync(relay, "what are you doing?", session, new ModelRef("claude", "sonnet"), [(true, "check it")], ["Run the tests"], "C:/repo", default);
        Assert.Equal(("Running the tests.", null), (answer, error));
        var asked = Assert.Single(relay.Asked);
        Assert.Equal(("s1", null, "readonly", "C:/repo"), (asked.SideOf, asked.Session, asked.Mode, asked.Cwd));
        Assert.Contains("- Run the tests", asked.Prompt);
        Assert.DoesNotContain("check it", asked.Prompt); // the session has it
    }

    [Fact]
    public async Task Without_a_copy_it_is_asked_anew_with_the_conversation()
    {
        var relay = new Relay(Said(null, "codex has no [btw] section"), Said("Yes."));
        var (answer, _) = await GitSide.AskAsync(relay, "ok?", new GitSession("s1", "claude", "sonnet", "auto", T0, 1000), new ModelRef("claude", "sonnet"), [(true, "check it")], [], "C:/repo", default);
        Assert.Equal("Yes.", answer);
        Assert.Null(relay.Asked[1].SideOf);
        Assert.Contains("- The developer: check it", relay.Asked[1].Prompt);
    }
}
