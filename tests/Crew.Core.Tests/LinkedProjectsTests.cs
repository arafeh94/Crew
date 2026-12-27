using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>Linked projects over real git: a backend, a frontend and modules, each with its own bare remote.</summary>
public class LinkedProjectsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-link-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ProcessGitRunner _git = new();
    private LinkedGit Linked => new(_git);
    private GitWorkbench Bench => new(_git);
    private string Back => Path.Combine(_root, "back");
    private string Front => Path.Combine(_root, "front");
    private string Mods => Path.Combine(_root, "mods");
    private string[] All => [Back, Front, Mods];
    private static CancellationToken None => CancellationToken.None;

    [Theory]
    [InlineData(@"C:\Users\me\code\api", @"C:\Users\me\code\web", @"C:\Users\me\code")]
    [InlineData(@"C:\Users\me\code\api", @"C:\Users\me\work\web", null)] // only the user's own folder
    [InlineData(@"C:\code\api", @"C:\code-web\web", null)]
    [InlineData(@"C:\code\api", @"D:\code\web", null)]
    public void One_terminal_for_all_starts_in_the_folder_they_share(string a, string b, string? shared) =>
        Assert.Equal(shared, new LinkedProject { Repos = [a, b] }.SharedFolder(@"C:\Users\me"));

    public LinkedProjectsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    private async Task<string> Git(string repo, params string[] args) => (await _git.RunAsync(repo, args, None)).Trim();

    private static Task Write(string repo, string file, string text) => File.WriteAllTextAsync(Path.Combine(repo, file), text);

    private static async Task<string> Read(string repo, string file) => (await File.ReadAllTextAsync(Path.Combine(repo, file))).Replace("\r\n", "\n");

    private async Task Commit(string repo, string file, string text)
    {
        await Write(repo, file, text);
        await Git(repo, "add", file);
        await Git(repo, "commit", "-q", "-m", "change " + file);
    }

    /// <summary>Each on dev, with a.txt, pushed.</summary>
    private async Task SetUp()
    {
        foreach (var repo in All)
        {
            var remote = repo + ".git";
            await Git(_root, "init", "-q", "--bare", "-b", "dev", remote);
            await Git(_root, "clone", "-q", remote, repo);
            await Git(repo, "config", "user.name", "Sam");
            await Git(repo, "config", "user.email", "s@e.com");
            await Git(repo, "switch", "-q", "-C", "dev");
            await Commit(repo, "a.txt", "one\n");
            await Git(repo, "push", "-q", "-u", "origin", "dev");
        }
    }

    private async Task<string[]> Current() => [await Bench.CurrentAsync(Back, None), await Bench.CurrentAsync(Front, None), await Bench.CurrentAsync(Mods, None)];

    [Fact]
    public void Saved_links_keep_known_repositories_each_in_one()
    {
        var saved = new[]
        {
            new LinkedProject { Id = "1", Name = " Schools ", Repos = [@"c:\A", @"C:\gone", @"C:\b"] },
            new LinkedProject { Id = "2", Name = "Twice", Repos = [@"C:\b", @"C:\c"] }, // b is taken: one left
            new LinkedProject { Id = "3", Name = "", Repos = [@"C:\c", @"C:\d"] },
        };
        var open = LinkedProjects.Open(saved, [@"C:\a", @"C:\b", @"C:\c", @"C:\d"]);
        Assert.Equal(["1", "3"], open.Select(l => l.Id));
        Assert.Equal("Schools", open[0].Name);
        Assert.Equal([@"C:\a", @"C:\b"], open[0].Repos);
        Assert.Equal("Project", open[1].Name);
        Assert.Empty(LinkedProjects.Open(null, []));
    }

    [Fact]
    public void Run_order_never_goes_in_a_circle()
    {
        var saved = new LinkedProject { Id = "1", Repos = ["a", "b", "c"], After = new() { ["b"] = "a", ["c"] = "b", ["a"] = "c" } };
        var link = LinkedProjects.Open([saved], ["a", "b", "c"]).Single();
        Assert.Equal((null, "a", "b"), (link.WaitsFor("a"), link.WaitsFor("b"), link.WaitsFor("c")));
        Assert.False(link.CanWait("a", "c"));
        Assert.False(link.CanWait("a", "a"));
        Assert.True(link.CanWait("c", "a"));
        // The one waited for left the project: it starts right away.
        Assert.Null(LinkedProjects.Open([saved], ["b", "c"]).Single().WaitsFor("b"));
    }

    [Fact]
    public async Task A_run_is_stale_when_its_commit_files_env_or_command_changed()
    {
        await SetUp();
        Task<string> Stamp(string command = "run") => RunStamp.OfAsync(_git, Back, command, [".env"], None);
        var first = await Stamp();
        Assert.Equal(first, await Stamp());
        Assert.NotEqual(first, await Stamp("other"));
        await Write(Back, "a.txt", "editing\n");
        var edited = await Stamp();
        Assert.NotEqual(first, edited);
        await Write(Back, "a.txt", "editing more\n");
        Assert.NotEqual(edited, await Stamp());
        await Git(Back, "checkout", "-q", "a.txt");
        Assert.Equal(first, await Stamp()); // put back: nothing to reload
        await Write(Back, ".env", "A=1");
        Assert.NotEqual(first, await Stamp());
        File.Delete(Path.Combine(Back, ".env"));
        await Commit(Back, "b.txt", "b");
        Assert.NotEqual(first, await Stamp());
    }

    [Theory]
    [InlineData("Schools", "schools_backend", "schools_web")]
    [InlineData("My shop", "my-shop-api", "my-shop-web")]
    [InlineData("", "relay", "crew")]
    [InlineData("", "relay")]
    public void The_name_starts_from_what_the_repositories_share(string name, params string[] repos) => Assert.Equal(name, LinkedProjects.SuggestName(repos));

    [Fact]
    public async Task Branches_are_listed_once_with_the_repositories_that_have_them()
    {
        await SetUp();
        await Git(Front, "branch", "ui");
        await Git(Mods, "push", "-q", "origin", "dev:ui");
        await Commit(Back, "b.txt", "x");
        var parts = await Task.WhenAll(All.Select(r => Linked.ReadAsync(r, None)));
        var branches = LinkedGit.Branches(parts).ToDictionary(b => b.Name);
        Assert.Equal(["dev", "ui"], branches.Keys.Order());
        Assert.Equal(All, branches["dev"].Local);
        Assert.Equal([(Back, 1, 0)], branches["dev"].Counts);
        Assert.Equal([Front], branches["ui"].Local);
        Assert.Equal([Mods], branches["ui"].OnOrigin);
    }

    [Fact]
    public void The_top_bar_names_the_ones_that_differ()
    {
        static PartState P(string repo, string on) => new(repo, on, [], [], 0);
        static string L(string r) => r.ToUpperInvariant();
        Assert.Equal(("x", true), LinkedGit.Describe([P("sb", "x"), P("sw", "x")], L));
        Assert.Equal(("SM not on x", false), LinkedGit.Describe([P("sb", "x"), P("sw", "x"), P("sm", "dev")], L));
        Assert.Equal(("2 different branches", false), LinkedGit.Describe([P("sb", "x"), P("sw", "y")], L));
    }

    [Fact]
    public async Task Switch_moves_the_ones_that_have_the_branch_and_takes_it_from_origin()
    {
        await SetUp();
        await Git(Front, "branch", "ui");
        await Git(Mods, "push", "-q", "origin", "dev:ui");
        var plan = await Linked.PlanAsync(All, "ui", None);
        Assert.Equal([MoveState.Missing, MoveState.Ready, MoveState.Ready], plan.Select(m => m.State));
        await Linked.SwitchAsync(plan, "ui", MoveChanges.None, None);
        Assert.Equal(["dev", "ui", "ui"], await Current());
        Assert.Equal("origin/ui", await Git(Mods, "rev-parse", "--abbrev-ref", "ui@{u}"));
    }

    [Fact]
    public async Task New_branch_is_made_in_every_repository_and_changes_stay()
    {
        await SetUp();
        await Write(Front, "a.txt", "editing\n");
        var plan = await Linked.PlanAsync(All, "feature/x", None, All.ToDictionary(r => r, _ => "dev"));
        Assert.All(plan, m => Assert.True(m is { State: MoveState.Ready, Create: true }));
        await Linked.SwitchAsync(plan, "feature/x", MoveChanges.None, None);
        Assert.Equal(["feature/x", "feature/x", "feature/x"], await Current());
        Assert.Equal("editing\n", await Read(Front, "a.txt"));
    }

    [Fact]
    public async Task Changes_in_the_way_stop_every_repository_until_the_user_says()
    {
        await SetUp();
        foreach (var r in All)
        {
            await Git(r, "switch", "-q", "-c", "x");
            await Commit(r, "a.txt", "on x\n");
            await Git(r, "switch", "-q", "dev");
        }
        await Write(Back, "a.txt", "clashes\n");
        await Commit(Front, "b.txt", "b\n");
        await Git(Front, "switch", "-q", "x");
        await Git(Front, "merge", "-q", "--no-edit", "dev");
        await Git(Front, "switch", "-q", "dev");
        await Write(Front, "b.txt", "comes along\n");
        var plan = await Linked.PlanAsync(All, "x", None);
        Assert.Equal([MoveState.Clash, MoveState.Changes, MoveState.Ready], plan.Select(m => m.State));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Linked.SwitchAsync(plan, "x", MoveChanges.None, None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Linked.SwitchAsync(plan, "x", MoveChanges.Bring, None));
        Assert.Equal(["dev", "dev", "dev"], await Current());

        await Linked.SwitchAsync(plan, "x", MoveChanges.Stash, None);
        Assert.Equal(["x", "x", "x"], await Current());
        Assert.Contains("Changes left on dev", await Git(Back, "stash", "list"));
        Assert.Contains("Changes left on dev", await Git(Front, "stash", "list"));
        Assert.Equal("", await Git(Mods, "stash", "list"));
    }

    [Theory]
    [InlineData(MoveChanges.Bring)]
    [InlineData(MoveChanges.Stash)]
    public async Task One_that_fails_halfway_puts_the_others_back(MoveChanges changes)
    {
        await SetUp();
        await Commit(Back, "b.txt", "b\n");
        await Git(Back, "branch", "x");
        await Git(Mods, "switch", "-q", "-c", "x");
        await Commit(Mods, "new.txt", "from x\n");
        await Git(Mods, "switch", "-q", "dev");
        await Write(Mods, "new.txt", "mine, not in git\n"); // git refuses to overwrite it: seen only when switching
        await Write(Back, "b.txt", "editing\n");
        var plan = await Linked.PlanAsync(All, "x", None, new Dictionary<string, string> { [Front] = "dev" });
        Assert.Equal([MoveState.Changes, MoveState.Ready, MoveState.Ready], plan.Select(m => m.State));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Linked.SwitchAsync(plan, "x", changes, None));
        Assert.Contains("mods", ex.Message);
        Assert.Contains("Nothing was switched", ex.Message);
        Assert.Equal(["dev", "dev", "dev"], await Current());
        Assert.Equal("editing\n", await Read(Back, "b.txt"));
        Assert.Equal("", await Git(Back, "stash", "list"));
        Assert.Equal("", await Git(Front, "branch", "--list", "x")); // the one made here is gone again
        Assert.Equal("mine, not in git\n", await Read(Mods, "new.txt"));
    }

    [Fact]
    public async Task Commits_are_each_repositorys_own_and_an_untouched_branch_is_not_pushed()
    {
        await SetUp();
        await Linked.SwitchAsync(await Linked.PlanAsync(All, "x", None, All.ToDictionary(r => r, _ => "dev")), "x", MoveChanges.None, None);
        await Write(Back, "a.txt", "two\n");
        await Write(Front, "a.txt", "two\n");
        var parts = new List<(string, string, IReadOnlyList<WorkChange>)>();
        foreach (var r in new[] { Back, Front }) parts.Add((r, "Say two", await Bench.ChangesAsync(r, None)));
        await Git(Front, "remote", "set-url", "origin", Path.Combine(_root, "nowhere.git")); // its push fails

        var done = await Linked.CommitAsync(parts, push: true, None);
        Assert.True(done[0].Ok);
        Assert.False(done[1].Ok);
        Assert.Contains("not pushed", done[1].Text);
        Assert.Equal("Say two", await Git(Back, "log", "-1", "--format=%s", "origin/x"));
        Assert.Equal("Say two", await Git(Front, "log", "-1", "--format=%s")); // kept: only the push is left to do

        var pushed = await Linked.PushAsync([Mods], None);
        Assert.Equal((true, 0), (pushed[0].Ok, pushed[0].Count));
        Assert.Equal("", await Git(Mods, "branch", "-r", "--list", "origin/x"));
    }

    [Fact]
    public async Task Stash_puts_every_repositorys_changes_aside_and_reading_lists_them()
    {
        await SetUp();
        await Write(Back, "a.txt", "two\n");
        await Write(Front, "new.txt", "new\n");
        var done = await Linked.StashAsync(All, None);
        Assert.Equal([1, 1, 0], done.Select(d => d.Count));
        Assert.All(done, d => Assert.True(d.Ok));
        Assert.Equal("one\n", await Read(Back, "a.txt"));
        Assert.False(File.Exists(Path.Combine(Front, "new.txt")));
        Assert.Single((await Linked.ReadAsync(Back, None)).Stashes!);
        Assert.Single((await Linked.ReadAsync(Front, None)).Stashes!);
        Assert.Empty((await Linked.ReadAsync(Mods, None)).Stashes!);
    }

    [Fact]
    public async Task Pull_says_each_repositorys_result()
    {
        await SetUp();
        var theirs = Path.Combine(_root, "theirs");
        await Git(_root, "clone", "-q", Back + ".git", theirs);
        await Git(theirs, "config", "user.name", "Kim");
        await Git(theirs, "config", "user.email", "k@e.com");
        await Commit(theirs, "c.txt", "c");
        await Git(theirs, "push", "-q", "origin", "dev");
        await Git(Front, "switch", "-q", "-c", "local");
        var done = await Linked.PullAsync(All, None);
        Assert.Equal(["pulled 1 commit", "not on origin yet", "up to date"], done.Select(d => d.Text));
        Assert.True(File.Exists(Path.Combine(Back, "c.txt")));
    }

    /// <summary>GitHub's CLI as the pull requests see it: numbers each one it opens, and refuses for a repository named in Refuses.</summary>
    private sealed class FakeGh : IGitRunner
    {
        public List<(string Repo, IReadOnlyList<string> Args)> Ran { get; } = [];
        public Dictionary<string, string> Open { get; } = [];
        public string Refuses { get; set; } = "";
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            var name = Path.GetFileName(repo);
            lock (Ran) Ran.Add((name, args));
            if (args[1] == "list") return Task.FromResult(Open.TryGetValue(name, out var url) ? $$"""[{"url":"{{url}}","isCrossRepository":false}]""" : "[]");
            if (name == Refuses) return Task.FromException<string>(new InvalidOperationException("no rights here\nmore"));
            return Task.FromResult(args[1] == "create" ? $"https://github.com/o/{name}/pull/{name.Length}\n" : "");
        }
    }

    [Fact]
    public async Task A_pull_request_opens_where_the_branch_has_commits_and_names_the_others()
    {
        await SetUp();
        foreach (var repo in All) await Git(repo, "switch", "-q", "-c", "feature/x");
        await Commit(Back, "b.txt", "b\n");
        await Commit(Front, "f.txt", "f\n");
        await Commit(Front, "g.txt", "g\n");
        var gh = new FakeGh();
        var prs = new LinkedPrs(_git, gh);
        var parts = await Task.WhenAll(All.Select(r => prs.ReadAsync(r, "feature/x", "dev", None)));
        Assert.Equal(["1 commit", "2 commits", "Nothing to merge"], parts.Select(p => p.Text));
        Assert.Equal("No main here", (await prs.ReadAsync(Back, "feature/x", "main", None)).Text);
        Assert.Equal("No other here", (await prs.ReadAsync(Back, "other", "dev", None)).Text);

        var done = await prs.CreateAsync(parts.Where(p => p.Ready).ToList(), "feature/x", "dev", "T", "Why", false, [], None);
        Assert.Equal(["opened #4", "opened #5"], done.Select(d => d.Part.Text));
        Assert.Equal(await Git(Front, "rev-parse", "feature/x"), await Git(Front, "rev-parse", "origin/feature/x")); // pushed first
        var edits = gh.Ran.Where(r => r.Args[1] == "edit").ToDictionary(r => r.Repo, r => r.Args[^1]);
        Assert.Equal("Why\n\nGoes with:\n- https://github.com/o/front/pull/5", edits["back"]);
        Assert.Equal("Why\n\nGoes with:\n- https://github.com/o/back/pull/4", edits["front"]);

        // One open already: not opened again, and the new one names it. One refused: said, the other stands.
        gh.Open["back"] = "https://github.com/o/back/pull/4";
        Assert.False((await prs.ReadAsync(Back, "feature/x", "dev", None)).Ready);
        gh.Ran.Clear();
        gh.Refuses = "back";
        done = await prs.CreateAsync(parts.Where(p => p.Ready).ToList(), "feature/x", "dev", "T", "", true, [], None);
        Assert.Equal((false, "no rights here"), (done[0].Part.Ok, done[0].Part.Text));
        Assert.Equal("opened #5", done[1].Part.Text);
        Assert.DoesNotContain(gh.Ran, r => r.Args[1] == "edit"); // alone: nothing to link
    }

    [Fact]
    public async Task A_branch_is_deleted_in_every_repository_and_kept_where_the_remote_refuses()
    {
        await SetUp();
        foreach (var repo in new[] { Back, Front })
        {
            await Git(repo, "switch", "-q", "-c", "feature/x");
            await Commit(repo, "x.txt", "x\n");
            await Git(repo, "push", "-q", "-u", "origin", "feature/x");
            await Git(repo, "switch", "-q", "dev");
        }
        await Git(Back + ".git", "config", "receive.denyDeletes", "true");
        var done = await Linked.DeleteAsync([(Back, "origin/feature/x"), (Front, "origin/feature/x")], "feature/x", None);
        Assert.Equal([false, true], done.Select(d => d.Ok));
        Assert.Contains(await Bench.BranchesAsync(Back, None), b => b.Name == "feature/x");
        Assert.DoesNotContain(await Bench.BranchesAsync(Front, None), b => b.Name == "feature/x");
        Assert.Equal("", await Git(Front + ".git", "branch", "--list", "feature/x"));
    }
}
