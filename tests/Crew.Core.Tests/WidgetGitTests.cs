using System.Diagnostics;
using Crew.Core.Git;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

/// <summary>crew.git: a widget reads the branches of the projects set up in Crew, and nothing else.</summary>
public sealed class WidgetGitTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-widget-git-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    [Theory]
    [InlineData("dev", true)]
    [InlineData("release/2026.12", true)]
    [InlineData("", false)]
    [InlineData("--output=x", false)]
    [InlineData("dev..main", false)]
    [InlineData("dev^", false)]
    [InlineData("HEAD:secret.env", false)]
    [InlineData("dev@{1}", false)]
    [InlineData("a b", false)]
    public void Only_a_plain_branch_name_is_taken(string name, bool ok) => Assert.Equal(ok, WidgetGit.IsBranch(name));

    [Fact]
    public void Only_a_configured_project_is_read()
    {
        string[] mine = [@"C:\Work\app\"];
        Assert.Equal(mine[0], WidgetGit.Repo(mine, "c:/work/app"));
        foreach (var other in new[] { "", @"C:\Work", @"C:\Work\app\..\other", @"C:\Other" }) Assert.Throws<ArgumentException>(() => WidgetGit.Repo(mine, other));
    }

    [Fact]
    public async Task Reads_the_remote_s_branches_and_what_one_is_missing()
    {
        var (origin, clone) = (Path.Combine(_root, "origin"), Path.Combine(_root, "clone"));
        Directory.CreateDirectory(origin);
        Git(origin, "init", "-q", "-b", "main");
        Commit(origin, "start");
        Git(origin, "switch", "-q", "-c", "dev");
        Commit(origin, "AB-1: first");
        Commit(origin, "AB-2: second");
        Git(origin, "switch", "-q", "main");
        Commit(origin, "main only");
        Git(origin, "cherry-pick", "dev~1"); // AB-1 reaches main under another id
        Git(_root, "clone", "-q", origin, clone);

        var read = new WidgetGit(new ProcessGitRunner());
        Assert.Equal(["dev", "main"], (await read.BranchesAsync(clone, default)).Select(b => b.Name).Order());

        var missing = await read.LogAsync(clone, "dev", "main", 100, default);
        Assert.Equal([("AB-2: second", false), ("AB-1: first", true)], missing.Select(c => (c.Subject, c.Applied)));
        Assert.Equal(missing[1].Sha, Assert.Single(missing[0].Parents));
        Assert.Equal("Tester", missing[0].Author);
        Assert.Equal(2, (await read.LogAsync(clone, "dev", null, 2, default)).Count);
        await Assert.ThrowsAsync<ArgumentException>(() => read.LogAsync(clone, "--all", null, 5, default));
    }

    [Fact]
    public void Git_is_a_bridge_method_and_documented()
    {
        Assert.Contains("gitBranches", Bridge.Methods);
        Assert.Contains("gitLog", Bridge.Methods);
        Assert.Contains("crew.git.branches(repo, {fetch?})", WidgetPrompt.Reference());
        Assert.Contains("crew.git.log(repo, {on, missingFrom?, limit?})", WidgetPrompt.Reference());
    }

    private static void Commit(string repo, string message)
    {
        File.WriteAllText(Path.Combine(repo, message.Replace(":", "").Replace(" ", "-") + ".txt"), message);
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", message);
    }

    private static void Git(string folder, params string[] args)
    {
        var p = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var a in new[] { "-c", "user.name=Tester", "-c", "user.email=tester@example.com", "-c", "commit.gpgsign=false" }.Concat(args)) p.ArgumentList.Add(a);
        using var run = Process.Start(p)!;
        var error = run.StandardError.ReadToEnd();
        run.WaitForExit();
        Assert.True(run.ExitCode == 0, error);
    }
}
