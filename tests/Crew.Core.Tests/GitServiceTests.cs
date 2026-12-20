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
    public async Task Recent_facts_for_many_issues_in_one_pass()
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

        var counting = new CountingRunner(_git);
        var facts = await new GitService(counting).RecentFactsAsync([_repo], ["main", "dev"], ["PROJ-24", "PROJ-7", "PROJ-9"], 30,
            DateTimeOffset.UtcNow, CancellationToken.None);

        var login = facts["PROJ-24"];
        var branch = Assert.Single(login.Branches);
        Assert.Equal(("feature/PROJ-24-login", "main"), (branch.Name, Assert.Single(branch.Into)));
        Assert.Contains(login.Commits, c => c.Subject == "PROJ-24 add login" && c.Targets.SequenceEqual(["main"]));
        Assert.DoesNotContain(login.Commits, c => c.Subject.Contains("PROJ-240"));

        var search = facts["PROJ-7"];
        Assert.False(Assert.Single(search.Branches).Merged);
        var commit = Assert.Single(search.Commits);
        Assert.Equal(("proj-7: search box", "Sam Astor", false), (commit.Subject, commit.Author, commit.Merged));

        Assert.False(facts["PROJ-9"].Any);
        // refs, log, and for the one base that exists: its merged branches and its commits; however many issues.
        Assert.Equal(4, counting.Count);
    }

    [Fact]
    public async Task Conflicts_of_a_branch_with_its_base_without_touching_the_repo()
    {
        await Git("init", "-q", "-b", "dev");
        await File.WriteAllTextAsync(Path.Combine(_repo, "nav.ts"), "a\nmenu: bank\nz\n");
        await File.WriteAllTextAsync(Path.Combine(_repo, "other.ts"), "1\n2\n");
        await Git("add", ".");
        await Git("-c", "user.name=S", "-c", "user.email=s@e.com", "commit", "-q", "-m", "start");
        await Git("checkout", "-q", "-b", "feat/bank");
        await File.WriteAllTextAsync(Path.Combine(_repo, "nav.ts"), "a\nmenu: gamification\nz\n");
        await File.WriteAllTextAsync(Path.Combine(_repo, "other.ts"), "1\n2\n3\n"); // merges cleanly
        await Git("-c", "user.name=S", "-c", "user.email=s@e.com", "commit", "-q", "-am", "branch");
        await Git("checkout", "-q", "dev");
        await File.WriteAllTextAsync(Path.Combine(_repo, "nav.ts"), "a\nmenu: my bank\nz\n");
        await Git("-c", "user.name=S", "-c", "user.email=s@e.com", "commit", "-q", "-am", "dev");
        var diff = new GitDiffService(_git);

        var conflict = Assert.Single(await diff.ConflictsAsync(_repo, "dev", "feat/bank", CancellationToken.None));

        Assert.Equal(("nav.ts", 1), (conflict.Path, conflict.Spots));
        Assert.Equal("a\nmenu: my bank\nz\n", conflict.Ours);
        Assert.Equal("a\nmenu: gamification\nz\n", conflict.Theirs);
        // What both changed: line 2 on each side, "menu: bank" when the branch left dev.
        var spot = Assert.Single(conflict.At);
        Assert.Equal((2, 1, 2, 1), (spot.OursLine, spot.OursCount, spot.TheirsLine, spot.TheirsCount));
        Assert.Equal(["menu: bank"], spot.Before);
        var start = (await _git.RunAsync(_repo, ["rev-parse", "--short", "dev~1"], CancellationToken.None)).Trim();
        Assert.StartsWith(start, conflict.Ancestor);
        // Read only: still on dev, the folder as it was.
        Assert.Equal("dev", (await _git.RunAsync(_repo, ["branch", "--show-current"], CancellationToken.None)).Trim());
        Assert.Equal("", (await _git.RunAsync(_repo, ["status", "--porcelain"], CancellationToken.None)).Trim());
        Assert.Empty(await diff.ConflictsAsync(_repo, "feat/bank", "feat/bank~1", CancellationToken.None)); // no conflict: none
    }

    [Fact]
    public void Conflict_markers_split_into_both_sides_without_the_ancestor()
    {
        var text = "top\n<<<<<<< dev\nmine\n||||||| base\nold\n=======\ntheirs\nmore\n>>>>>>> feat\nend";
        Assert.Equal(("top\nmine\nend", "top\ntheirs\nmore\nend", 1), GitDiffService.SplitConflicts(text));
        Assert.Equal(("<<<<<<<< not a marker", "<<<<<<<< not a marker", 0), GitDiffService.SplitConflicts("<<<<<<<< not a marker"));
    }

    [Fact]
    public void Each_conflict_keeps_where_it_is_on_each_side_and_the_ancestors_lines()
    {
        // As in INSTRUCT-1243's pull request: dev added `attempts` beside `lockdownToken`, the branch took `lockdownToken` out.
        var text = string.Join('\n',
            "type Props = {",
            "<<<<<<< refs/remotes/origin/dev",
            "  attempts?: Attempt[];",
            "  lockdownToken?: string | null;",
            "||||||| 4b57acb0f",
            "  lockdownToken?: string | null;",
            "=======",
            ">>>>>>> refs/crew/pr/958",
            "};",
            "<<<<<<< refs/remotes/origin/dev",
            "  attempts = [],",
            "||||||| 4b57acb0f",
            "=======",
            "  token,",
            ">>>>>>> refs/crew/pr/958",
            "end");

        var s = GitDiffService.SplitConflictsAt(text);

        Assert.Equal("type Props = {\n  attempts?: Attempt[];\n  lockdownToken?: string | null;\n};\n  attempts = [],\nend", s.Ours);
        Assert.Equal("type Props = {\n};\n  token,\nend", s.Theirs);
        Assert.Equal("4b57acb0f", s.Ancestor);
        Assert.Equal(2, s.Spots.Count);
        Assert.Equal((2, 2, 2, 0), (s.Spots[0].OursLine, s.Spots[0].OursCount, s.Spots[0].TheirsLine, s.Spots[0].TheirsCount));
        Assert.Equal(["  lockdownToken?: string | null;"], s.Spots[0].Before);
        Assert.Equal((5, 1, 3, 1), (s.Spots[1].OursLine, s.Spots[1].OursCount, s.Spots[1].TheirsLine, s.Spots[1].TheirsCount));
        Assert.Equal([], s.Spots[1].Before); // nothing there before: both added lines

        // What each side did: dev added `attempts` (line 2) and kept `lockdownToken`; the branch took it out.
        var file = new ConflictFile("NewQuizForm.tsx", s.Spots.Count, s.Ours, s.Theirs) { At = s.Spots, Ancestor = s.Ancestor };
        var changes = file.Changes();
        Assert.Equal(2, changes.Count);
        var (_, dev, pr) = changes[0];
        Assert.Equal((2, 2), (dev.Line, pr.Line));
        Assert.Equal([2], dev.Added);
        Assert.Empty(dev.Removed);
        Assert.Empty(pr.Added);
        Assert.Equal([0], pr.Removed);
        // Both added: each side's new line, at its own line number.
        Assert.Equal([5], changes[1].Ours.Added);
        Assert.Equal([3], changes[1].Theirs.Added);
    }

    [Fact]
    public void A_conflict_without_the_ancestors_part_has_no_before()
    {
        var s = GitDiffService.SplitConflictsAt("<<<<<<< dev\nmine\n=======\ntheirs\n>>>>>>> feat");
        var spot = Assert.Single(s.Spots);
        Assert.Null(spot.Before);
        Assert.Null(s.Ancestor);
    }

    [Fact]
    public void A_sides_change_to_the_ancestors_lines_is_what_it_added_and_what_it_took_out()
    {
        string[] before = ["  lockdownToken?: string | null;"];
        // dev: two new lines above the one it kept.
        var dev = ConflictSpot.Change(before, ["  /** attempts */", "  attempts?: Attempt[];", "  lockdownToken?: string | null;"]);
        Assert.Equal([0, 1], dev.Added);
        Assert.Empty(dev.Removed);
        // The pull request: took it out.
        var pr = ConflictSpot.Change(before, []);
        Assert.Empty(pr.Added);
        Assert.Equal([0], pr.Removed);
        // A changed line is the old one out and the new one in; a carriage return doesn't count.
        var changed = ConflictSpot.Change(["a\r", "b", "c"], ["a", "B", "c"]);
        Assert.Equal([1], changed.Added);
        Assert.Equal([1], changed.Removed);
    }

    [Theory]
    [InlineData("conflicts with dev", "Conflicts")]
    [InlineData("draft", "Draft")]
    [InlineData("needs approval", "Needs approval")]
    [InlineData("changes requested", "Changes requested")]
    [InlineData("GitHub is still checking it", "Checking…")]
    [InlineData("merged", "Merged")]
    [InlineData("GitHub won't merge it now", "Can't merge")]
    public void A_merge_blocker_in_a_word_or_two(string blocker, string label) => Assert.Equal(label, PrDetails.BlockerLabel(blocker));

    [Fact]
    public async Task Recent_facts_dont_call_a_branch_with_nothing_of_its_own_merged()
    {
        // A branch just made from the base has its tip in the base too: it isn't merged work (AI suggested actions
        // read it as "merged into dev" and proposed In Review for an issue whose branch was empty).
        await Git("init", "-q", "-b", "main");
        await Commit("initial");
        await Git("branch", "feature/PROJ-31-new");

        var facts = await new GitService(_git).RecentFactsAsync([_repo], ["main"], ["PROJ-31"], 30, DateTimeOffset.UtcNow, CancellationToken.None);

        var branch = Assert.Single(facts["PROJ-31"].Branches);
        Assert.False(branch.Merged);
        Assert.Contains("not merged yet", facts["PROJ-31"].ForPrompt(DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Init_makes_a_repo_with_one_empty_commit_and_adds_none_of_the_files()
    {
        await File.WriteAllTextAsync(Path.Combine(_repo, "notes.txt"), "mine\n");
        var git = new CountingGit(new AsSam(_git));
        await new GitService(git).InitAsync(_repo, CancellationToken.None);

        Assert.True(Directory.Exists(Path.Combine(_repo, ".git")));
        Assert.Equal("Initial commit", (await _git.RunAsync(_repo, ["log", "--format=%s"], CancellationToken.None)).Trim()); // one commit
        Assert.Equal("", (await _git.RunAsync(_repo, ["show", "--format=", "--name-only", "HEAD"], CancellationToken.None)).Trim()); // empty
        Assert.Equal("?? notes.txt", (await _git.RunAsync(_repo, ["status", "--porcelain"], CancellationToken.None)).Trim()); // still untracked
        Assert.DoesNotContain(git.Commands, c => c.StartsWith("add", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Init_leaves_a_folder_that_already_is_a_repo_alone()
    {
        await Git("init", "-q", "-b", "main");
        await Commit("initial");
        var git = new CountingGit(_git);
        await new GitService(git).InitAsync(_repo, CancellationToken.None);
        Assert.Empty(git.Commands);
        Assert.Equal("initial", (await _git.RunAsync(_repo, ["log", "--format=%s"], CancellationToken.None)).Trim());
    }

    /// <summary>Real git with a committer named for this call only (the PC's own git identity isn't needed).</summary>
    private sealed class AsSam(IGitRunner inner) : IGitRunner
    {
        private static readonly Dictionary<string, string> Sam = new()
        {
            ["GIT_AUTHOR_NAME"] = "Sam Astor", ["GIT_AUTHOR_EMAIL"] = "sam@example.com",
            ["GIT_COMMITTER_NAME"] = "Sam Astor", ["GIT_COMMITTER_EMAIL"] = "sam@example.com",
        };
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) => inner.RunAsync(repo, args, Sam, ct);
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env, CancellationToken ct) => inner.RunAsync(repo, args, Sam, ct);
    }

    private sealed class CountingRunner(IGitRunner inner) : IGitRunner
    {
        public int Count;
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) { Count++; return inner.RunAsync(repo, args, ct); }
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env, CancellationToken ct) { Count++; return inner.RunAsync(repo, args, env, ct); }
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
        Assert.All(done.Commits, c => Assert.True(c.Merged));
        Assert.DoesNotContain(done.Commits, c => c.Subject.Contains("PROJ-240"));
        Assert.Equal("Merged into main", done.Headline());
        Assert.Contains("MERGED into main", done.ForPrompt(DateTimeOffset.UtcNow));

        var open = await service.FactsAsync([_repo], "PROJ-7", CancellationToken.None);
        Assert.False(Assert.Single(open.Branches).Merged);
        Assert.False(Assert.Single(open.Commits).Merged);
        Assert.Equal("On 1 branch, not merged yet", open.Headline());

        var none = await service.FactsAsync([_repo], "PROJ-99", CancellationToken.None);
        Assert.False(none.Any);
    }

    [Fact]
    public async Task MergedIntoDev_ButNotMain_SaysSo()
    {
        await Git("init", "-q", "-b", "main");
        await Commit("initial");
        await Git("checkout", "-q", "-b", "dev");
        await Git("checkout", "-q", "-b", "PROJ-5-admin-grades");
        await Commit("PROJ-5: admin gradebook");
        await Git("checkout", "-q", "dev");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "merge", "-q", "--no-ff", "-m", "Merge pull request #844", "PROJ-5-admin-grades");
        await Git("checkout", "-q", "main");

        var facts = await new GitService(_git).FactsAsync([_repo], "PROJ-5", CancellationToken.None, ["app", "uat", "dev"]);
        var branch = Assert.Single(facts.Branches);
        Assert.True(branch.Merged);
        Assert.Equal(["dev"], branch.Into);
        Assert.Equal("merged into dev", branch.State);
        Assert.Equal("Merged into dev", facts.Headline());
        Assert.Contains("MERGED into dev", facts.ForPrompt(DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task BranchJustMadeFromDev_IsNotMerged_UntilItIs()
    {
        await Git("init", "-q", "-b", "dev");
        await Commit("initial");
        await Commit("small change (#868)");
        await Git("branch", "PROJ-9-hide-deleted-users"); // made from dev, nothing of its own yet: its tip is in dev

        var fresh = await new GitService(_git).FactsAsync([_repo], "PROJ-9", CancellationToken.None, ["dev"]);
        Assert.Empty(Assert.Single(fresh.Branches).Into);

        await Git("checkout", "-q", "PROJ-9-hide-deleted-users");
        await Commit("hide deleted users"); // its first commit doesn't name the key
        var open = await new GitService(_git).FactsAsync([_repo], "PROJ-9", CancellationToken.None, ["dev"]);
        Assert.Empty(Assert.Single(open.Branches).Into);

        await Git("checkout", "-q", "dev");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "merge", "-q", "--no-ff", "-m", "Merge branch 'PROJ-9-hide-deleted-users' into dev", "PROJ-9-hide-deleted-users");
        var merged = await new GitService(_git).FactsAsync([_repo], "PROJ-9", CancellationToken.None, ["dev"]);
        Assert.Equal(["dev"], Assert.Single(merged.Branches).Into);
    }

    [Fact]
    public async Task A_branch_names_who_started_it_before_and_after_a_merge()
    {
        async Task CommitAs(string who, string message)
        {
            await File.AppendAllTextAsync(Path.Combine(_repo, "f.txt"), message + "\n");
            await Git("add", "f.txt");
            await Git("-c", $"user.name={who}", "-c", "user.email=x@example.com", "commit", "-q", "-m", message);
        }
        await Git("init", "-q", "-b", "dev");
        await Commit("initial"); // Sam Astor's: dev's own, never the branch's
        await Git("checkout", "-q", "-b", "feature/PROJ-9-default-ai");
        var empty = await new GitService(_git).FactsAsync([_repo], "PROJ-9", CancellationToken.None, ["dev"]);
        Assert.Null(Assert.Single(empty.Branches).Author); // nothing of its own yet

        await CommitAs("Layla Ham", "PROJ-9 default AI model");
        await CommitAs("Said Asf", "PROJ-9 review fixes");
        var open = await new GitService(_git).FactsAsync([_repo], "PROJ-9", CancellationToken.None, ["dev"]);
        Assert.Equal("Layla Ham", Assert.Single(open.Branches).Author); // the first commit's, not the latest

        // Merged with a merge commit: its commits are dev's now; the oldest commit naming the issue says who.
        await Git("checkout", "-q", "dev");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "merge", "-q", "--no-ff", "-m", "Merge branch 'feature/PROJ-9-default-ai' into dev", "feature/PROJ-9-default-ai");
        var merged = await new GitService(_git).FactsAsync([_repo], "PROJ-9", CancellationToken.None, ["dev"]);
        var branch = Assert.Single(merged.Branches);
        Assert.Equal(["dev"], branch.Into);
        Assert.Equal("Layla Ham", branch.Author);
    }

    [Fact]
    public async Task SquashMergedIntoDev_CountsAsMerged()
    {
        await Git("init", "-q", "-b", "main");
        await Commit("initial");
        await Git("checkout", "-q", "-b", "dev");
        await Git("checkout", "-q", "-b", "PROJ-6-x");
        await Commit("PROJ-6: thing");
        await Git("checkout", "-q", "dev");
        await Git("merge", "-q", "--squash", "PROJ-6-x");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "commit", "-q", "-m", "Merge pull request #845 from org/PROJ-6-x");
        await Git("checkout", "-q", "main");

        await Git("tag", "v1.0", "dev"); // a release cut from dev, holding the squash commit
        await Git("tag", "v0.9", "main"); // older, without the work

        var facts = await new GitService(_git).FactsAsync([_repo], "PROJ-6", CancellationToken.None, ["dev"]);
        Assert.Equal(["dev"], Assert.Single(facts.Branches).Into);
        Assert.Equal(["v1.0"], facts.Branches[0].TagList);
        Assert.Contains("released in tag v1.0", facts.ForPrompt(DateTimeOffset.UtcNow));
        Assert.Equal("Merged into dev", facts.Headline());
    }

    [Fact]
    public async Task SquashOfSeveralCommitsWithMergesFromDev_CountsAsMerged()
    {
        await Git("init", "-q", "-b", "main");
        await Commit("initial");
        await Git("checkout", "-q", "-b", "dev");
        await Git("checkout", "-q", "-b", "PROJ-8-image");
        await Commit("PROJ-8: subject image");
        await Git("checkout", "-q", "dev");
        await File.WriteAllTextAsync(Path.Combine(_repo, "other.txt"), "someone else's work\n");
        await Git("add", "other.txt");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "commit", "-q", "-m", "other work");
        await Git("checkout", "-q", "PROJ-8-image");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "merge", "-q", "--no-ff", "-m", "Merge origin/dev into PROJ-8-image", "dev");
        await Commit("PROJ-8: background image");
        await Git("checkout", "-q", "dev");
        await Git("merge", "-q", "--squash", "PROJ-8-image");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "commit", "-q", "-m", "Subject image (#846)");
        await Git("checkout", "-q", "main");

        var facts = await new GitService(_git).FactsAsync([_repo], "PROJ-8", CancellationToken.None, ["dev"]);
        Assert.Equal(["dev"], Assert.Single(facts.Branches).Into);
        Assert.Equal("Merged into dev", facts.Headline());
    }

    [Fact]
    public async Task A_read_with_no_branch_moved_runs_one_command_and_a_commit_reads_again()
    {
        await Git("init", "-q", "-b", "main");
        await Commit("initial");
        await Git("checkout", "-q", "-b", "dev");
        await Git("checkout", "-q", "-b", "PROJ-3-x");
        await Commit("PROJ-3: first");
        var git = new CountingGit(_git);
        var service = new GitService(git);

        var first = await service.FactsAsync([_repo], "PROJ-3", CancellationToken.None, ["dev"]);
        git.Commands.Clear();
        var again = await service.FactsAsync([_repo], "PROJ-3", CancellationToken.None, ["dev"]);
        Assert.Single(git.Commands); // the branch list, nothing else
        Assert.Equal(first.Commits.Select(c => c.Hash), again.Commits.Select(c => c.Hash));
        Assert.Empty(again.Branches[0].Into);

        await Commit("PROJ-3: second"); // the branch moved
        var moved = await service.FactsAsync([_repo], "PROJ-3", CancellationToken.None, ["dev"]);
        Assert.Equal(2, moved.Commits.Count);
    }

    [Fact]
    public async Task A_branch_merged_into_dev_stays_merged_as_dev_moves_on_without_checking_again()
    {
        await Git("init", "-q", "-b", "main");
        await Commit("initial");
        await Git("checkout", "-q", "-b", "dev");
        await Git("checkout", "-q", "-b", "PROJ-4-x");
        await Commit("PROJ-4: thing");
        await Git("checkout", "-q", "dev");
        await Git("merge", "-q", "--squash", "PROJ-4-x");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "commit", "-q", "-m", "Squashed (#900)"); // names no key: only the change check finds it
        var git = new CountingGit(_git);
        var service = new GitService(git);
        Assert.Equal(["dev"], (await service.FactsAsync([_repo], "PROJ-4", CancellationToken.None, ["dev"])).Branches.Single().Into);

        await File.WriteAllTextAsync(Path.Combine(_repo, "later.txt"), "later work\n"); // dev moves on
        await Git("add", "later.txt");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "commit", "-q", "-m", "later work");
        git.Commands.Clear();
        Assert.Equal(["dev"], (await service.FactsAsync([_repo], "PROJ-4", CancellationToken.None, ["dev"])).Branches.Single().Into);
        Assert.DoesNotContain(git.Commands, a => a.StartsWith("cherry") || a.StartsWith("merge-tree") || a.StartsWith("commit-tree"));
    }

    [Fact]
    public async Task Check_ReportsNonRepo()
    {
        var service = new GitService(_git);
        Assert.NotNull(await service.CheckAsync(Path.Combine(_repo, "missing"), CancellationToken.None));
        Assert.NotNull(await service.CheckAsync(_repo, CancellationToken.None)); // empty folder, not a repo
    }

    /// <summary>Git in "slow" repos waits until released; in any other it answers at once with nothing.</summary>
    private sealed class HeldGit : IGitRunner
    {
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Held;
        public async Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            if (repo.StartsWith("slow", StringComparison.Ordinal)) { Interlocked.Increment(ref Held); await Release.Task.WaitAsync(ct); }
            return "";
        }
    }

    [Fact]
    public async Task UrgentReads_DoNotWaitBehindTheBoardsReads()
    {
        var git = new HeldGit();
        var service = new GitService(git);
        // The board's poll: enough issues to fill every background slot (each starts with one command), all stuck.
        var board = Enumerable.Range(1, GitService.Parallel + 2).Select(n => service.FactsAsync(["slow" + n], $"PROJ-{n}", CancellationToken.None)).ToList();
        for (var i = 0; i < 100 && Volatile.Read(ref git.Held) < GitService.Parallel; i++) await Task.Delay(10);
        Assert.Equal(GitService.Parallel, Volatile.Read(ref git.Held));

        // An issue tab opening reads in its own lane and finishes while the board's reads are still stuck.
        var tab = service.FactsAsync(["fast"], "PROJ-99", CancellationToken.None, urgent: true);
        Assert.Same(tab, await Task.WhenAny(tab, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.Equal("PROJ-99", (await tab).IssueKey);
        Assert.All(board, t => Assert.False(t.IsCompleted));

        git.Release.SetResult();
        await Task.WhenAll(board);
    }

    /// <summary>Real git, counting each command it runs.</summary>
    private sealed class CountingGit(IGitRunner inner) : IGitRunner
    {
        public readonly System.Collections.Concurrent.ConcurrentBag<string> Commands = [];
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) => RunAsync(repo, args, null, ct);

        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env, CancellationToken ct)
        {
            Commands.Add(string.Join(' ', args));
            return inner.RunAsync(repo, args, env, ct);
        }
    }

    [Fact]
    public async Task SquashVerdict_IsRememberedByCommit_AndBaseBranchesNeedNoRevParse()
    {
        await Git("init", "-q", "-b", "main");
        await Commit("initial");
        await Git("checkout", "-q", "-b", "dev");
        await Git("checkout", "-q", "-b", "PROJ-7-y");
        await Commit("PROJ-7: thing");
        await Git("checkout", "-q", "dev");
        await Git("merge", "-q", "--squash", "PROJ-7-y");
        await Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "commit", "-q", "-m", "Merge pull request #846 from org/PROJ-7-y");

        var git = new CountingGit(_git);
        var service = new GitService(git);
        var first = await service.FactsAsync([_repo], "PROJ-7", CancellationToken.None, ["dev"]);
        Assert.Equal(["dev"], Assert.Single(first.Branches).Into);
        Assert.Contains(git.Commands, c => c.StartsWith("cherry", StringComparison.Ordinal));
        Assert.DoesNotContain(git.Commands, c => c.StartsWith("rev-parse --verify", StringComparison.Ordinal));

        git.Commands.Clear();
        var again = await service.FactsAsync([_repo], "PROJ-7", CancellationToken.None, ["dev"]);
        Assert.Equal(["dev"], Assert.Single(again.Branches).Into);
        Assert.DoesNotContain(git.Commands, c => c.StartsWith("cherry", StringComparison.Ordinal) || c.Contains("commit-tree", StringComparison.Ordinal)
            || c.StartsWith("merge-tree", StringComparison.Ordinal) || c.StartsWith("merge-base", StringComparison.Ordinal));

        // A new commit on the branch is a new pair: checked again, with the squash and trial merge (which make
        // objects) written to Crew's scratch folder, not the repo.
        await Git("checkout", "-q", "PROJ-7-y");
        await Commit("PROJ-7: more");
        var objectsBefore = await _git.RunAsync(_repo, ["count-objects"], CancellationToken.None);
        git.Commands.Clear();
        var moved = await service.FactsAsync([_repo], "PROJ-7", CancellationToken.None, ["dev"]);
        Assert.Empty(Assert.Single(moved.Branches).Into);
        Assert.Contains(git.Commands, c => c.Contains("commit-tree", StringComparison.Ordinal));
        Assert.Contains(git.Commands, c => c.StartsWith("merge-tree", StringComparison.Ordinal));
        Assert.Equal(objectsBefore, await _git.RunAsync(_repo, ["count-objects"], CancellationToken.None));
    }
}
