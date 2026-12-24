using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Crew.Core.Tests;

/// <summary>build\take-main.ps1, the Update button's git step, on real clones: it always ends on GitHub's main and loses nothing.</summary>
public sealed class TakeMainTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crew-take").FullName;
    private string Clone => Path.Combine(_root, "clone");
    private string Other => Path.Combine(_root, "other");

    /// <summary>A "GitHub" whose main has moved on by one commit (a.txt changed, new.txt added) since the clone was made.</summary>
    public TakeMainTests()
    {
        var origin = Path.Combine(_root, "origin.git");
        Git(_root, "init", "-q", "--bare", "-b", "main", origin);
        Git(_root, "clone", "-q", origin, Other);
        Write(Other, "a.txt", "one");
        Commit(Other, "first");
        Git(Other, "push", "-q", "origin", "HEAD:main");
        Git(_root, "clone", "-q", "-b", "main", origin, Clone);
        Write(Other, "a.txt", "two");
        Write(Other, "new.txt", "theirs");
        Commit(Other, "second");
        Git(Other, "push", "-q", "origin", "HEAD:main");
    }

    [Fact]
    public void A_clean_clone_moves_to_main()
    {
        Take();
        Assert.Equal("", Git(Clone, "stash", "list"));
        Assert.DoesNotContain("before-update", Git(Clone, "branch"));
    }

    [Fact]
    public void Local_changes_go_to_the_stash()
    {
        Write(Clone, "a.txt", "mine");
        Write(Clone, "notes.txt", "my notes"); // untracked, not in the way
        Take();
        Assert.Contains("Crew update", Git(Clone, "stash", "list"));
        Assert.Equal("mine", Git(Clone, "show", "stash@{0}:a.txt"));
        Assert.Equal("my notes", Read("notes.txt"));
    }

    [Fact]
    public void An_untracked_file_main_also_has_is_kept_in_the_stash()
    {
        Write(Clone, "new.txt", "my own new file");
        Take();
        Assert.Equal("my own new file", Git(Clone, "show", "stash@{0}:new.txt"));
    }

    [Fact]
    public void Commits_on_main_that_are_not_on_GitHub_get_a_branch()
    {
        Write(Clone, "a.txt", "mine");
        Commit(Clone, "my commit");
        Take();
        Assert.Equal("my commit", Git(Clone, "log", "-1", "--format=%s", Kept()));
    }

    [Fact]
    public void Another_branch_stays_and_so_do_mains_own_commits()
    {
        Write(Clone, "a.txt", "on main");
        Commit(Clone, "main only");
        Git(Clone, "checkout", "-q", "-b", "feature");
        Write(Clone, "a.txt", "on feature");
        Commit(Clone, "feature work");
        Take();
        Assert.Equal("feature work", Git(Clone, "log", "-1", "--format=%s", "feature"));
        Assert.Equal("main only", Git(Clone, "log", "-1", "--format=%s", Kept()));
    }

    [Fact]
    public void A_merge_left_half_done_does_not_stop_it()
    {
        Git(Clone, "checkout", "-q", "-b", "feature");
        Write(Clone, "a.txt", "mine");
        Commit(Clone, "mine");
        Git(Clone, "fetch", "-q");
        // Conflicts. With a user of its own: without one git stops before the merge starts, as on GitHub's machines.
        Assert.ThrowsAny<Exception>(() => Git(Clone, "-c", "user.name=T", "-c", "user.email=t@localhost", "merge", "-q", "origin/main"));
        Assert.True(File.Exists(Path.Combine(Clone, ".git", "MERGE_HEAD")));
        Take();
        Assert.Contains("mine", Git(Clone, "show", "stash@{0}:a.txt"));
    }

    private string Kept() => Git(Clone, "branch", "--format=%(refname:short)", "--list", "before-update-*");

    private void Take([CallerFilePath] string here = "")
    {
        var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "build", "take-main.ps1"));
        Run(_root, Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Root", Clone]);
        Assert.Equal("main", Git(Clone, "rev-parse", "--abbrev-ref", "HEAD"));
        Assert.Equal(Git(Other, "rev-parse", "HEAD"), Git(Clone, "rev-parse", "HEAD"));
        Assert.Equal("", Git(Clone, "status", "--porcelain", "--untracked-files=no"));
        Assert.Equal("two", Read("a.txt"));
        Assert.Equal("theirs", Read("new.txt"));
    }

    private string Read(string file) => File.ReadAllText(Path.Combine(Clone, file));
    private static void Write(string repo, string file, string text) => File.WriteAllText(Path.Combine(repo, file), text);

    private static void Commit(string repo, string message)
    {
        Git(repo, "add", "-A");
        Git(repo, "-c", "user.name=T", "-c", "user.email=t@localhost", "commit", "-q", "-m", message);
    }

    private static string Git(string folder, params string[] args) => Run(folder, "git", args);

    private static string Run(string folder, string program, string[] args)
    {
        var psi = new ProcessStartInfo(program) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"{program} {string.Join(' ', args)}: {output}{error.Result}");
        return output.Trim();
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // git's are read-only
        Directory.Delete(_root, recursive: true);
    }
}
