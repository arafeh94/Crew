using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>The Git tab's Rollback and its Undo, on throwaway repos: each kind of change back to the last commit, and back again.</summary>
public class GitRollbackTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-rollback-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _repo;
    private readonly string _backups;
    private readonly ProcessGitRunner _git = new();
    private readonly GitRollback _rollback;
    private readonly List<string> _removed = [];

    public GitRollbackTests()
    {
        _repo = Path.Combine(_root, "repo");
        _backups = Path.Combine(_root, "backups");
        Directory.CreateDirectory(_repo);
        _rollback = new GitRollback(_git);
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { } // still held
    }

    private Task<string> Git(params string[] args) => _git.RunAsync(_repo, args, CancellationToken.None);

    private string Full(string rel) => Path.Combine(_repo, rel.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string rel, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(rel))!);
        File.WriteAllText(Full(rel), text);
    }

    private string ReadFile(string rel) => File.ReadAllText(Full(rel));

    /// <summary>What the folder's file and the index hold (the index's text, or null when it doesn't have it).</summary>
    private async Task<string?> Staged(string rel)
    {
        try { return await Git("show", ":" + rel); }
        catch (GitException) { return null; }
    }

    private async Task<string> Status() => (await Git("status", "--porcelain=v1", "--untracked-files=all")).Replace("\r", "").TrimEnd('\n');

    private void Remove(string full)
    {
        _removed.Add(full);
        File.Delete(full);
    }

    private Task<RollbackResult> Rollback(params string[] picked) => _rollback.RollbackAsync(_repo, picked, _backups, Remove, CancellationToken.None);

    private Task Undo(RollbackResult r) => _rollback.UndoAsync(r.Backup!, Remove, CancellationToken.None);

    /// <summary>A repo with one commit: a.txt, b.txt, src/app.cs and src/old.cs. Line ends as written (no conversion).</summary>
    private async Task RepoAsync()
    {
        await Git("init", "-q", "-b", "main");
        await Git("config", "user.name", "Test");
        await Git("config", "user.email", "test@example.com");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.autocrlf", "false");
        Write("a.txt", "a\n");
        Write("b.txt", "b\n");
        Write("src/app.cs", "app\n");
        Write("src/old.cs", "old\n");
        await Git("add", "-A");
        await Git("commit", "-q", "-m", "first");
    }

    [Fact]
    public void A_pick_covers_its_files_and_what_is_under_a_folder_and_either_side_of_a_rename()
    {
        var changes = new List<WorkChange>
        {
            new("a.txt", "M"),
            new("src/app.cs", "M"),
            new("src/deep/x.cs", "A", Untracked: true),
            new("srcs/y.cs", "M"),
            new("lib/new.cs", "R", "src/gone.cs"),
        };
        Assert.Equal(["a.txt"], GitRollback.Covered(changes, ["a.txt"]).Select(c => c.Path));
        Assert.Equal(["src/app.cs", "src/deep/x.cs", "lib/new.cs"], GitRollback.Covered(changes, ["src"]).Select(c => c.Path));
        Assert.Equal(["lib/new.cs"], GitRollback.Covered(changes, ["src/gone.cs"]).Select(c => c.Path));
        Assert.Equal(changes.Count, GitRollback.Covered(changes, [""]).Count);
    }

    [Fact]
    public async Task A_changed_file_goes_back_to_the_last_commit_and_undo_brings_the_change_back()
    {
        await RepoAsync();
        Write("a.txt", "a edited\n");

        var r = await Rollback("a.txt");

        Assert.Equal(["a.txt"], r.RolledBack.Select(c => c.Path));
        Assert.Equal("a\n", ReadFile("a.txt"));
        Assert.Equal("", await Status());
        Assert.Empty(_removed);

        await Undo(r);
        Assert.Equal("a edited\n", ReadFile("a.txt"));
        Assert.Equal(" M a.txt", await Status());
        Assert.Equal("a\n", await Staged("a.txt")); // nothing staged, as before
    }

    [Fact]
    public async Task A_file_staged_then_edited_again_goes_back_whole_and_undo_keeps_both_versions()
    {
        await RepoAsync();
        Write("a.txt", "staged\n");
        await Git("add", "a.txt");
        Write("a.txt", "staged and more\n");
        Assert.Equal("MM a.txt", await Status());

        var r = await Rollback("a.txt");

        Assert.Equal("a\n", ReadFile("a.txt"));
        Assert.Equal("", await Status());

        await Undo(r);
        Assert.Equal("MM a.txt", await Status());
        Assert.Equal("staged\n", await Staged("a.txt"));
        Assert.Equal("staged and more\n", ReadFile("a.txt"));
    }

    [Fact]
    public async Task Undo_brings_staged_content_back_even_when_git_pruned_its_object()
    {
        await RepoAsync();
        Write("a.txt", "staged only\n");
        await Git("add", "a.txt");
        Write("a.txt", "on disk\n");
        var sha = (await Git("rev-parse", ":a.txt")).Trim();

        var r = await Rollback("a.txt");
        var loose = Path.Combine(_repo, ".git", "objects", sha[..2], sha[2..]);
        File.SetAttributes(loose, FileAttributes.Normal);
        File.Delete(loose); // as a gc would
        await Assert.ThrowsAsync<GitException>(() => Git("cat-file", "-e", sha));

        await Undo(r);
        Assert.Equal("staged only\n", await Staged("a.txt"));
        Assert.Equal("on disk\n", ReadFile("a.txt"));
    }

    [Fact]
    public async Task Deleted_files_come_back_staged_or_not_and_undo_deletes_them_again()
    {
        await RepoAsync();
        File.Delete(Full("a.txt"));
        await Git("rm", "-q", "b.txt");
        Assert.Equal("D  b.txt\n D a.txt".Split('\n').Order(), (await Status()).Split('\n').Order());

        var r = await Rollback("a.txt", "b.txt");

        Assert.Equal("a\n", ReadFile("a.txt"));
        Assert.Equal("b\n", ReadFile("b.txt"));
        Assert.Equal("", await Status());

        await Undo(r);
        Assert.False(File.Exists(Full("a.txt")));
        Assert.False(File.Exists(Full("b.txt")));
        Assert.Equal("D  b.txt\n D a.txt".Split('\n').Order(), (await Status()).Split('\n').Order());
    }

    [Fact]
    public async Task A_rename_goes_back_on_both_sides_and_undo_renames_it_again()
    {
        await RepoAsync();
        Directory.CreateDirectory(Full("lib"));
        await Git("mv", "src/old.cs", "lib/new.cs");
        Assert.Equal("R  src/old.cs -> lib/new.cs", await Status());

        var r = await Rollback("lib/new.cs");

        Assert.Equal("old\n", ReadFile("src/old.cs"));
        Assert.False(File.Exists(Full("lib/new.cs")));
        Assert.False(Directory.Exists(Full("lib"))); // the folder it left empty goes too
        Assert.Equal("", await Status());

        await Undo(r);
        Assert.Equal("R  src/old.cs -> lib/new.cs", await Status());
        Assert.False(File.Exists(Full("src/old.cs")));
        Assert.Equal("old\n", ReadFile("lib/new.cs"));
    }

    [Fact]
    public async Task A_staged_new_file_is_unstaged_and_removed_and_undo_stages_it_again()
    {
        await RepoAsync();
        Write("added.txt", "new\n");
        await Git("add", "added.txt");

        var r = await Rollback("added.txt");

        Assert.False(File.Exists(Full("added.txt")));
        Assert.Equal([Full("added.txt")], _removed);
        Assert.Equal(["added.txt"], r.Removed);
        Assert.Equal("", await Status());

        await Undo(r);
        Assert.Equal("A  added.txt", await Status());
        Assert.Equal("new\n", ReadFile("added.txt"));
    }

    [Fact]
    public async Task An_untracked_file_is_removed_with_the_folders_it_leaves_empty_and_undo_puts_it_back()
    {
        await RepoAsync();
        Write("notes/deep/todo.md", "todo\n");
        Write("notes/keep.md", "keep\n");

        var r = await Rollback("notes/deep");

        Assert.False(Directory.Exists(Full("notes/deep")));
        Assert.True(File.Exists(Full("notes/keep.md"))); // not picked: stays, and so does its folder
        Assert.Equal("?? notes/keep.md", await Status());

        await Undo(r);
        Assert.Equal("todo\n", ReadFile("notes/deep/todo.md"));
        Assert.Equal("?? notes/deep/todo.md\n?? notes/keep.md", await Status());
    }

    [Fact]
    public async Task A_folder_or_the_whole_repo_rolls_back_every_change_under_it()
    {
        await RepoAsync();
        Write("a.txt", "a2\n");
        Write("src/app.cs", "app2\n");
        Write("src/extra.cs", "extra\n");

        var r = await Rollback("src");
        Assert.Equal(["src/app.cs", "src/extra.cs"], r.RolledBack.Select(c => c.Path));
        Assert.Equal(" M a.txt", await Status());

        var all = await Rollback("");
        Assert.Equal(["a.txt"], all.RolledBack.Select(c => c.Path));
        Assert.Equal("", await Status());
    }

    [Fact]
    public async Task A_file_in_conflict_is_left_as_it_is()
    {
        await RepoAsync();
        await Git("switch", "-q", "-c", "other");
        Write("a.txt", "theirs\n");
        await Git("commit", "-q", "-am", "theirs");
        await Git("switch", "-q", "main");
        Write("a.txt", "ours\n");
        await Git("commit", "-q", "-am", "ours");
        await Assert.ThrowsAsync<GitException>(() => Git("merge", "other"));
        Write("b.txt", "b edited\n");
        var before = ReadFile("a.txt");

        var r = await Rollback("a.txt", "b.txt");

        Assert.Equal([("a.txt", "in conflict")], r.Left);
        Assert.Equal(["b.txt"], r.RolledBack.Select(c => c.Path));
        Assert.Equal(before, ReadFile("a.txt"));
        Assert.Equal("b\n", ReadFile("b.txt"));
        Assert.Contains("UU a.txt", await Status());

        var none = await Rollback("a.txt");
        Assert.Null(none.Backup); // nothing changed, nothing kept
        Assert.Empty(none.RolledBack);
    }

    [Fact]
    public async Task A_submodule_is_left_as_it_is()
    {
        await RepoAsync();
        var head = (await Git("rev-parse", "HEAD")).Trim();
        Directory.CreateDirectory(Full("sub")); // not checked out, as a submodule before its update
        await Git("update-index", "--add", "--cacheinfo", $"160000,{head},sub");
        await Git("commit", "-q", "-m", "a submodule");
        Write("b.txt", "b2\n");
        await Git("add", "b.txt");
        await Git("commit", "-q", "-m", "second");
        var second = (await Git("rev-parse", "HEAD")).Trim();
        await Git("update-index", "--add", "--cacheinfo", $"160000,{second},sub");
        Assert.Contains("sub", await Status());

        var r = await Rollback("sub");

        Assert.Equal([("sub", "a submodule")], r.Left);
        Assert.Empty(r.RolledBack);
        Assert.Contains(second, await Git("ls-files", "-s", "sub"));
    }

    [Fact]
    public async Task Before_the_first_commit_a_new_file_is_unstaged_and_removed()
    {
        await Git("init", "-q", "-b", "main");
        Write("first.txt", "1\n");
        await Git("add", "first.txt");

        var r = await Rollback("first.txt");

        Assert.False(File.Exists(Full("first.txt")));
        Assert.Equal("", await Status());
        await Undo(r);
        Assert.Equal("A  first.txt", await Status());
    }

    [Fact]
    public async Task The_backup_is_written_and_read_again_and_old_ones_are_pruned()
    {
        await RepoAsync();
        Write("a.txt", "kept\n");

        var r = await Rollback("a.txt");

        var read = GitRollback.Read(r.Backup!.Folder);
        Assert.NotNull(read);
        Assert.Equal(["a.txt"], read.Files);
        Assert.Equal(r.Backup.Entries, read.Entries);
        Assert.Equal("kept\n", File.ReadAllText(Path.Combine(r.Backup.Folder, "disk", "a.txt")));

        GitRollback.Prune(_backups, TimeSpan.FromDays(14), DateTimeOffset.UtcNow);
        Assert.True(Directory.Exists(r.Backup.Folder));
        GitRollback.Prune(_backups, TimeSpan.FromDays(14), DateTimeOffset.UtcNow.AddDays(15));
        Assert.False(Directory.Exists(r.Backup.Folder));
    }
}
