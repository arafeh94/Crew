using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>Real git: a bare remote, my clone, and a teammate's clone that pushes new work.</summary>
public class GitWorkbenchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-bench-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ProcessGitRunner _git = new();
    private string Remote => Path.Combine(_root, "remote.git");
    private string Mine => Path.Combine(_root, "mine");
    private string Theirs => Path.Combine(_root, "theirs");
    private GitWorkbench Bench => new(_git);

    public GitWorkbenchTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    [Fact]
    public async Task A_new_file_counts_as_uncommitted_only_when_asked()
    {
        await SetUp();
        Assert.False(await Bench.DirtyAsync(Mine, CancellationToken.None, newFiles: true));
        await File.WriteAllTextAsync(Path.Combine(Mine, "new.txt"), "x");
        Assert.True(await Bench.DirtyAsync(Mine, CancellationToken.None, newFiles: true));
        Assert.False(await Bench.DirtyAsync(Mine, CancellationToken.None));
    }

    private Task<string> Git(string repo, params string[] args) => _git.RunAsync(repo, args, CancellationToken.None);

    private async Task Commit(string repo, string file, string text, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(repo, file), text);
        await Git(repo, "add", file);
        await Git(repo, "commit", "-q", "-m", message);
    }

    private async Task Clone(string to)
    {
        await Git(_root, "clone", "-q", Remote, to);
        await Git(to, "config", "user.name", "Sam");
        await Git(to, "config", "user.email", "s@e.com");
    }

    /// <summary>main, ff, merge and clash on the remote and in my clone (tracking), then the teammate pushes to each.</summary>
    private async Task SetUp()
    {
        await Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        await Clone(Mine);
        await Commit(Mine, "a.txt", "one\n", "initial");
        await Git(Mine, "push", "-q", "origin", "HEAD:main", "HEAD:ff", "HEAD:merge", "HEAD:clash");
        foreach (var b in new[] { "ff", "merge", "clash" }) await Git(Mine, "branch", "-q", "--track", b, "origin/" + b);
        await Clone(Theirs);
        foreach (var b in new[] { "main", "ff", "merge", "clash" })
        {
            await Git(Theirs, "switch", "-q", b);
            await Commit(Theirs, "a.txt", $"theirs on {b}\n", $"theirs {b}");
        }
        await Git(Theirs, "push", "-q", "origin", "main", "ff", "merge", "clash");
        // My own work: merge changes another file (merges cleanly), clash changes the same line.
        await Git(Mine, "switch", "-q", "merge");
        await Commit(Mine, "b.txt", "mine\n", "mine merge");
        await Git(Mine, "switch", "-q", "clash");
        await Commit(Mine, "a.txt", "mine on clash\n", "mine clash");
        await Git(Mine, "switch", "-q", "main");
    }

    [Fact]
    public async Task PullAll_fast_forwards_merges_and_skips_a_conflict_untouched()
    {
        await SetUp();
        var clashBefore = (await Git(Mine, "rev-parse", "clash")).Trim();
        var results = (await Bench.PullAllAsync(Mine, CancellationToken.None)).ToDictionary(r => r.Branch);

        Assert.Equal(PullOutcome.Pulled, results["main"].Outcome);
        Assert.Equal("theirs on main\n", (await File.ReadAllTextAsync(Path.Combine(Mine, "a.txt"))).Replace("\r\n", "\n"));
        Assert.Equal(PullOutcome.Pulled, results["ff"].Outcome);
        Assert.Equal((await Git(Mine, "rev-parse", "origin/ff")).Trim(), (await Git(Mine, "rev-parse", "ff")).Trim());

        Assert.Equal(PullOutcome.Pulled, results["merge"].Outcome);
        var parents = (await Git(Mine, "log", "-1", "--format=%P", "merge")).Trim().Split(' ');
        Assert.Equal(2, parents.Length); // a merge commit, made without checking it out
        Assert.Equal("theirs on merge\n", (await Git(Mine, "show", "merge:a.txt")).Replace("\r\n", "\n"));
        Assert.Equal("mine\n", (await Git(Mine, "show", "merge:b.txt")).Replace("\r\n", "\n"));

        Assert.Equal(PullOutcome.Skipped, results["clash"].Outcome);
        Assert.Equal("it would conflict", results["clash"].Reason);
        Assert.Equal(clashBefore, (await Git(Mine, "rev-parse", "clash")).Trim());
        Assert.Equal("main", await Bench.CurrentAsync(Mine, CancellationToken.None));
    }

    [Fact]
    public async Task PullAll_with_only_updates_just_those_branches()
    {
        await SetUp();
        var mainBefore = (await Git(Mine, "rev-parse", "main")).Trim();
        var mergeBefore = (await Git(Mine, "rev-parse", "merge")).Trim();
        var results = (await Bench.PullAllAsync(Mine, CancellationToken.None, ["ff"])).ToDictionary(r => r.Branch);

        Assert.Equal(["ff"], results.Keys);
        Assert.Equal(PullOutcome.Pulled, results["ff"].Outcome);
        Assert.Equal((await Git(Mine, "rev-parse", "origin/ff")).Trim(), (await Git(Mine, "rev-parse", "ff")).Trim());
        Assert.Equal(mainBefore, (await Git(Mine, "rev-parse", "main")).Trim());
        Assert.Equal(mergeBefore, (await Git(Mine, "rev-parse", "merge")).Trim());
    }

    [Fact]
    public async Task PullAll_skips_the_checked_out_branch_with_uncommitted_changes()
    {
        await SetUp();
        await File.WriteAllTextAsync(Path.Combine(Mine, "a.txt"), "editing\n");
        var results = (await Bench.PullAllAsync(Mine, CancellationToken.None)).ToDictionary(r => r.Branch);
        Assert.Equal(PullOutcome.Skipped, results["main"].Outcome);
        Assert.Equal("it has uncommitted changes", results["main"].Reason);
        Assert.Equal("editing\n", await File.ReadAllTextAsync(Path.Combine(Mine, "a.txt")));
        Assert.Equal(PullOutcome.Pulled, results["ff"].Outcome); // the others still pull
    }

    [Fact]
    public async Task Branches_read_ahead_and_behind_after_a_fetch()
    {
        await SetUp();
        await Git(Mine, "fetch", "-q");
        var branches = (await Bench.BranchesAsync(Mine, CancellationToken.None)).ToDictionary(b => b.Name);
        Assert.True(branches["main"].Current);
        Assert.Equal("main", (await Bench.BranchesAsync(Mine, CancellationToken.None))[0].Name); // the current one first
        Assert.Equal((1, 1), (branches["clash"].Ahead, branches["clash"].Behind));
        Assert.Equal((0, 1), (branches["ff"].Ahead, branches["ff"].Behind));
        Assert.Equal("origin/ff", branches["ff"].Upstream);
    }

    [Fact]
    public async Task CherryPick_that_conflicts_is_undone()
    {
        await SetUp();
        await Git(Mine, "fetch", "-q");
        var theirs = (await Bench.LogAsync(Mine, ["origin/clash"], 1, CancellationToken.None))[0];
        await Git(Mine, "switch", "-q", "clash");
        var ex = await Assert.ThrowsAsync<GitConflictException>(() => Bench.CherryPickAsync(Mine, theirs, CancellationToken.None));
        Assert.Contains("nothing changed", ex.Message);
        Assert.Equal("", (await Git(Mine, "status", "--porcelain")).Trim());
        Assert.Equal("mine on clash\n", (await File.ReadAllTextAsync(Path.Combine(Mine, "a.txt"))).Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task Commit_files_and_stashes_read_back()
    {
        await SetUp();
        var head = (await Bench.LogAsync(Mine, ["merge"], 1, CancellationToken.None))[0];
        var files = await Bench.FilesAsync(Mine, head.Hash, CancellationToken.None);
        Assert.Equal([new CommitFile("b.txt", null, "A", 1, 0)], files);
        Assert.Contains("+mine", await Bench.FileDiffAsync(Mine, head.Hash, "b.txt", null, CancellationToken.None));

        await File.WriteAllTextAsync(Path.Combine(Mine, "a.txt"), "wip\n");
        await Bench.StashAsync(Mine, "wip on main", CancellationToken.None);
        var stash = Assert.Single(await Bench.StashesAsync(Mine, CancellationToken.None));
        Assert.Equal("stash@{0}", stash.Ref);
        Assert.Contains("wip on main", stash.Message);
        await Bench.PopStashAsync(Mine, stash.Ref, CancellationToken.None);
        Assert.Empty(await Bench.StashesAsync(Mine, CancellationToken.None));
        Assert.Equal("wip\n", (await File.ReadAllTextAsync(Path.Combine(Mine, "a.txt"))).Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData("ahead 3, behind 1", 3, 1, false)]
    [InlineData("behind 2", 0, 2, false)]
    [InlineData("gone", 0, 0, true)]
    [InlineData("", 0, 0, false)]
    public void Track_reads_ahead_and_behind(string track, int ahead, int behind, bool gone) =>
        Assert.Equal((ahead, behind, gone), GitWorkbench.Track(track));

    [Fact]
    public async Task One_command_reads_a_commits_files_and_clicking_back_asks_nothing()
    {
        await SetUp();
        Directory.CreateDirectory(Path.Combine(Mine, "dir"));
        await Commit(Mine, "dir/old name.txt", "a\nb\nc\nd\ne\nf\n", "add");
        await Git(Mine, "mv", "dir/old name.txt", "dir/né w.txt");
        await File.WriteAllBytesAsync(Path.Combine(Mine, "pic.bin"), [0, 1, 2, 0]);
        await File.WriteAllTextAsync(Path.Combine(Mine, "dir/né w.txt"), "a\nb\nc\nd\ne\nF\n");
        await Git(Mine, "rm", "-q", "a.txt");
        await Git(Mine, "add", ".");
        await Git(Mine, "-c", "user.name=Me", "-c", "user.email=me@e.com", "commit", "-q", "-m", "move");
        var head = (await Git(Mine, "rev-parse", "HEAD")).Trim();

        var git = new Recorder(_git);
        var bench = new GitWorkbench(git);
        var files = await bench.FilesAsync(Mine, head, CancellationToken.None);
        Assert.Equal([new CommitFile("a.txt", null, "D", 0, 1), new CommitFile("dir/né w.txt", "dir/old name.txt", "R", 1, 1), new CommitFile("pic.bin", null, "A", 0, 0)], files);
        var diff = await bench.FileDiffAsync(Mine, head, "dir/né w.txt", "dir/old name.txt", CancellationToken.None);
        Assert.Contains("+F", diff);
        Assert.Equal(2, git.Calls.Count);
        Assert.Same(files, await bench.FilesAsync(Mine, head, CancellationToken.None));
        Assert.Same(diff, await bench.FileDiffAsync(Mine, head, "dir/né w.txt", "dir/old name.txt", CancellationToken.None));
        Assert.Equal(2, git.Calls.Count);
    }

    [Fact]
    public void Only_the_latest_answers_are_kept()
    {
        var kept = new RecentAnswers<string>(2);
        kept.Keep("a", "1");
        kept.Keep("b", "2");
        Assert.Equal("1", kept.Get("a")); // used again: b is the oldest now
        kept.Keep("c", "3");
        Assert.Null(kept.Get("b"));
        Assert.Equal(("1", "3"), (kept.Get("a"), kept.Get("c")));
    }

    /// <summary>Real git, each command noted; <paramref name="refuse"/>: the ones that fail instead.</summary>
    private sealed class Recorder(IGitRunner inner, Func<IReadOnlyList<string>, bool>? refuse = null) : IGitRunner
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) => RunAsync(repo, args, null, ct);

        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env, CancellationToken ct)
        {
            lock (Calls) Calls.Add(args);
            return refuse?.Invoke(args) == true ? throw new GitException("refused", 1, "") : inner.RunAsync(repo, args, env, ct);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // git refused to move them together: one by one, as before
    public async Task PullAll_moves_the_branches_that_are_only_behind_together(bool refused)
    {
        await SetUp();
        await Git(Mine, "branch", "-q", "--track", "ff2", "origin/ff");
        await Git(Mine, "branch", "-q", "-f", "ff2", "ff");
        var clash = (await Git(Mine, "rev-parse", "clash")).Trim();
        var git = new Recorder(_git, a => refused && a[0] == "fetch" && a[1] == ".");
        var results = await new GitWorkbench(git).PullAllAsync(Mine, CancellationToken.None, ["ff", "ff2", "clash"]);

        Assert.Equal([("ff", PullOutcome.Pulled), ("ff2", PullOutcome.Pulled)], results.Where(r => r.Branch != "clash").Select(r => (r.Branch, r.Outcome)).Order());
        var origin = (await Git(Mine, "rev-parse", "origin/ff")).Trim();
        Assert.Equal([origin, origin], [(await Git(Mine, "rev-parse", "ff")).Trim(), (await Git(Mine, "rev-parse", "ff2")).Trim()]);
        Assert.Equal(clash, (await Git(Mine, "rev-parse", "clash")).Trim());
        Assert.Equal(refused ? 2 : 0, git.Calls.Count(c => c[0] == "update-ref"));
        Assert.Single(git.Calls, c => c[0] == "fetch" && c[1] == ".");
        Assert.Contains("crew: pull all", await Git(Mine, "reflog", "show", "-n", "1", "ff"));
    }

    [Fact]
    public async Task A_fetch_says_whether_it_brought_anything_and_is_not_repeated_at_once()
    {
        await SetUp();
        var git = new Recorder(_git);
        var service = new GitService(git);
        int Fetches() => git.Calls.Count(c => c[0] == "fetch");
        var known = await service.RemoteStateAsync(Mine, CancellationToken.None);
        Assert.True(await service.FetchIfOlderAsync(Mine, TimeSpan.FromMinutes(1), known, CancellationToken.None)); // the teammate pushed
        known = await service.RemoteStateAsync(Mine, CancellationToken.None);
        Assert.False(await service.FetchIfOlderAsync(Mine, TimeSpan.FromMinutes(1), known, CancellationToken.None)); // fetched just now
        Assert.Equal(1, Fetches());
        Assert.False(await service.FetchIfOlderAsync(Mine, TimeSpan.Zero, known, CancellationToken.None)); // asked again: nothing new
        Assert.Equal(2, Fetches());
        Assert.True(await service.FetchIfOlderAsync(Mine, TimeSpan.FromMinutes(1), "", CancellationToken.None)); // someone else fetched since the caller read
    }

    [Fact]
    public void Create_pr_args_and_the_number_gh_prints()
    {
        Assert.Equal(["pr", "create", "--head", "fix/x", "--base", "main", "--title", "Fix x", "--body", "", "--draft"],
            PullRequests.CreateArgs("fix/x", "main", " Fix x ", "", draft: true));
        Assert.Equal(143, PullRequests.NumberIn("Creating pull request…\nhttps://github.com/o/r/pull/143\n"));
        Assert.Equal(0, PullRequests.NumberIn("nothing"));
    }

    [Fact]
    public void Fetch_progress_lines_become_the_pulls_progress()
    {
        Assert.Equal(("Receiving objects", 45), GitProgress.Parse("Receiving objects:  45% (123/456), 1.2 MiB | 2 MiB/s"));
        Assert.Equal(("Counting objects", 100), GitProgress.Parse("remote: Counting objects: 100% (5/5), done."));
        Assert.Null(GitProgress.Parse("From github.com:o/r"));
        var receiving = GitProgress.OfFetch("Receiving objects:  50% (1/2)")!;
        Assert.Equal("Receiving objects 50%", receiving.Text);
        Assert.Equal(0.5, receiving.Fraction, 3);
        Assert.Equal(0.9, GitProgress.OfFetch("Resolving deltas: 100% (3/3), done.")!.Fraction, 3);
        Assert.Null(GitProgress.OfFetch("Updating files: 10%"));
        Assert.Equal("fatal: couldn't find remote ref x",
            GitProgress.WithoutProgress("remote: Counting objects: 100% (5/5), done.\rReceiving objects:  10%\nfatal: couldn't find remote ref x\n"));
    }

    private sealed class Steps : IProgress<GitProgress>
    {
        public List<GitProgress> All { get; } = [];
        public void Report(GitProgress value) { lock (All) All.Add(value); }
    }

    [Fact]
    public async Task Pull_reports_its_progress_and_ends_updating_the_branch()
    {
        await SetUp();
        await Git(Mine, "switch", "-q", "ff");
        var steps = new Steps();
        Assert.Equal(1, await Bench.PullAsync(Mine, CancellationToken.None, steps));
        Assert.Equal("Updating ff", steps.All[^1].Text);
        Assert.All(steps.All, s => Assert.InRange(s.Fraction, 0, 1));
    }

    [Fact]
    public void A_branch_name_gives_its_jira_key()
    {
        Assert.Equal("INSTRUCT-988", PullRequests.IssueKeyIn("INSTRUCT-988-InstrucTwin"));
        Assert.Equal("INSTRUCT-900", PullRequests.IssueKeyIn("feature/INSTRUCT-900-add-summary"));
        Assert.Null(PullRequests.IssueKeyIn("sandbox"));
        Assert.Null(PullRequests.IssueKeyIn("release-2"));
    }

    /// <summary>A repo with main (a.txt, b.txt) and other (a.txt changed), checked out on main.</summary>
    private async Task<string> TwoBranches()
    {
        var repo = Path.Combine(_root, "two");
        Directory.CreateDirectory(repo);
        await Git(repo, "init", "-q", "-b", "main");
        await Git(repo, "config", "user.name", "Sam");
        await Git(repo, "config", "user.email", "s@e.com");
        await File.WriteAllTextAsync(Path.Combine(repo, "b.txt"), "b");
        await Commit(repo, "a.txt", "one", "initial");
        await Git(repo, "add", "b.txt");
        await Git(repo, "commit", "-q", "-m", "b");
        await Git(repo, "switch", "-q", "-c", "other");
        await Commit(repo, "a.txt", "two", "other changes a");
        await Git(repo, "switch", "-q", "main");
        return repo;
    }

    [Fact]
    public async Task Changes_that_do_not_clash_come_along_on_a_switch()
    {
        var repo = await TwoBranches();
        await File.WriteAllTextAsync(Path.Combine(repo, "b.txt"), "b mine");
        Assert.True(await Bench.CanBringChangesAsync(repo, "other", CancellationToken.None));
        await Bench.SwitchBringingAsync(repo, "other", CancellationToken.None);
        Assert.Equal("other", await Bench.CurrentAsync(repo, CancellationToken.None));
        Assert.Equal("b mine", (await File.ReadAllTextAsync(Path.Combine(repo, "b.txt"))).Trim());
        Assert.Equal("two", (await File.ReadAllTextAsync(Path.Combine(repo, "a.txt"))).Trim());
    }

    [Fact]
    public async Task Changes_that_clash_are_not_brought_and_nothing_changes()
    {
        var repo = await TwoBranches();
        await File.WriteAllTextAsync(Path.Combine(repo, "a.txt"), "mine");
        Assert.False(await Bench.CanBringChangesAsync(repo, "other", CancellationToken.None));
        Assert.Equal("main", await Bench.CurrentAsync(repo, CancellationToken.None));
        Assert.Equal("mine", (await File.ReadAllTextAsync(Path.Combine(repo, "a.txt"))).Trim());
        Assert.Empty(await Bench.StashesAsync(repo, CancellationToken.None));
    }

    [Fact]
    public async Task Stash_and_switch_leaves_the_changes_in_a_stash_named_after_the_branch()
    {
        var repo = await TwoBranches();
        await File.WriteAllTextAsync(Path.Combine(repo, "a.txt"), "mine");
        await Bench.StashAndSwitchAsync(repo, "main", "other", CancellationToken.None);
        Assert.Equal("other", await Bench.CurrentAsync(repo, CancellationToken.None));
        Assert.Equal("two", (await File.ReadAllTextAsync(Path.Combine(repo, "a.txt"))).Trim());
        Assert.Contains("Changes left on main", Assert.Single(await Bench.StashesAsync(repo, CancellationToken.None)).Message);
    }

    [Fact]
    public async Task Agent_works_in_a_worktree_and_the_checkout_stays_as_it_is()
    {
        var repo = await TwoBranches();
        var ct = CancellationToken.None;
        var folder = GitAgent.Folder(repo, "claude/edit");
        var start = await Bench.AddWorktreeAsync(repo, folder, "claude/edit", "other", ct);
        Assert.Equal("two", (await File.ReadAllTextAsync(Path.Combine(folder, "a.txt"))).Trim()); // made from other
        await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "three\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "new.txt"), "fresh\n");

        await Git(folder, "add", "new.txt");
        await Git(folder, "-c", "user.name=Agent", "-c", "user.email=a@e.com", "commit", "-q", "-m", "agent committed anyway");
        var files = await Bench.WorktreeChangesAsync(folder, start, ct); // its own commit counts too
        Assert.Equal(["A new.txt", "M a.txt"], files.Select(f => $"{f.Status} {f.Path}").Order().ToList());
        // My checkout: still main, untouched.
        Assert.Equal("main", await Bench.CurrentAsync(repo, ct));
        Assert.False(await Bench.DirtyAsync(repo, ct));
        Assert.Equal("one", (await File.ReadAllTextAsync(Path.Combine(repo, "a.txt"))).Trim());

        // One commit on the branch it was asked on, which isn't checked out here.
        await Bench.CommitWorktreeAsync(folder, start, "Agent edit", GitAgent.Trailer("claude"), ct);
        var landed = await Bench.LandAsync(repo, folder, "other", ct);
        await Bench.DiscardWorktreeAsync(repo, folder, "claude/edit", ct);
        Assert.False(Directory.Exists(folder));
        var log = await Bench.LogAsync(repo, ["other"], 2, ct);
        Assert.Equal((landed, "Agent edit", true, start), (log[0].Hash, log[0].Subject, log[0].ByClaude, log[0].Parents[0]));
        Assert.False(log[1].ByClaude);
        Assert.Equal("one", (await File.ReadAllTextAsync(Path.Combine(repo, "a.txt"))).Trim());
    }

    /// <summary>An agent's worktree of main with these files written and committed, ready to land.</summary>
    private async Task<string> Change(string repo, string name, params (string File, string Text)[] files)
    {
        var ct = CancellationToken.None;
        var folder = GitAgent.Folder(repo, "claude/" + name);
        var start = await Bench.AddWorktreeAsync(repo, folder, "claude/" + name, "main", ct);
        foreach (var (file, text) in files) await File.WriteAllTextAsync(Path.Combine(folder, file), text);
        await Bench.CommitWorktreeAsync(folder, start, name, GitAgent.Trailer("claude"), ct);
        return folder;
    }

    private static async Task<string> Read(string repo, string file) => (await File.ReadAllTextAsync(Path.Combine(repo, file))).Trim();

    [Fact]
    public async Task Claudes_commit_lands_on_the_checked_out_branch_beside_my_uncommitted_changes()
    {
        var repo = await TwoBranches();
        var ct = CancellationToken.None;
        var first = await Change(repo, "first", ("new.txt", "fresh\n"));
        var second = await Change(repo, "second", ("a.txt", "claude\n")); // started before the first landed
        await File.WriteAllTextAsync(Path.Combine(repo, "b.txt"), "mine, not committed");
        await Bench.LandAsync(repo, first, "main", ct);
        await Bench.LandAsync(repo, second, "main", ct);
        Assert.Equal(["second", "first"], (await Bench.LogAsync(repo, ["main"], 2, ct)).Select(c => c.Subject));
        Assert.Equal(("fresh", "claude", "mine, not committed"), (await Read(repo, "new.txt"), await Read(repo, "a.txt"), await Read(repo, "b.txt")));
    }

    [Fact]
    public async Task Nothing_lands_over_my_uncommitted_changes_until_they_are_put_away()
    {
        var repo = await TwoBranches();
        var ct = CancellationToken.None;
        var folder = await Change(repo, "edit", ("a.txt", "claude\n"));
        await File.WriteAllTextAsync(Path.Combine(repo, "a.txt"), "mine");
        var tip = (await Bench.LogAsync(repo, ["main"], 1, ct))[0].Hash;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Bench.LandAsync(repo, folder, "main", ct));
        Assert.Contains("uncommitted changes in a.txt", ex.Message);
        Assert.Equal((tip, "mine"), ((await Bench.LogAsync(repo, ["main"], 1, ct))[0].Hash, await Read(repo, "a.txt")));
        await Bench.StashAsync(repo, null, ct);
        await Bench.LandAsync(repo, folder, "main", ct); // tried again
        Assert.Equal("claude", await Read(repo, "a.txt"));
    }

    [Fact]
    public async Task A_commit_that_clashes_with_newer_ones_does_not_land()
    {
        var repo = await TwoBranches();
        var ct = CancellationToken.None;
        var folder = await Change(repo, "edit", ("a.txt", "claude\n"));
        await Commit(repo, "a.txt", "mine\n", "Mine");
        await Assert.ThrowsAsync<GitConflictException>(() => Bench.LandAsync(repo, folder, "main", ct));
        Assert.Equal(("Mine", "mine"), ((await Bench.LogAsync(repo, ["main"], 1, ct))[0].Subject, await Read(repo, "a.txt")));
        Assert.Equal("claude", await Read(folder, "a.txt")); // kept, not half rebased
    }

    [Fact]
    public async Task Undo_takes_one_commit_back_and_restore_goes_back_to_a_point()
    {
        var repo = await TwoBranches();
        var ct = CancellationToken.None;
        await Commit(repo, "x.txt", "x1\n", "Add x");
        await Commit(repo, "y.txt", "y1\n", "Add y");
        await Commit(repo, "x.txt", "x2\n", "Change x");
        var log = await Bench.LogAsync(repo, ["main"], 3, ct); // Change x, Add y, Add x
        await File.WriteAllTextAsync(Path.Combine(repo, "b.txt"), "mine, not committed");

        await Assert.ThrowsAsync<GitConflictException>(() => Bench.UndoAsync(repo, "main", log[2], ct)); // a later commit changed x
        await Bench.UndoAsync(repo, "main", log[1], ct);
        Assert.False(File.Exists(Path.Combine(repo, "y.txt")));
        Assert.Equal("x2", await Read(repo, "x.txt"));
        Assert.Equal("Revert \"Add y\"", (await Bench.LogAsync(repo, ["main"], 1, ct))[0].Subject);

        await Bench.RestoreAsync(repo, "main", log[1], ct);
        Assert.Equal(("x1", "y1", "mine, not committed"), (await Read(repo, "x.txt"), await Read(repo, "y.txt"), await Read(repo, "b.txt")));
        Assert.Equal(5, (await Bench.LogAsync(repo, ["main"], 5, ct)).Count); // nothing taken out of the history
        await Assert.ThrowsAsync<InvalidOperationException>(() => Bench.RestoreAsync(repo, "main", log[1], ct)); // already there
    }

    [Fact]
    public async Task A_conflict_is_resolved_in_a_worktree_and_lands_as_the_merge_commit()
    {
        var repo = await TwoBranches(); // a.txt: "one" on main, "two" on other
        await Commit(repo, "a.txt", "three", "main changes a");
        var ct = CancellationToken.None;
        var folder = Path.Combine(_root, "resolve");
        var op = new ResolveOp(ResolveOp.Merge, "main", "other", "Merging other into main");

        var files = await Bench.StartResolveAsync(repo, op, folder, "crew/resolve-1", ct);

        Assert.Equal(["a.txt"], files);
        Assert.Equal("three", await Read(repo, "a.txt")); // the checkout isn't touched
        var marked = LocalResolve.Parse(await Read(folder, "a.txt"));
        Assert.Equal(["three"], marked.Parts[0].Ours);
        Assert.Equal(["one"], marked.Parts[0].Base!);
        Assert.Equal(["two"], marked.Parts[0].Theirs);

        var before = await Bench.SnapshotAsync(folder, ct);
        // Claude changed another file and a new one as well, and staged them: they stay out of the commit.
        await File.WriteAllTextAsync(Path.Combine(folder, "b.txt"), "b by Claude");
        await File.WriteAllTextAsync(Path.Combine(folder, "new.txt"), "new");
        await Git(folder, "add", "-A");
        var (merge, strays) = await Bench.FinishResolveAsync(folder, before, [("a.txt", LocalResolve.Compose(marked, ["two and three"]))], ct);
        var landed = await Bench.LandResolvedAsync(repo, folder, "main", ct);

        Assert.Equal(["b.txt", "new.txt"], strays.Order());
        Assert.Equal(merge, landed);
        Assert.Equal("b", await Read(repo, "b.txt"));
        Assert.False(File.Exists(Path.Combine(repo, "new.txt")));
        Assert.Equal(2, (await Bench.LogAsync(repo, ["main"], 1, ct))[0].Parents.Count);
        Assert.Equal("two and three", (await Read(repo, "a.txt")).TrimEnd());
        await Bench.DiscardWorktreeAsync(repo, folder, "crew/resolve-1", ct);

        // The branch moved on meanwhile: nothing lands.
        await Commit(repo, "a.txt", "four", "main again");
        await Bench.StartResolveAsync(repo, new ResolveOp(ResolveOp.Revert, "main", merge, "Reverting it", OfMerge: true), Path.Combine(_root, "r2"), "crew/resolve-2", ct);
        await Commit(repo, "c.txt", "c", "and again");
        await Assert.ThrowsAsync<GitConflictException>(() => Bench.LandResolvedAsync(repo, Path.Combine(_root, "r2"), "main", ct));
    }

    [Fact]
    public async Task Back_to_here_takes_the_later_changes_back_in_one_commit_and_undo_brings_them_back()
    {
        var repo = await TwoBranches(); // main: a.txt "one", b.txt
        var ct = CancellationToken.None;
        await Commit(repo, "a.txt", "two", "Claude: a is two");
        var to = (await Bench.LogAsync(repo, ["main"], 1, ct))[0];
        await Commit(repo, "c.txt", "c", "Claude: add c");
        await Commit(repo, "d.txt", "mine", "someone else's commit in between");
        await Commit(repo, "a.txt", "three", "Claude: a is three");
        var log = await Bench.LogAsync(repo, ["main"], 4, ct); // newest first
        var later = new[] { log[0], log[2] }; // Claude's two later changes, not the commit in between
        var commits = (await Bench.LogAsync(repo, ["main"], 50, ct)).Count;

        var back = await Bench.BackToAsync(repo, "main", to, later, ct);

        Assert.Equal(commits + 1, (await Bench.LogAsync(repo, ["main"], 50, ct)).Count);
        Assert.Equal("two", (await Git(repo, "show", "main:a.txt")).Trim());
        Assert.Equal("mine", (await Git(repo, "show", "main:d.txt")).Trim());
        await Assert.ThrowsAnyAsync<Exception>(() => Git(repo, "show", "main:c.txt"));
        Assert.StartsWith("Back to \"Claude: a is two\"", (await Bench.LogAsync(repo, ["main"], 1, ct))[0].Subject);

        await Bench.UndoAsync(repo, "main", (await Bench.LogAsync(repo, [back], 1, ct))[0], ct);
        Assert.Equal("three", (await Git(repo, "show", "main:a.txt")).Trim());
        Assert.Equal("c", (await Git(repo, "show", "main:c.txt")).Trim());
    }

    [Fact]
    public async Task A_commits_whole_message_is_read()
    {
        var repo = await TwoBranches();
        await Commit(repo, "m.txt", "x\n", "SHOP-12: tax\n\nThe tax was charged twice.");
        var top = (await Bench.LogAsync(repo, ["main"], 1, CancellationToken.None))[0];
        Assert.Equal("SHOP-12: tax\n\nThe tax was charged twice.", (await Bench.MessageAsync(repo, top.Hash, CancellationToken.None)).Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task Dropping_hunks_takes_only_those_back_with_a_new_commit()
    {
        var repo = await TwoBranches();
        var ct = CancellationToken.None;
        await Commit(repo, "x.txt", "1\n2\n3\n4\n5\n6\n7\n8\n", "Add x");
        await Commit(repo, "x.txt", "1\nTWO\n3\n4\n5\n6\n7\nEIGHT\n", "Claude's change");
        await Commit(repo, "new.txt", "made\n", "Add new");
        await Commit(repo, "x.txt", "1\nTWO\n3\nfour\n5\n6\n7\nEIGHT\n", "Mine, later"); // other lines of the same file
        var log = await Bench.LogAsync(repo, ["main"], 4, ct);
        var change = log[2];
        Assert.Equal(2, await Bench.HunkCountAsync(repo, change.Hash, ct)); // lines 2 and 8
        await File.WriteAllTextAsync(Path.Combine(repo, "b.txt"), "mine, not committed");

        var made = await Bench.DropHunksAsync(repo, "main", change, [new FileDrop("x.txt", null, [new Hunk(8, 8, 8, 8)])], ct);

        // The later change stays, line 2 stays; checked in the commit itself (the checkout may turn \n into \r\n).
        Assert.Equal("1\nTWO\n3\nfour\n5\n6\n7\n8\n", await Git(repo, "cat-file", "blob", "HEAD:x.txt"));
        Assert.Equal("1\nTWO\n3\nfour\n5\n6\n7\n8", (await Read(repo, "x.txt")).Replace("\r\n", "\n"));
        var top = (await Bench.LogAsync(repo, ["main"], 1, ct))[0];
        Assert.Equal((made, "Drop 1 hunk of \"Claude's change\""), (top.Hash, top.Subject));
        Assert.Equal(change.Hash, (await Bench.LogAsync(repo, ["main"], 4, ct))[3].Hash); // never rewritten
        Assert.Equal("mine, not committed", await Read(repo, "b.txt"));

        // A hunk a later commit changed again: a conflict, and nothing moves.
        await Commit(repo, "x.txt", "1\nTWO-AGAIN\n3\nfour\n5\n6\n7\n8\n", "Mine again");
        await Assert.ThrowsAsync<GitConflictException>(() => Bench.DropHunksAsync(repo, "main", change, [new FileDrop("x.txt", null, [new Hunk(2, 2, 2, 2)])], ct));
        Assert.Equal("Mine again", (await Bench.LogAsync(repo, ["main"], 1, ct))[0].Subject);

        // A file the change added, every line dropped: the file goes.
        var add = (await Bench.LogAsync(repo, ["main"], 4, ct))[3]; // Mine again, Drop…, Mine later, Add new
        Assert.Equal("Add new", add.Subject);
        await Bench.DropHunksAsync(repo, "main", add, [new FileDrop("new.txt", null, [new Hunk(0, 0, 1, 1)])], ct);
        Assert.False(File.Exists(Path.Combine(repo, "new.txt")));
    }

    [Fact]
    public async Task Discard_removes_the_worktree_and_its_branch()
    {
        var repo = await TwoBranches();
        var ct = CancellationToken.None;
        var folder = GitAgent.Folder(repo, "claude/drop");
        await Bench.AddWorktreeAsync(repo, folder, "claude/drop", "main", ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "x.txt"), "x");
        await Bench.DiscardWorktreeAsync(repo, folder, "claude/drop", ct);
        Assert.False(Directory.Exists(folder));
        Assert.DoesNotContain(await Bench.BranchesAsync(repo, ct), b => b.Name == "claude/drop");
    }

    [Fact]
    public async Task Default_and_recent_branches()
    {
        var repo = await TwoBranches();
        var ct = CancellationToken.None;
        await Git(repo, "branch", "-q", "third");
        await Git(repo, "switch", "-q", "third");
        await Git(repo, "switch", "-q", "other");
        Assert.Equal("main", await Bench.DefaultBranchAsync(repo, ct)); // no origin: main
        Assert.Equal(["other", "third", "main"], await Bench.RecentAsync(repo, 5, ct));
        Assert.Equal(["other", "third"], await Bench.RecentAsync(repo, 2, ct));
    }

    [Fact]
    public async Task Delete_a_branch_here_and_on_origin_counting_what_would_be_lost()
    {
        await SetUp();
        var ct = CancellationToken.None;
        // ff: only the first commit, which main holds. clash: "mine clash" is only here.
        Assert.Equal(0, await Bench.LostCommitsAsync(Mine, "ff", null, ct));
        Assert.Equal(1, await Bench.LostCommitsAsync(Mine, "clash", null, ct));
        // ff brought up to origin/ff: "theirs ff" is on origin/ff and nowhere else.
        await Git(Mine, "fetch", "-q");
        await Git(Mine, "switch", "-q", "ff");
        await Git(Mine, "merge", "-q", "--ff-only", "origin/ff");
        await Git(Mine, "switch", "-q", "main");
        Assert.Equal(0, await Bench.LostCommitsAsync(Mine, "ff", null, ct)); // origin/ff holds it
        Assert.Equal(1, await Bench.LostCommitsAsync(Mine, "ff", "origin/ff", ct)); // "theirs ff" is on nothing else

        await Bench.DeleteRemoteBranchAsync(Mine, "origin/ff", ct);
        await Bench.DeleteBranchAsync(Mine, "ff", ct);
        Assert.DoesNotContain(await Bench.BranchesAsync(Mine, ct), b => b.Name == "ff");
        Assert.DoesNotContain(await Bench.RemoteBranchesAsync(Mine, ct), b => b.Name == "origin/ff");
        Assert.Equal("", (await Git(Remote, "branch", "--list", "ff")).Trim());
    }

    [Fact]
    public async Task Delete_several_branches_at_once_counting_what_only_they_hold()
    {
        await SetUp();
        var ct = CancellationToken.None;
        await Git(Mine, "fetch", "-q");
        // "only-two" sits on two new branches and nowhere else: each alone loses nothing, both together lose it.
        await Git(Mine, "switch", "-q", "-c", "one", "clash");
        await Commit(Mine, "c.txt", "c", "only-two");
        await Git(Mine, "branch", "two");
        await Git(Mine, "switch", "-q", "main");
        Assert.Equal(0, await Bench.LostCommitsAsync(Mine, "one", null, ct));
        Assert.Equal(1, await Bench.LostCommitsAsync(Mine, ["one", "two"], [], ct)); // "only-two" ("mine clash" stays on clash)

        await Git(Mine, "push", "-q", "origin", "one", "two");
        await Bench.DeleteRemoteBranchesAsync(Mine, ["origin/one", "origin/two"], ct);
        await Bench.DeleteBranchesAsync(Mine, ["one", "two"], ct);
        var left = (await Bench.BranchesAsync(Mine, ct)).Select(b => b.Name).ToList();
        Assert.DoesNotContain("one", left);
        Assert.DoesNotContain("two", left);
        Assert.Equal("", (await Git(Remote, "branch", "--list", "one", "two")).Trim());
    }

    [Fact]
    public async Task Remote_branches_and_checking_one_out()
    {
        await SetUp();
        var ct = CancellationToken.None;
        await Git(Theirs, "switch", "-q", "-c", "new-on-origin");
        await Commit(Theirs, "c.txt", "c", "their new branch");
        await Git(Theirs, "push", "-q", "origin", "new-on-origin");
        await Git(Mine, "fetch", "-q");
        var remotes = await Bench.RemoteBranchesAsync(Mine, ct);
        Assert.Equal(["clash", "ff", "main", "merge", "new-on-origin"], remotes.Select(r => r.Branch).Order());
        var fresh = remotes.Single(r => r.Branch == "new-on-origin");
        Assert.Equal(("origin/new-on-origin", "their new branch", "Sam"), (fresh.Name, fresh.Subject, fresh.Author));

        await Bench.TrackAsync(Mine, fresh, ct);
        var made = (await Bench.BranchesAsync(Mine, ct)).Single(b => b.Name == "new-on-origin");
        Assert.Equal(("origin/new-on-origin", false), (made.Upstream, made.Current)); // made, not switched to
    }

    [Fact]
    public void Remote_branch_parsing()
    {
        var s = "\u001f";
        var output = $"origin{s}refs/remotes/origin/main{s}x{s}a{s}2026-12-01T10:00:00+00:00\n" +
                     $"origin/feature/x{s}{s}Add x{s}Rana{s}2026-12-02T10:00:00+00:00\n";
        var list = GitWorkbench.ParseRemoteBranches(output);
        Assert.Equal(("origin/feature/x", "feature/x", "Add x", "Rana"), (list.Single().Name, list[0].Branch, list[0].Subject, list[0].Author));
        Assert.Equal(("origin", "feature/x"), GitWorkbench.SplitUpstream("origin/feature/x"));
        Assert.Throws<ArgumentException>(() => GitWorkbench.SplitUpstream("origin"));
    }

    [Theory]
    [InlineData("ask", 0, true)]
    [InlineData("delete", 0, false)]
    [InlineData("keep", 0, false)]
    [InlineData("delete", 2, true)]
    [InlineData("", 0, true)]
    public void Delete_dialog_shows_unless_a_choice_is_saved_and_nothing_is_lost(string setting, int lost, bool asks) =>
        Assert.Equal(asks, Crew.Core.Settings.GitDelete.Asks(setting, lost));

    [Fact]
    public void Recent_skips_detached_commits()
    {
        var reflog = "checkout: moving from 1a2b3c4d5e to dev\ncommit: x\ncheckout: moving from dev to 1a2b3c4d5e\ncheckout: moving from feature/a to dev\n";
        Assert.Equal(["dev", "feature/a"], GitWorkbench.ParseRecent(reflog, 5));
    }

    [Fact]
    public async Task Local_only_commits_are_the_branch_minus_every_remote()
    {
        Assert.Equal(["rev-list", "-n", "200", "refs/heads/sandbox", "--not", "--remotes", "--"], GitWorkbench.LocalOnlyArgs("sandbox", 200));
        var only = await new GitWorkbench(new Answer("7ba54f7aa\n72f79c1bb\n")).LocalOnlyAsync("r", "sandbox", 200, CancellationToken.None);
        Assert.True(only.SetEquals(["7ba54f7aa", "72f79c1bb"]));
    }

    private sealed class Answer(string text) : IGitRunner
    {
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) => Task.FromResult(text);
    }
}
