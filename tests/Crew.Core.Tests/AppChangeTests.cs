using Crew.Core.Ai;
using Crew.Core.AppChanges;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public sealed class AppChangeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-change-" + Guid.NewGuid().ToString("N"));
    private readonly AppChangeStore _store;
    private readonly FakeRelay _relay = new();
    private readonly AppChangeRunner _runner;
    private const string Origin = "https://github.com/arafeh94/Crew.git";
    private const string Log = @"C:\state\crew.log";

    public AppChangeTests()
    {
        _store = new AppChangeStore(Path.Combine(_root, "changes"));
        _runner = new AppChangeRunner(_store, _relay, Path.Combine(_root, "work"), () => Origin, Log, () => "claude/opus");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    /// <summary>The agent clones Crew (its build\package.ps1 is what Crew checks for).</summary>
    private void Clones() => _relay.OnRun = cwd =>
    {
        Directory.CreateDirectory(Path.Combine(cwd, "Crew", "build"));
        return File.WriteAllTextAsync(Path.Combine(cwd, "Crew", "build", "package.ps1"), "");
    };

    private void Answers(string answer) => _relay.TaskResults.Enqueue(new RelayTaskResult("", "done", answer, null, [], []));

    private static readonly DateTimeOffset At = new(2026, 12, 5, 21, 0, 0, TimeSpan.Zero);

    private AppChange Heal(string request = "") => _store.Create(AppChangeKind.Heal, request, At);
    private AppChange Idea(string request = "A dark mode toggle in the title bar") => _store.Create(AppChangeKind.Idea, request, At);

    [Fact]
    public void Branch_is_the_kind_a_few_safe_words_and_the_ids_tail()
    {
        Assert.Equal("crew-idea/a-dark-mode-toggle-in-ab12", AppChangeStore.BranchFor(AppChangeKind.Idea, "A dark mode toggle in the title bar!", "20261205-ab12"));
        Assert.Equal("crew-heal/log-ab12", AppChangeStore.BranchFor(AppChangeKind.Heal, "", "20261205-ab12"));
        Assert.Equal("crew-idea/ab12", AppChangeStore.BranchFor(AppChangeKind.Idea, "¿¿", "20261205-ab12"));
    }

    [Fact]
    public void Store_keeps_changes_and_finds_the_open_one()
    {
        var a = Idea("first");
        _store.Put(a with { Phase = AppChangePhase.Done });
        var b = _store.Create(AppChangeKind.Heal, "second", At.AddMinutes(1));
        Assert.Equal(AppChangePhase.Working, b.Phase);
        Assert.Equal((AppChangeKind.Heal, "second"), (_store.Get(b.Id)!.Kind, _store.Get(b.Id)!.Request));
        Assert.Equal([b.Id, a.Id], _store.All().Select(c => c.Id));
        Assert.Equal(b.Id, _store.Active()!.Id);
        _store.Put(b with { Phase = AppChangePhase.Nothing });
        Assert.Null(_store.Active());
    }

    [Fact]
    public void Title_is_the_first_line_cut_short_or_what_heal_does()
    {
        Assert.Equal("Short", Idea("Short\nmore detail").Title);
        Assert.Equal("Fix what Crew's log shows", Heal().Title);
        var title = Idea(new string('x', 80)).Title;
        Assert.Equal(58, title.Length);
        Assert.EndsWith("…", title);
    }

    [Fact]
    public void Heal_prompt_reads_the_log_and_takes_the_users_words_first()
    {
        var bare = AppChangePrompt.First(AppChangeKind.Heal, "", @"C:\c\Crew", "crew-heal/log-ab12", Origin, Log);
        foreach (var s in new[] { "git clone " + Origin, "git switch -C crew-heal/log-ab12 origin/main", "AGENTS.md", Log,
                     AppChangePrompt.NothingToFix, @"dotnet test tests\Crew.Core.Tests", "Don't install Crew", "don't push" })
            Assert.Contains(s, bare);
        Assert.DoesNotContain("The user adds", bare);
        var asked = AppChangePrompt.First(AppChangeKind.Heal, "the summary field stops at 10 characters", @"C:\c\Crew", "b", Origin, Log);
        Assert.Contains("The user adds", asked);
        Assert.Contains("the summary field stops at 10 characters", asked);
    }

    [Fact]
    public void Branch_starts_at_the_running_builds_commit_when_known()
    {
        var p = AppChangePrompt.First(AppChangeKind.Heal, "", @"C:\c\Crew", "crew-heal/log-ab12", Origin, Log, start: "6544011");
        Assert.Contains("git switch -C crew-heal/log-ab12 6544011 (the commit the running Crew was built from", p);
        Assert.Contains("origin/main", p);
        var fresh = AppChangePrompt.Fresh(AppChangeKind.Heal, "", "go on", @"C:\c\Crew", "b", Origin, Log, start: "6544011");
        Assert.Contains("git switch -C b 6544011", fresh);
    }

    [Fact]
    public async Task Runner_passes_the_start_commit_to_the_agent()
    {
        var runner = new AppChangeRunner(_store, _relay, Path.Combine(_root, "work"), () => Origin, Log, () => null, start: "abc1234");
        var change = Heal();
        Clones();
        await runner.ChangeAsync(change.Id, "", CancellationToken.None);
        Assert.Contains("git switch -C " + change.Branch + " abc1234", _relay.Runs.Single().Prompt);
    }

    [Fact]
    public void Idea_prompt_builds_the_idea_without_the_log()
    {
        var p = AppChangePrompt.First(AppChangeKind.Idea, "a dark mode toggle", @"C:\c\Crew", "crew-idea/x", Origin, Log);
        Assert.Contains("Build this into Crew:\na dark mode toggle", p);
        Assert.Contains("crew-ui", p);
        Assert.DoesNotContain(Log, p);
        Assert.DoesNotContain(AppChangePrompt.NothingToFix, p);
    }

    [Fact]
    public async Task First_round_runs_in_the_work_folder_and_ends_ready()
    {
        var change = Idea();
        Clones();
        Answers("Added a toggle next to Settings.");
        var done = await _runner.ChangeAsync(change.Id, change.Request, CancellationToken.None);
        Assert.Equal(AppChangePhase.Ready, done.Phase);
        Assert.Equal("t1", done.TaskId);
        var round = Assert.Single(done.Rounds);
        Assert.Equal((change.Request, "Added a toggle next to Settings.", false), (round.Request, round.Answer, round.Pr));
        var run = _relay.Runs.Single();
        Assert.Equal(Path.Combine(_root, "work"), run.Cwd);
        Assert.Equal(("claude", "opus"), (run.Provider, run.Model));
        Assert.Equal(AppChangePrompt.First(AppChangeKind.Idea, change.Request, _runner.Clone, change.Branch, Origin, Log), run.Prompt);
    }

    [Fact]
    public async Task Heal_with_nothing_to_fix_ends_without_a_restart()
    {
        var change = Heal();
        Answers("NOTHING TO FIX: the log only shows one network timeout from last week.");
        var done = await _runner.ChangeAsync(change.Id, "", CancellationToken.None);
        Assert.Equal(AppChangePhase.Nothing, done.Phase);
        Assert.False(done.Open);
    }

    [Fact]
    public async Task An_idea_saying_nothing_to_fix_is_still_checked_for_the_clone()
    {
        var change = Idea();
        Answers("NOTHING TO FIX");
        var done = await _runner.ChangeAsync(change.Id, change.Request, CancellationToken.None);
        Assert.Equal((AppChangePhase.Stopped, AppChangeRunner.NoClone), (done.Phase, done.Error));
    }

    [Fact]
    public async Task A_failed_task_stops_with_its_error()
    {
        var change = Heal();
        Clones();
        _relay.TaskResults.Enqueue(new RelayTaskResult("", "failed", null, "out of tokens", [], []));
        var done = await _runner.ChangeAsync(change.Id, "", CancellationToken.None);
        Assert.Equal((AppChangePhase.Stopped, "out of tokens"), (done.Phase, done.Error));
    }

    [Fact]
    public async Task Not_yet_continues_the_same_task()
    {
        var change = Idea();
        Clones();
        await _runner.ChangeAsync(change.Id, change.Request, CancellationToken.None);
        var done = await _runner.ChangeAsync(change.Id, "the toggle doesn't remember its state", CancellationToken.None);
        Assert.Equal(AppChangePhase.Ready, done.Phase);
        Assert.Single(_relay.Runs);
        Assert.Equal(("t1", AppChangePrompt.Again("the toggle doesn't remember its state", _runner.Clone, change.Branch)), _relay.Continues.Single());
        Assert.Equal(2, done.Rounds.Count);
    }

    [Fact]
    public async Task A_lost_task_starts_fresh_on_the_branch()
    {
        var change = Heal("crash on start");
        Clones();
        await _runner.ChangeAsync(change.Id, change.Request, CancellationToken.None);
        _relay.ContinueFails = true;
        var done = await _runner.ChangeAsync(change.Id, "still crashes", CancellationToken.None);
        Assert.Equal(AppChangePhase.Ready, done.Phase);
        Assert.Equal("t2", done.TaskId);
        Assert.Equal(AppChangePrompt.Fresh(AppChangeKind.Heal, "crash on start", "still crashes", _runner.Clone, change.Branch, Origin, Log), _relay.Runs[1].Prompt);
        Assert.Contains("git switch " + change.Branch, _relay.Runs[1].Prompt);
    }

    [Fact]
    public async Task Pull_request_round_ends_done_with_the_url()
    {
        var change = Idea();
        Clones();
        await _runner.ChangeAsync(change.Id, change.Request, CancellationToken.None);
        Answers("Pushed and opened it.\nhttps://github.com/arafeh94/Crew/pull/42");
        var done = await _runner.PullRequestAsync(change.Id, CancellationToken.None);
        Assert.Equal((AppChangePhase.Done, "https://github.com/arafeh94/Crew/pull/42"), (done.Phase, done.PrUrl));
        Assert.Equal(("t1", AppChangePrompt.PullRequest(AppChangeKind.Idea, _runner.Clone, change.Branch)), _relay.Continues.Single());
        Assert.True(done.Rounds[^1].Pr);
        Assert.False(done.Open);
    }

    [Fact]
    public async Task Pull_request_round_without_a_url_stops()
    {
        var change = Heal();
        Clones();
        await _runner.ChangeAsync(change.Id, "", CancellationToken.None);
        Answers("I couldn't push: permission denied.");
        var done = await _runner.PullRequestAsync(change.Id, CancellationToken.None);
        Assert.Equal((AppChangePhase.Stopped, AppChangeRunner.NoPr), (done.Phase, done.Error));
    }

    [Fact]
    public async Task Stop_cancels_the_task_and_stops_the_change()
    {
        var change = Idea();
        Clones();
        _relay.ResultGate = new TaskCompletionSource().Task;
        using var cts = new CancellationTokenSource();
        var round = _runner.ChangeAsync(change.Id, change.Request, cts.Token);
        await Task.Delay(50);
        cts.Cancel();
        var done = await round;
        Assert.Equal((AppChangePhase.Stopped, AppChangeRunner.StoppedByUser), (done.Phase, done.Error));
        Assert.Equal(["t1"], _relay.Cancels);
    }

    [Fact]
    public async Task Resume_waits_for_a_round_left_running_when_Crew_closed()
    {
        var change = Idea();
        Clones();
        await _runner.ChangeAsync(change.Id, change.Request, CancellationToken.None);
        var saved = _store.Get(change.Id)!;
        _store.Put(saved with { Phase = AppChangePhase.Opening, Rounds = [.. saved.Rounds, new AppChangeRound(AppChangePrompt.PullRequestAsk, null, true)] });
        Answers("https://github.com/arafeh94/Crew/pull/7");
        var done = await _runner.ResumeAsync(change.Id, CancellationToken.None);
        Assert.Equal((AppChangePhase.Done, "https://github.com/arafeh94/Crew/pull/7"), (done.Phase, done.PrUrl));
    }

    [Fact]
    public void Store_says_each_save()
    {
        var seen = new List<AppChangePhase>();
        _store.Saved += c => seen.Add(c.Phase);
        var change = Idea();
        _store.Put(change with { Phase = AppChangePhase.Ready });
        Assert.Equal([AppChangePhase.Working, AppChangePhase.Ready], seen);
    }

    [Fact]
    public void PrUrl_takes_the_last_pull_request_link()
    {
        Assert.Equal("https://github.com/a/b/pull/9", AppChangePrompt.PrUrl("see https://github.com/a/b/pull/3 then https://github.com/a/b/pull/9."));
        Assert.Null(AppChangePrompt.PrUrl("https://github.com/a/b/issues/3"));
        Assert.Null(AppChangePrompt.PrUrl(null));
    }

    [Fact]
    public void Install_script_builds_from_the_clone_and_puts_source_json_back()
    {
        var s = AppChangeInstall.Script(@"C:\Users\O'Neil\CrewChanges\Crew", @"C:\Users\O'Neil\Crew", @"C:\state\source.json", @"C:\state\app-change-result.txt");
        foreach (var x in new[] { @"$clone = 'C:\Users\O''Neil\CrewChanges\Crew'", @"$source = 'C:\Users\O''Neil\Crew'", "build\\crew.thumbprint",
                     "build\\package.ps1') -Install -NoTests", "WriteAllText($sourceJson, $kept)", "\"ok`n\"", "schtasks /delete /tn 'Crew app change'" })
            Assert.Contains(x, s);
    }

    [Fact]
    public void Install_script_on_a_release_signs_on_this_PC_and_keeps_release_updates()
    {
        var s = AppChangeInstall.Script(@"C:\u\CrewChanges\Crew", null, @"C:\state\source.json", @"C:\state\r.txt");
        foreach (var x in new[] { "$source = $null", "build\\make-cert.ps1", "Cert:\\LocalMachine\\TrustedPeople", "-Verb RunAs",
                     "-EncodedCommand", "build\\package.ps1') -Install -NoTests", "elseif (Test-Path $sourceJson) { Remove-Item $sourceJson -Force }" })
            Assert.Contains(x, s);
    }

    [Fact]
    public void Prompt_says_what_to_install_when_the_sdk_is_missing()
    {
        var p = AppChangePrompt.First(AppChangeKind.Idea, "x", @"C:\c\Crew", "b", Origin, Log);
        Assert.Contains("winget install Microsoft.DotNet.SDK.8", p);
    }

    [Fact]
    public void Install_result_reads_ok_failed_or_nothing_yet()
    {
        var path = Path.Combine(_root, "result.txt");
        Directory.CreateDirectory(_root);
        Assert.Null(AppChangeInstall.Read(path));
        File.WriteAllText(path, "ok\n");
        Assert.Equal((true, (string?)null), AppChangeInstall.Read(path));
        File.WriteAllText(path, "failed\nBuild failed.");
        Assert.Equal((false, "Build failed."), AppChangeInstall.Read(path));
    }
}
