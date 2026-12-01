using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>Runs real git on a throwaway repo: a merged branch, an open branch, and a look-alike key that must not match.</summary>
public class GitServiceTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "crew-git-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ProcessGitRunner _git = new();

    public GitServiceTests() => Directory.CreateDirectory(_repo);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_repo, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_repo, true);
        }
        catch (IOException) { }
    }

    private Task Git(params string[] args) => _git.RunAsync(_repo, args, CancellationToken.None);

    private async Task Commit(string message)
    {
        await File.AppendAllTextAsync(Path.Combine(_repo, "f.txt"), message + "\n");
        await Git("add", "f.txt");
        await Git("-c", "user.name=Sam Astor", "-c", "user.email=sam@example.com", "commit", "-q", "-m", message);
    }

    [Fact]
    public async Task FindsBranchesAndCommits_AndWhatIsMerged()
    {
        await Git("init", "-q", "-b", "main");
        await Commit("initial");
        await Git("checkout", "-q", "-b", "feature/PROJ-24-login");
        await Commit("PROJ-24 add login");
        await Git("checkout", "-q", "main");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "merge", "-q", "--no-ff", "-m", "Merge PROJ-24", "feature/PROJ-24-login");
        await Git("checkout", "-q", "-b", "PROJ-7-search");
        await Commit("proj-7: search box");
        await Commit("PROJ-240 unrelated"); // must not count for PROJ-24
        await Git("checkout", "-q", "main");

        var service = new GitService(_git);
        Assert.Null(await service.CheckAsync(_repo, CancellationToken.None));

        var done = await service.FactsAsync([_repo], "proj-24", CancellationToken.None);
        Assert.Empty(done.Errors);
        var branch = Assert.Single(done.Branches);
        Assert.Equal("feature/PROJ-24-login", branch.Name);
        Assert.True(branch.Merged);
        Assert.All(done.Commits, c => Assert.True(c.OnMain));
        Assert.DoesNotContain(done.Commits, c => c.Subject.Contains("PROJ-240"));
        Assert.Equal("Merged into main", done.Headline());
        Assert.Contains("MERGED into main", done.ForPrompt(DateTimeOffset.UtcNow));

        var open = await service.FactsAsync([_repo], "PROJ-7", CancellationToken.None);
        Assert.False(Assert.Single(open.Branches).Merged);
        Assert.False(Assert.Single(open.Commits).OnMain);
        Assert.Equal("On 1 branch, not merged yet", open.Headline());

        var none = await service.FactsAsync([_repo], "PROJ-99", CancellationToken.None);
        Assert.False(none.Any);
    }

    [Fact]
    public async Task Check_ReportsNonRepo()
    {
        var service = new GitService(_git);
        Assert.NotNull(await service.CheckAsync(Path.Combine(_repo, "missing"), CancellationToken.None));
        Assert.NotNull(await service.CheckAsync(_repo, CancellationToken.None)); // empty folder, not a repo
    }
}
