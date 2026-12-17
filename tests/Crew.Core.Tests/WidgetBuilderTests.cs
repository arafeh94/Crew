using Crew.Core.Ai;
using Crew.Core.Tests.Fakes;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public sealed class WidgetBuilderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-wb-" + Guid.NewGuid().ToString("N"));
    private readonly WidgetStore _store;
    private readonly FakeRelay _relay = new();
    private string? _setting;
    private readonly WidgetBuilder _builder;

    public WidgetBuilderTests()
    {
        _store = new WidgetStore(_root);
        _builder = new WidgetBuilder(_store, _relay, () => _setting);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private void Writes(string html) => _relay.OnRun = cwd => File.WriteAllTextAsync(Path.Combine(cwd, "index.html"), html);
    private string Read(string id) => File.ReadAllText(Path.Combine(_store.CurrentDir(id), "index.html"));

    [Fact]
    public void First_prompt_has_the_preamble_and_the_request()
    {
        var p = WidgetPrompt.First("a standup timer");
        foreach (var s in new[] { "index.html", "../WIDGET.md", "crew.ready()", "--crew-", "meta.json", "iframe", "a standup timer" })
            Assert.Contains(s, p);
        Assert.DoesNotContain("Change the widget", p);
    }

    [Fact]
    public void Reference_documents_every_context_key_event_and_action()
    {
        var r = WidgetPrompt.Reference();
        foreach (var s in new[]
                 {
                     "user", "clock", "workHours", "board", "focusedIssue", "team", "actions", "notifications", "repos", "theme", "window",
                     "clockIn", "clockOut", "break", "issueAssigned", "issueChanged", "comment", "notification", "focusChanged",
                     "boardChanged", "actionsChanged", "issueCreated", "polled", "themeChanged", "shown", "hidden",
                     "crew.jira", "crew.ask", "crew.openIssue", "crew.focusIssue", "crew.clock", "crew.notify", "crew.ready", "crew.context", "crew.on",
                 })
            Assert.Contains(s, r);
    }

    [Fact]
    public async Task First_round_runs_a_task_snapshots_and_keeps_the_task_id()
    {
        var id = _store.Create().Id;
        Writes("v1");
        var r = await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        Assert.True(r.Ok, r.Error);
        var info = _store.Get(id);
        Assert.Equal(1, info.Round);
        Assert.Equal("t1", info.TaskId);
        Assert.Equal(_store.CurrentDir(id), _relay.Runs[0].Cwd);
        Assert.True(File.Exists(Path.Combine(_store.Dir(id), "WIDGET.md")));
    }

    private static string Line(string json) => json + "\n";
    private static string Assistant(string blocks) => Line("{\"type\":\"assistant\",\"message\":{\"content\":[" + blocks + "]}}");

    [Fact]
    public async Task Round_reports_the_agents_steps_as_they_happen()
    {
        var id = _store.Create().Id;
        Writes("v1");
        var builder = new WidgetBuilder(_store, _relay, () => _setting) { PollEvery = TimeSpan.FromMilliseconds(5) };
        _relay.EventLog = Assistant("""{"type":"tool_use","name":"Write","input":{"file_path":"C:\\w\\current\\index.html"}}""")
            + Assistant("""{"type":"text","text":"Built it; checking the layout."}""");
        var gate = new TaskCompletionSource();
        _relay.ResultGate = gate.Task;
        var steps = new List<AgentStep>();
        var r = await builder.RunRoundAsync(id, "a clock", CancellationToken.None, s =>
        {
            lock (steps) { steps.Add(s); if (steps.Count == 2) gate.TrySetResult(); }
        });
        Assert.True(r.Ok, r.Error);
        Assert.Equal([("Writing a file", "index.html"), ("Thinking", "Built it; checking the layout.")], steps.Select(x => (x.Title, x.Detail)));
        Assert.Equal(0, _relay.Logs[0].Since);
    }

    [Fact]
    public async Task A_continued_round_shows_only_its_own_steps()
    {
        var id = _store.Create().Id;
        Writes("v1");
        await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        _relay.EventLog = Assistant("""{"type":"tool_use","name":"Read","input":{"file_path":"old.html"}}""");
        var builder = new WidgetBuilder(_store, _relay, () => _setting) { PollEvery = TimeSpan.FromMilliseconds(5) };
        var steps = new List<AgentStep>();
        _relay.ResultGate = Task.Delay(150);
        var r = await builder.RunRoundAsync(id, "bigger", CancellationToken.None, s => { lock (steps) steps.Add(s); });
        Assert.True(r.Ok, r.Error);
        Assert.Empty(steps);
        Assert.Equal(long.MaxValue, _relay.Logs[0].Since);
        Assert.All(_relay.Logs.Skip(1), l => Assert.Equal(_relay.EventLog.Length, l.Since));
    }

    [Fact]
    public async Task Without_a_step_callback_the_log_is_not_read()
    {
        var id = _store.Create().Id;
        Writes("v1");
        await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        Assert.Empty(_relay.Logs);
    }

    [Fact]
    public async Task Round_takes_name_and_icon_from_meta_json()
    {
        var id = _store.Create().Id;
        _relay.OnRun = async cwd =>
        {
            await File.WriteAllTextAsync(Path.Combine(cwd, "index.html"), "v1");
            await File.WriteAllTextAsync(Path.Combine(cwd, "meta.json"), """{"name":"Standup timer","icon":""}""");
        };
        await _builder.RunRoundAsync(id, "a timer", CancellationToken.None);
        var info = _store.Get(id);
        Assert.Equal("Standup timer", info.Name);
        Assert.Equal("", info.Icon);
    }

    [Fact]
    public async Task Edit_round_continues_the_same_task()
    {
        var id = _store.Create().Id;
        Writes("v1");
        await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        Writes("v2");
        var r = await _builder.RunRoundAsync(id, "bigger", CancellationToken.None);
        Assert.True(r.Ok, r.Error);
        Assert.Single(_relay.Runs);
        Assert.Equal(("t1", WidgetPrompt.Edit("bigger")), _relay.Continues.Single());
        Assert.Equal(2, _store.Get(id).Round);
    }

    [Fact]
    public async Task Edit_falls_back_to_a_fresh_task_when_relay_lost_the_session()
    {
        var id = _store.Create().Id;
        Writes("v1");
        await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        _relay.ContinueFails = true;
        var r = await _builder.RunRoundAsync(id, "bigger", CancellationToken.None);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(2, _relay.Runs.Count);
        Assert.StartsWith("The widget in this folder was built earlier.", _relay.Runs[1].Prompt);
        Assert.Equal("t2", _store.Get(id).TaskId);
    }

    [Fact]
    public async Task Editing_an_installed_widget_starts_a_fresh_task()
    {
        var gallery = Path.Combine(_root, "_gallery");
        Directory.CreateDirectory(gallery);
        File.WriteAllText(Path.Combine(gallery, "index.html"), "music");
        var id = _store.Install(gallery).Id;
        Writes("music v2");
        var r = await _builder.RunRoundAsync(id, "add a sleep timer", CancellationToken.None);
        Assert.True(r.Ok, r.Error);
        Assert.StartsWith("The widget in this folder was built earlier.", _relay.Runs.Single().Prompt);
        Assert.Empty(_relay.Continues);
    }

    [Fact]
    public async Task Failed_round_rolls_back_to_the_last_good_round()
    {
        var id = _store.Create().Id;
        Writes("v1");
        await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        Writes("broken");
        _relay.TaskResults.Enqueue(new RelayTaskResult("", "failed", null, "quota", [], []));
        var r = await _builder.RunRoundAsync(id, "bigger", CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Equal("quota", r.Error);
        Assert.Equal("v1", Read(id));
        Assert.Equal(1, _store.Get(id).Round);
    }

    [Fact]
    public async Task A_round_the_time_limit_stopped_keeps_its_work_and_the_next_carries_on_in_its_task()
    {
        var id = _store.Create().Id;
        Writes("v1");
        await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        var task = _store.Get(id).TaskId;
        Writes("half a castle");
        _relay.TaskResults.Enqueue(new RelayTaskResult("", "failed", null, "timeout: no output for 1800s", [], []));
        var r = await _builder.RunRoundAsync(id, "a castle game", CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Equal("Stopped at the time limit (no output for 1800s). What it made so far is kept: build again to carry on.", r.Error);
        Assert.Equal("half a castle", Read(id));
        Assert.Equal(task, _store.Get(id).TaskId);
        Assert.Equal(1, _store.Get(id).Round);
    }

    [Fact]
    public async Task Cancelled_round_stops_the_relay_task_and_writes_nothing_more()
    {
        var id = _store.Create().Id;
        Writes("v1");
        _relay.ResultGate = new TaskCompletionSource().Task; // the agent never finishes on its own
        using var cts = new CancellationTokenSource();
        var round = _builder.RunRoundAsync(id, "a clock", cts.Token);
        while (_relay.Runs.Count == 0) await Task.Delay(5);
        await Task.Delay(20);
        // The tab closes while the agent works.
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => round);
        Assert.Equal(["t1"], _relay.Cancels);
        Assert.Equal(0, _store.Get(id).Round); // not snapshotted
        Assert.Equal("v1", Read(id));          // nor rolled back
    }

    [Fact]
    public async Task Round_waits_while_the_task_is_running()
    {
        var id = _store.Create().Id;
        Writes("v1");
        _relay.TaskResults.Enqueue(new RelayTaskResult("", "running", null, null, [], []));
        _relay.TaskResults.Enqueue(new RelayTaskResult("", "done", "ok", null, [], []));
        var r = await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        Assert.True(r.Ok, r.Error);
        Assert.Empty(_relay.TaskResults);
    }

    [Fact]
    public async Task Waiting_for_a_permission_answer_pauses_between_asks()
    {
        // Relay's task_result returns at once while the task is in needs_input: asking again straight away would spin.
        _relay.TaskResults.Enqueue(new RelayTaskResult("", "needs_input", null, null, [], []));
        _relay.TaskResults.Enqueue(new RelayTaskResult("", "needs_input", null, null, [], []));
        _relay.TaskResults.Enqueue(new RelayTaskResult("", "done", "ok", null, [], []));
        var agent = new AgentTask(_relay) { InputPause = TimeSpan.FromMilliseconds(60) };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await agent.WaitAsync("t1", null, null, CancellationToken.None);
        Assert.Equal("done", result.State);
        Assert.Empty(_relay.TaskResults);
        Assert.True(watch.ElapsedMilliseconds >= 110, $"asked again after {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Round_without_index_html_fails()
    {
        var id = _store.Create().Id;
        var r = await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Equal("the agent didn't write index.html", r.Error);
        Assert.Equal(0, _store.Get(id).Round);
    }

    [Fact]
    public async Task Relay_not_running_fails_the_round_and_rolls_back()
    {
        var id = _store.Create().Id;
        _relay.OnRun = cwd => throw new RelayTaskException("Relay is not running");
        var r = await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Equal("Relay is not running", r.Error);
    }

    [Theory]
    [InlineData("claude/claude-sonnet-5-5", null, "claude", "claude-sonnet-5-5")]
    [InlineData("team-watch", "team-watch", null, null)]
    [InlineData(null, null, null, null)]
    [InlineData("", null, null, null)]
    public async Task Builder_setting_picks_provider_model_or_route(string? setting, string? route, string? provider, string? model)
    {
        _setting = setting;
        var id = _store.Create().Id;
        Writes("v1");
        await _builder.RunRoundAsync(id, "a clock", CancellationToken.None);
        var run = _relay.Runs.Single();
        Assert.Equal(route, run.Route);
        Assert.Equal(provider, run.Provider);
        Assert.Equal(model, run.Model);
    }
}
