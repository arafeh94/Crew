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
    public async Task Create_makes_a_local_tracking_branch_and_pushes_it_without_switching()
    {
        await SetUp();
        await new GitBranches(_git).CreateAsync(Clone, "origin", "PROJ-1-login", "dev", CancellationToken.None);

        Assert.Contains("PROJ-1-login", await Git(Remote, "branch", "--list", "PROJ-1-login"));
        Assert.Equal("origin/PROJ-1-login", (await Git(Clone, "rev-parse", "--abbrev-ref", "PROJ-1-login@{upstream}")).Trim());
        Assert.Equal("main", (await Git(Clone, "branch", "--show-current")).Trim());
        await Assert.ThrowsAsync<InvalidOperationException>(() => new GitBranches(_git).CreateAsync(Clone, "origin", "PROJ-1-login", "dev", CancellationToken.None));
    }
}
