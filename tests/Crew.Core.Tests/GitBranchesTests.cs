using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>Real git: a bare "remote" with app and dev branches, and a clone to create work branches in.</summary>
public class GitBranchesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-branch-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ProcessGitRunner _git = new();
    private string Remote => Path.Combine(_root, "remote.git");
    private string Clone => Path.Combine(_root, "clone");

    public GitBranchesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    private Task<string> Git(string repo, params string[] args) => _git.RunAsync(repo, args, CancellationToken.None);

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static (string, DateTimeOffset) B(string name, int daysAgo) => (name, Now.AddDays(-daysAgo));

    [Fact]
    public void PickBases_keeps_active_environment_branches_production_first()
    {
        var picked = GitBranches.PickBases(
            [B("dev", 0), B("uat", 0), B("app", 2), B("main", 33), B("staging", 65), B("feature/INSTRUCT-1-x", 0), B("sandbox", 1)], "main", Now);
        // main and staging haven't moved in a month; sandbox is no environment name.
        Assert.Equal(["app", "uat", "dev"], picked);
    }

    [Fact]
    public void PickBases_keeps_an_active_unusual_default_branch_and_falls_back_to_it()
    {
        Assert.Equal(["trunk", "dev"], GitBranches.PickBases([B("dev", 1), B("trunk", 3)], "trunk", Now));
        Assert.Equal(["trunk"], GitBranches.PickBases([B("trunk", 300), B("spike", 1)], "trunk", Now));
    }

    [Fact]
    public async Task DetectBases_reads_the_remote_branches()
    {
        await SetUp();
        await Git(Clone, "push", "-q", "origin", "HEAD:feature/PROJ-5-thing", "HEAD:uat", "HEAD:sandbox");
        var found = await new GitBranches(_git).DetectBasesAsync(Clone, CancellationToken.None);
        Assert.Equal(["app", "main", "uat", "dev"], found.OrderBy(b => b == "app" || b == "main" ? 0 : b == "uat" ? 1 : 2).ToList());
        Assert.Equal("dev", found[^1]);
    }

    [Fact]
    public async Task Exists_sees_a_branch_here_or_only_on_the_remote()
    {
        await SetUp();
        var branches = new GitBranches(_git);
        Assert.False(await branches.ExistsAsync(Clone, "origin", "feature/X-1", CancellationToken.None));
        await branches.CreateAsync(Clone, "origin", "feature/X-1", "app", CancellationToken.None);
        Assert.True(await branches.ExistsAsync(Clone, "origin", "feature/X-1", CancellationToken.None));
        await Git(Clone, "branch", "-q", "-D", "feature/X-1"); // gone here, still on the remote
        Assert.True(await branches.ExistsAsync(Clone, "origin", "feature/X-1", CancellationToken.None));
        Assert.True(await branches.ExistsAsync(Clone, "origin", "app", CancellationToken.None));
    }

    private async Task SetUp()
    {
        await Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        await Git(_root, "clone", "-q", Remote, Clone);
        await File.WriteAllTextAsync(Path.Combine(Clone, "f.txt"), "x");
        await Git(Clone, "add", "f.txt");
        await Git(Clone, "-c", "user.name=Sam", "-c", "user.email=s@e.com", "commit", "-q", "-m", "initial");
        await Git(Clone, "push", "-q", "origin", "HEAD:main", "HEAD:app", "HEAD:dev");
    }

    [Theory]
    [InlineData("INSTRUCT-900", "Add summary tab to Learning and My Students pages (Head of Department Portal)", "Task", "feature/INSTRUCT-900-add-summary")]
    [InlineData("proj-1", "Fix: café menu!!", "Bug", "fix/PROJ-1-fix-cafe-menu")]
    [InlineData("PROJ-2", "   ", "Story", "feature/PROJ-2")]
    [InlineData("PROJ-3", "Supercalifragilisticexpialidocious", null, "feature/PROJ-3-supercalifragilist")]
    public void Name_is_prefix_key_and_short_summary(string key, string summary, string? type, string expected)
    {
        var name = GitBranches.Name(key, summary, type);
        Assert.Equal(expected, name);
        Assert.True(name[(name.IndexOf('/') + 1)..].Length <= 25);
    }

    [Fact]
    public async Task Bases_show_which_exist_on_the_remote()
    {
        await SetUp();
        var (remote, bases) = await new GitBranches(_git).BasesAsync(Clone, ["app", "uat", "dev"], CancellationToken.None);
        Assert.Equal("origin", remote);
        Assert.Equal(new[] { ("app", true), ("uat", false), ("dev", true) }, bases);
    }

    [Fact]
    public async Task Bases_show_at_once_as_last_fetched_and_the_fetch_behind_them_brings_the_rest()
    {
        await SetUp();
        await Git(Remote, "branch", "uat", "main"); // on the remote since this clone last fetched
        var branches = new GitBranches(_git);

        var (_, before) = await branches.BasesAsync(Clone, ["app", "uat"], CancellationToken.None, fetch: false);
        Assert.Equal(new[] { ("app", true), ("uat", false) }, before);
        Assert.True(await branches.FetchAsync(Clone, "origin", CancellationToken.None));
        var (_, after) = await branches.BasesAsync(Clone, ["app", "uat"], CancellationToken.None, fetch: false);
        Assert.Equal(new[] { ("app", true), ("uat", true) }, after);

        // Just fetched: Create needn't fetch its base again.
        await branches.CreateAsync(Clone, "origin", "PROJ-3-y", "uat", CancellationToken.None, fetchBase: false);
        Assert.Contains("PROJ-3-y", await Git(Remote, "branch", "--list", "PROJ-3-y"));
        Assert.False(await branches.FetchAsync(Clone, "nowhere", CancellationToken.None)); // no such remote: false, no throw
    }

    [Fact]
    public async Task Create_makes_a_local_tracking_branch_and_pushes_it_without_switching()
    {
        await SetUp();
        await new GitBranches(_git).CreateAsync(Clone, "origin", "PROJ-1-login", "dev", CancellationToken.None);

        Assert.Contains("PROJ-1-login", await Git(Remote, "branch", "--list", "PROJ-1-login"));
        Assert.Equal("origin/PROJ-1-login", (await Git(Clone, "rev-parse", "--abbrev-ref", "PROJ-1-login@{upstream}")).Trim());
        Assert.Equal("main", (await Git(Clone, "branch", "--show-current")).Trim());
        await Assert.ThrowsAsync<InvalidOperationException>(() => new GitBranches(_git).CreateAsync(Clone, "origin", "PROJ-1-login", "dev", CancellationToken.None));
    }

    [Fact]
    public async Task A_branch_made_here_first_can_be_switched_to_and_pushed_after()
    {
        await SetUp();
        var branches = new GitBranches(_git);
        await branches.CreateLocalAsync(Clone, "origin", "PROJ-4-fast", "dev", CancellationToken.None);
        Assert.Equal("", (await Git(Remote, "branch", "--list", "PROJ-4-fast")).Trim()); // not on the remote yet

        Assert.Null(await branches.SwitchAsync(Clone, "PROJ-4-fast", CancellationToken.None));
        await branches.PushAsync(Clone, "origin", "PROJ-4-fast", CancellationToken.None);
        Assert.Contains("PROJ-4-fast", await Git(Remote, "branch", "--list", "PROJ-4-fast"));
        Assert.Equal("origin/PROJ-4-fast", (await Git(Clone, "rev-parse", "--abbrev-ref", "PROJ-4-fast@{upstream}")).Trim());
    }

    [Fact]
    public async Task Switch_moves_a_clean_working_copy_to_the_new_branch()
    {
        await SetUp();
        var branches = new GitBranches(_git);
        await branches.CreateAsync(Clone, "origin", "PROJ-2-x", "dev", CancellationToken.None);

        Assert.Null(await branches.SwitchAsync(Clone, "PROJ-2-x", CancellationToken.None));
        Assert.Equal("PROJ-2-x", (await Git(Clone, "branch", "--show-current")).Trim());
    }

    [Fact]
    public async Task Switch_leaves_uncommitted_work_where_it_is()
    {
        await SetUp();
        var branches = new GitBranches(_git);
        await branches.CreateAsync(Clone, "origin", "PROJ-3-x", "dev", CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(Clone, "f.txt"), "changed");

        Assert.Equal("you have uncommitted changes", await branches.SwitchAsync(Clone, "PROJ-3-x", CancellationToken.None));
        Assert.Equal("main", (await Git(Clone, "branch", "--show-current")).Trim());
        Assert.Equal("changed", await File.ReadAllTextAsync(Path.Combine(Clone, "f.txt")));
    }

    /// <summary>Answers every command with "", except push, which throws the given exception.</summary>
    private sealed class PushFailsRunner(Exception pushFails) : IGitRunner
    {
        public List<string> Ran { get; } = [];
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            Ran.Add(string.Join(" ", args));
            return args[0] == "push" ? Task.FromException<string>(pushFails) : Task.FromResult("");
        }
    }

    [Fact]
    public async Task Create_removes_the_local_branch_when_the_push_fails()
    {
        var runner = new PushFailsRunner(new InvalidOperationException("rejected"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new GitBranches(runner).CreateAsync("repo", "origin", "PROJ-1-x", "dev", CancellationToken.None));
        Assert.Contains("branch -D PROJ-1-x", runner.Ran);
    }

    [Fact]
    public async Task Create_keeps_the_local_branch_when_the_push_timed_out()
    {
        // The push may have reached the remote: removing the local branch would leave the remote one orphaned.
        var runner = new PushFailsRunner(new TimeoutException("git timed out after 60 s: push"));
        await Assert.ThrowsAsync<TimeoutException>(() => new GitBranches(runner).CreateAsync("repo", "origin", "PROJ-1-x", "dev", CancellationToken.None));
        Assert.DoesNotContain("branch -D PROJ-1-x", runner.Ran);
    }

    [Fact]
    public async Task Runner_time_limit_is_a_timeout_not_a_cancel()
    {
        var slow = new ProcessGitRunner(timeout: TimeSpan.FromMilliseconds(500));
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => slow.RunAsync(_root, ["-c", "alias.slow=!sleep 20", "slow"], CancellationToken.None));
        Assert.Equal("git timed out after 0.5 s: -c alias.slow=!sleep 20 slow", ex.Message);

        // The caller cancelling is still a cancel.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var patient = new ProcessGitRunner(timeout: TimeSpan.FromSeconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => patient.RunAsync(_root, ["-c", "alias.slow=!sleep 20", "slow"], cts.Token));
    }

    [Fact]
    public void TimedOut_names_the_program_and_the_first_arguments() =>
        Assert.Equal("gh timed out after 60 s: pr list --state open …",
            ProcessGitRunner.TimedOut("gh", ["pr", "list", "--state", "open", "--json", "number"], TimeSpan.FromSeconds(60)));
}
