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
