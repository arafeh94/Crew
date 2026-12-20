using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>The Git tab's Commit (the uncommitted changes, committed all or some) and the ignored files Files lists.</summary>
public class WorkChangesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-commit-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ProcessGitRunner _git = new();

    public WorkChangesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { } // still held
    }

    private Task<string> Git(params string[] args) => _git.RunAsync(_root, args, CancellationToken.None);

    private void Write(string rel, string text)
    {
        var full = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>A repo with one commit: a.txt, b.txt, gone.txt; .gitignore leaves out .env and .venv/.</summary>
    private async Task<GitWorkbench> RepoAsync()
    {
        await Git("init", "-q", "-b", "main");
        await Git("config", "user.name", "Test");
        await Git("config", "user.email", "test@example.com");
        await Git("config", "commit.gpgsign", "false");
        Write(".gitignore", "*.env\n.venv/\n");
        Write("a.txt", "a\n");
        Write("b.txt", "b\n");
        Write("gone.txt", "gone\n");
        await Git("add", "-A");
        await Git("commit", "-q", "-m", "first");
        return new GitWorkbench(_git);
    }

    [Fact]
    public void Changes_are_read_with_their_letters_a_rename_with_its_old_path()
    {
        var status = " M src/app.cs\0?? notes.txt\0 D gone.cs\0R  moved.cs\0old.cs\0UU clash.cs\0A  added.cs\0";
        Assert.Equal(
        [
            new WorkChange("added.cs", "A"),
            new WorkChange("clash.cs", "C"),
            new WorkChange("gone.cs", "D"),
            new WorkChange("moved.cs", "R", "old.cs"),
            new WorkChange("notes.txt", "A", Untracked: true),
            new WorkChange("src/app.cs", "M"),
        ], RepoFiles.Changes(status));
    }

    [Fact]
    public void Ignored_lists_a_whole_folder_once_and_leaves_out_what_is_under_it()
    {
        var listing = ".env\0.venv/\0.pytest_cache/\0.pytest_cache/.gitignore\0app/__pycache__/\0app/__pycache__/x/\0app/local.env\0";
        var (files, folders) = RepoFiles.Ignored(listing);
        Assert.Equal([".env", "app/local.env"], files.Select(f => f.Path));
        Assert.All(files, f => Assert.True(f.Ignored));
        Assert.Equal([".pytest_cache", ".venv", "app/__pycache__"], folders);
    }

    [Fact]
    public void What_Windows_hides_is_left_out_with_what_is_inside_it()
    {
        var folder = new RepoFolder(
            [new RepoFile("app/main.py", ""), new RepoFile("app/secret.txt", ""), new RepoFile(".cache/x.json", "?")],
            ["empty", ".cache/deep"],
            [new RepoFile(".env", "") { Ignored = true }, new RepoFile(".cache/k.env", "") { Ignored = true }],
            [".venv", ".cache/tmp"]);
        var asked = new List<string>();
        bool Hidden(string rel) { asked.Add(rel); return rel is "app/secret.txt" or ".cache"; }

        var shown = RepoFiles.WithoutHidden(folder, Hidden);

        Assert.Equal(["app/main.py"], shown.Files.Select(f => f.Path));
        Assert.Equal(["empty"], shown.Folders);
        Assert.Equal([".env"], shown.IgnoredFiles.Select(f => f.Path));
        Assert.Equal([".venv"], shown.IgnoredFolders);
        Assert.Equal(asked.Distinct().Count(), asked.Count); // each path asked once
    }

    [Fact]
    public async Task Files_leaves_out_what_Windows_hides()
    {
        var work = await RepoAsync();
        Write("app/main.py", "x");
        Write("app/secret.txt", "x");
        Write("tools/run.py", "x");
        Write(".env", "x");
        await Git("add", "-A");
        await Git("commit", "-q", "-m", "second");
        Write("notes/todo.md", "x");
        File.SetAttributes(Path.Combine(_root, "app", "secret.txt"), FileAttributes.Hidden);
        File.SetAttributes(Path.Combine(_root, "tools"), FileAttributes.Directory | FileAttributes.Hidden);

        var (files, _, ignoredFiles, _) = await work.FolderAsync(_root, CancellationToken.None);

        Assert.Contains("app/main.py", files.Select(f => f.Path));
        Assert.Contains("notes/todo.md", files.Select(f => f.Path));
        Assert.DoesNotContain("app/secret.txt", files.Select(f => f.Path));
        Assert.DoesNotContain("tools/run.py", files.Select(f => f.Path));
        Assert.Equal([".env"], ignoredFiles.Select(f => f.Path)); // ignored by git, not hidden: still listed
    }

    [Fact]
    public async Task Files_leaves_out_what_IDEs_leave_out_and_keeps_other_ignored_files()
    {
        var work = await RepoAsync();
        Write(".gitignore", "__pycache__/\n*.pyc\n.env\n");
        Write("app/main.py", "x");
        Write("app/__pycache__/main.cpython-312.pyc", "x");
        Write("app/old.pyc", "x");
        Write(".DS_Store", "x");
        Write(".env", "x");

        var (files, folders, ignoredFiles, ignoredFolders) = await work.FolderAsync(_root, CancellationToken.None);
        var all = files.Concat(ignoredFiles).Select(f => f.Path).Concat(folders).Concat(ignoredFolders).ToList();

        Assert.Contains("app/main.py", all);
        Assert.Contains(".env", all);
        Assert.DoesNotContain(all, p => p.Contains("__pycache__") || p.EndsWith(".pyc") || p == ".DS_Store");
        Assert.True(RepoFiles.IdeHidden("a/b/__pycache__"));
        Assert.True(RepoFiles.IdeHidden("notes.txt~"));
        Assert.False(RepoFiles.IdeHidden(".venv"));
        Assert.False(RepoFiles.IdeHidden(".env"));
    }

    [Fact]
    public void An_ignored_folder_is_read_from_disk_one_level_down()
    {
        Write(".venv/pyvenv.cfg", "x");
        Write(".venv/Lib/site.py", "x");
        Directory.CreateDirectory(Path.Combine(_root, ".venv", "Scripts"));
        var (files, folders) = RepoFiles.Children(_root, ".venv");
        Assert.Equal([".venv/pyvenv.cfg"], files.Select(f => f.Path));
        Assert.True(files[0].Ignored);
        Assert.Equal([".venv/Lib", ".venv/Scripts"], folders);
        Assert.Empty(RepoFiles.Children(_root, "missing").Folders);
    }

    [Fact]
    public async Task The_folder_lists_ignored_files_and_folders_apart()
    {
        var git = await RepoAsync();
        Write(".env", "SECRET=1");
        Write(".venv/lib/x.py", "x");
        var folder = await git.FolderAsync(_root, CancellationToken.None);
        Assert.DoesNotContain(folder.Files, f => f.Path == ".env");
        Assert.Equal([".env"], folder.IgnoredFiles.Select(f => f.Path));
        Assert.Equal([".venv"], folder.IgnoredFolders);
    }

    [Fact]
    public async Task Commit_takes_every_change_new_and_deleted_files_too_but_not_ignored_ones()
    {
        var git = await RepoAsync();
        Write("a.txt", "a2\n");
        Write("new.txt", "new\n");
        File.Delete(Path.Combine(_root, "gone.txt"));
        Write(".env", "SECRET=1");
        Assert.Equal(["a.txt", "gone.txt", "new.txt"], (await git.ChangesAsync(_root, CancellationToken.None)).Select(c => c.Path));

        var hash = await git.CommitAsync(_root, "Second\n\nWhy it changed.", null, CancellationToken.None);

        Assert.False(string.IsNullOrWhiteSpace(hash));
        Assert.Empty(await git.ChangesAsync(_root, CancellationToken.None));
        Assert.Equal("Second\n\nWhy it changed.", (await Git("log", "-1", "--format=%B")).Trim().Replace("\r\n", "\n"));
        Assert.Equal(["a.txt", "gone.txt", "new.txt"], (await Git("show", "--name-only", "--format=", "HEAD")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Fact]
    public async Task Commit_of_some_files_leaves_the_others_uncommitted()
    {
        var git = await RepoAsync();
        Write("a.txt", "a2\n");
        Write("b.txt", "b2\n");
        Write("new.txt", "new\n");
        File.Delete(Path.Combine(_root, "gone.txt"));
        var changes = await git.ChangesAsync(_root, CancellationToken.None);

        await git.CommitAsync(_root, "Some", changes.Where(c => c.Path is "a.txt" or "new.txt" or "gone.txt").ToList(), CancellationToken.None);

        Assert.Equal(["a.txt", "gone.txt", "new.txt"], (await Git("show", "--name-only", "--format=", "HEAD")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.Equal([new WorkChange("b.txt", "M")], await git.ChangesAsync(_root, CancellationToken.None));
    }

    [Fact]
    public async Task Commit_needs_a_summary_and_something_to_commit()
    {
        var git = await RepoAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => git.CommitAsync(_root, "Nothing", null, CancellationToken.None));
        Write("a.txt", "a2\n");
        await Assert.ThrowsAsync<InvalidOperationException>(() => git.CommitAsync(_root, "  \n", null, CancellationToken.None));
    }

    [Fact]
    public void A_message_splits_into_its_summary_and_the_rest()
    {
        Assert.Equal(("Fix it", "Because.\n\nMore."), GitWorkbench.SplitMessage("  Fix it \r\n\r\nBecause.\n\nMore.\n"));
        Assert.Equal(("One line", ""), GitWorkbench.SplitMessage("One line"));
    }
}
