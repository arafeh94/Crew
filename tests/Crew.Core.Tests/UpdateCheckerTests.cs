using Crew.Core.Git;
using Crew.Core.Updates;

namespace Crew.Core.Tests;

public class UpdateCheckerTests
{
    /// <summary>Answers git by its first three, two or one arguments; records every call.</summary>
    private sealed class FakeGit(Dictionary<string, string> answers) : IGitRunner
    {
        public readonly List<IReadOnlyList<string>> Calls = [];
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            Calls.Add(args);
            foreach (var n in new[] { 3, 2, 1 })
                if (answers.TryGetValue(string.Join(' ', args.Take(n)), out var a)) return Task.FromResult(a);
            return Task.FromResult("");
        }
    }

    private static string Repo() => Directory.CreateTempSubdirectory("crew-upd").FullName;

    private static Dictionary<string, string> Clean(string behind = "3") => new()
    {
        ["rev-parse origin/main"] = "abc123\n",
        ["rev-list --count"] = behind + "\n",
        ["log"] = "Pull Requests: side panel\n",
        ["rev-parse --abbrev-ref"] = "main\n",
        ["status"] = "",
        ["rev-list --count origin/main..HEAD"] = "0",
    };

    [Fact] public async Task Counts_new_commits_on_main_and_only_fetches()
    {
        var answers = Clean();
        var git = new FakeGit(answers);
        var s = await new UpdateChecker(git).CheckAsync(new UpdateSource(Repo(), "old1"), CancellationToken.None);
        Assert.Equal(new UpdateStatus(3, "abc123", "Pull Requests: side panel", null), s);
        Assert.True(s.Ready);
        Assert.Equal(["fetch", "--quiet", "origin", "main"], git.Calls[0]);
        Assert.Contains(git.Calls, c => c.SequenceEqual(["rev-list", "--count", "old1..origin/main"]));
        Assert.DoesNotContain(git.Calls, c => c[0] is "pull" or "merge" or "checkout" or "reset");
    }

    [Fact] public async Task Up_to_date_is_not_ready()
    {
        var s = await new UpdateChecker(new FakeGit(Clean("0"))).CheckAsync(new UpdateSource(Repo(), "abc123"), CancellationToken.None);
        Assert.False(s.Ready);
        Assert.Null(s.Blocker);
    }

    [Fact] public async Task Another_branch_or_local_changes_block_the_update()
    {
        var branch = Clean(); branch["rev-parse --abbrev-ref"] = "feature/x\n";
        var s = await new UpdateChecker(new FakeGit(branch)).CheckAsync(new UpdateSource(Repo(), "old1"), CancellationToken.None);
        Assert.Equal("Crew's folder is on feature/x, not main.", s.Blocker);
        Assert.False(s.Ready);

        var dirty = Clean(); dirty["status"] = " M README.md\n";
        Assert.Equal("Crew's folder has local changes.", (await new UpdateChecker(new FakeGit(dirty)).CheckAsync(new UpdateSource(Repo(), "old1"), CancellationToken.None)).Blocker);
    }

    [Fact] public void Unpushed_commits_on_main_block_the_update()
    {
        Assert.Equal("Crew's folder has 2 commits on main that aren't on GitHub.", UpdateChecker.Blocker("main", false, 2));
        Assert.Null(UpdateChecker.Blocker("main", false, 0));
    }

    [Fact] public void Source_file_is_read_and_a_broken_one_is_ignored()
    {
        var dir = Repo();
        var path = Path.Combine(dir, "source.json");
        Assert.Null(UpdateSource.Load(path));
        File.WriteAllText(path, """{ "repo": "C:\\code\\Crew", "commit": "abc" }""");
        Assert.Equal(new UpdateSource(@"C:\code\Crew", "abc"), UpdateSource.Load(path));
        File.WriteAllText(path, "{ not json");
        Assert.Null(UpdateSource.Load(path));
    }

    [Fact] public async Task A_missing_folder_fails_without_running_git()
    {
        var git = new FakeGit(Clean());
        await Assert.ThrowsAsync<InvalidOperationException>(() => new UpdateChecker(git).CheckAsync(new UpdateSource(@"C:\nope\crew-gone", "a"), CancellationToken.None));
        Assert.Empty(git.Calls);
    }
}
