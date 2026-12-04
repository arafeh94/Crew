using Crew.Core.Git;

namespace Crew.Core.Tests;

public class GitDiffRowsTests
{
    [Fact]
    public void Pairs_removed_and_added_lines_and_numbers_both_sides()
    {
        var diff = string.Join('\n',
            "diff --git a/f.py b/f.py",
            "--- a/f.py",
            "+++ b/f.py",
            "@@ -1,4 +1,5 @@",
            " import a",
            "-import b",
            "+import c",
            "+import d",
            " x = 1",
            "-y = 2",
            "\\ No newline at end of file");
        var rows = GitDiffService.Rows(diff);
        Assert.Equal(5, rows.Count);
        Assert.Equal(new DiffRow(1, "import a", 1, "import a", DiffKind.Same), rows[0]);
        Assert.Equal(new DiffRow(2, "import b", 2, "import c", DiffKind.Changed), rows[1]);
        Assert.Equal(new DiffRow(null, null, 3, "import d", DiffKind.Added), rows[2]);
        Assert.Equal(new DiffRow(3, "x = 1", 4, "x = 1", DiffKind.Same), rows[3]);
        Assert.Equal(new DiffRow(4, "y = 2", null, null, DiffKind.Removed), rows[4]);
        Assert.Equal(2, GitDiffService.Differences(rows));
    }

    [Fact]
    public void Sides_give_back_each_versions_whole_text()
    {
        var rows = GitDiffService.Rows(string.Join("\n",
            "diff --git a/f.py b/f.py", "--- a/f.py", "+++ b/f.py", "@@ -1,5 +1,5 @@",
            " def a():", "-    return 1", "+    return 2", "+", " ", " x = 1", "-y = 2", ""));
        var (old, now) = GitDiffService.Sides(rows);
        Assert.Equal("def a():\n    return 1\n\nx = 1\ny = 2", old);
        Assert.Equal("def a():\n    return 2\n\n\nx = 1", now);
    }

    [Fact]
    public void Sides_of_an_added_file_have_nothing_on_the_left()
    {
        var (old, now) = GitDiffService.Sides([new DiffRow(null, null, 1, "", DiffKind.Added), new DiffRow(null, null, 2, "b", DiffKind.Added)]);
        Assert.Equal("", old);
        Assert.Equal("\nb", now); // a first line that's blank is kept
    }

    [Fact]
    public void A_blank_unchanged_line_without_its_space_still_counts()
    {
        // git with diff.suppressBlankEmpty=true writes a blank unchanged line as "" instead of " ".
        var diff = string.Join('\n',
            "@@ -1,4 +1,4 @@",
            " a",
            "",
            "-b",
            "+B",
            " c",
            "");
        var rows = GitDiffService.Rows(diff);
        Assert.Equal(4, rows.Count);
        Assert.Equal(new DiffRow(2, "", 2, "", DiffKind.Same), rows[1]);
        Assert.Equal(new DiffRow(3, "b", 3, "B", DiffKind.Changed), rows[2]);
        Assert.Equal(new DiffRow(4, "c", 4, "c", DiffKind.Same), rows[3]);
        Assert.False(((DiffRows)rows).Truncated);
    }

    [Fact]
    public void A_file_over_the_limit_is_cut_and_says_so()
    {
        static string Hunk(int n) => $"@@ -1,{n} +1,{n} @@\n" + string.Concat(Enumerable.Range(1, n).Select(i => $" line {i}\n"));
        var cut = (DiffRows)GitDiffService.Rows(Hunk(GitDiffService.MaxRows + 50));
        Assert.True(cut.Truncated);
        Assert.True(cut.Count <= GitDiffService.MaxRows + 1);
        Assert.False(((DiffRows)GitDiffService.Rows(Hunk(GitDiffService.MaxRows))).Truncated);
        Assert.False(((DiffRows)GitDiffService.Rows(Hunk(GitDiffService.MaxRows + 1))).Truncated); // ends right at the cut
    }
}

/// <summary>Real git on a throwaway repo: a branch off dev that edits, adds and renames files.</summary>
public class GitDiffServiceTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "crew-diff-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ProcessGitRunner _git = new();

    public GitDiffServiceTests() => Directory.CreateDirectory(_repo);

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
    private Task Commit(string m) => Git("-c", "user.name=Sam", "-c", "user.email=s@e.com", "commit", "-q", "-m", m);
    private Task Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_repo, path))!);
        return File.WriteAllTextAsync(Path.Combine(_repo, path), text);
    }

    [Fact]
    public async Task Compares_the_branch_with_where_it_left_dev()
    {
        await Git("init", "-q", "-b", "main");
        await Write("app/a.py", "one\ntwo\nthree\n");
        await Write("old.txt", "same\ncontent\nhere\n");
        await Git("add", ".");
        await Commit("initial");
        await Git("checkout", "-q", "-b", "dev");
        await Git("checkout", "-q", "-b", "PROJ-3-thing");
        await Write("app/a.py", "one\n2\nthree\n");
        await Write("app/new.py", "hello\n");
        await Git("mv", "old.txt", "renamed.txt");
        await Git("add", ".");
        await Commit("PROJ-3 work");
        await Git("checkout", "-q", "dev");
        await Write("later.txt", "dev moved on\n"); // after the fork: not part of the branch's changes
        await Git("add", ".");
        await Commit("other");

        var service = new GitDiffService(_git);
        var range = await service.RangeAsync(_repo, "PROJ-3-thing", ["app", "dev"], CancellationToken.None);
        Assert.NotNull(range);
        Assert.Equal("dev", range.BaseName); // app doesn't exist; dev does

        var files = await service.FilesAsync(range, CancellationToken.None);
        Assert.Equal(["app/a.py", "app/new.py", "renamed.txt"], files.Select(f => f.Path));
        Assert.Equal('M', files[0].Status);
        Assert.Equal((1, 1), (files[0].Added, files[0].Removed));
        Assert.Equal('A', files[1].Status);
        Assert.Equal('R', files[2].Status);
        Assert.Equal("old.txt", files[2].OldPath);

        var rows = await service.RowsAsync(files[0], CancellationToken.None);
        Assert.Equal(3, rows.Count);
        Assert.Equal(new DiffRow(2, "two", 2, "2", DiffKind.Changed), rows[1]);
        Assert.All((await service.RowsAsync(files[1], CancellationToken.None)), r => Assert.Equal(DiffKind.Added, r.Kind));

        Assert.Null(await service.RangeAsync(_repo, "no-such-branch", ["dev"], CancellationToken.None));
    }

    [Fact]
    public async Task Blank_lines_keep_the_numbers_when_git_suppresses_their_space()
    {
        await Git("init", "-q", "-b", "main");
        await Git("config", "diff.suppressBlankEmpty", "true");
        await Write("a.py", "one\n\ntwo\n\nthree\n");
        await Git("add", ".");
        await Commit("initial");
        await Git("checkout", "-q", "-b", "PROJ-4-thing");
        await Write("a.py", "one\n\ntwo\n\n3\n");
        await Git("add", ".");
        await Commit("PROJ-4 work");

        var service = new GitDiffService(_git);
        var range = await service.RangeAsync(_repo, "PROJ-4-thing", ["main"], CancellationToken.None);
        Assert.NotNull(range);
        var rows = await service.RowsAsync((await service.FilesAsync(range, CancellationToken.None))[0], CancellationToken.None);
        Assert.Equal(5, rows.Count);
        Assert.Equal(new DiffRow(4, "", 4, "", DiffKind.Same), rows[3]);
        Assert.Equal(new DiffRow(5, "three", 5, "3", DiffKind.Changed), rows[4]);
    }
}

public class GitDiffPrRangeTests
{
    /// <summary>Records each git call and answers merge-base with a sha.</summary>
    private sealed class RecordingGit : IGitRunner
    {
        public List<string[]> Calls { get; } = [];

        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            Calls.Add([.. args]);
            return Task.FromResult(args[0] == "merge-base" ? "3f9c2e1aaaa\n" : "");
        }
    }

    [Fact]
    public async Task Pr_range_uses_the_pull_ref_not_the_branch_name()
    {
        var git = new RecordingGit();
        var r = await new GitDiffService(git).PrRangeAsync("C:/x/schools_backend", 843, "dev", default);
        Assert.Equal(["fetch", "origin", "+pull/843/head:refs/crew/pr/843"], git.Calls[0]);
        Assert.Equal(["fetch", "origin", "dev"], git.Calls[1]);
        Assert.Equal(["merge-base", "refs/remotes/origin/dev", "refs/crew/pr/843"], git.Calls[2]);
        Assert.Equal(("schools_backend", "refs/crew/pr/843", "dev", "3f9c2e1aaaa"), (r.Repo, r.Ref, r.BaseName, r.Base));
        Assert.Equal("#843", r.Branch);
    }

    [Fact]
    public async Task Pr_range_never_checks_out_or_resets()
    {
        var git = new RecordingGit();
        await new GitDiffService(git).PrRangeAsync("C:/x/r", 7, "main", default);
        Assert.DoesNotContain(git.Calls, c => c[0] is "checkout" or "reset" or "merge" or "pull" or "branch" or "switch");
    }
}
