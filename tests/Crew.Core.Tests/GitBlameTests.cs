using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>The editor's F10: who last changed each line, from git blame's porcelain output.</summary>
public class GitBlameTests : IDisposable
{
    private const string A = "3f2c4b5a6d7e8f90112233445566778899aabbcc";
    private const string Before = "1a2b3c4d5e6f708192a3b4c5d6e7f80912a3b4c5";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-blame-" + Guid.NewGuid().ToString("N")[..8]);

    public GitBlameTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    [Fact]
    public void Each_line_gets_its_commit_and_a_commit_s_details_come_once()
    {
        var porcelain = string.Join("\n",
            $"{A} 1 1 2",
            "author Mouhamad Arafeh",
            "author-mail <m@example.com>",
            "author-time 1755500000",
            "author-tz +0300",
            "summary add the webhook",
            $"previous {Before} app/old.py",
            "filename app/main.py",
            "\timport os",
            $"{A} 2 2",
            "\t",
            $"{GitBlame.NotCommitted} 3 3 1",
            "author Not Committed Yet",
            "author-time 1766000000",
            "summary Version of app/main.py from app/main.py",
            "filename app/main.py",
            "\tx = 1",
            "");

        var blame = GitBlame.Parse(porcelain);

        Assert.Equal([A, A, null], blame.Lines);
        var c = Assert.Single(blame.Commits.Values);
        Assert.Equal(new BlameCommit(A, "Mouhamad Arafeh", DateTimeOffset.FromUnixTimeSeconds(1755500000), "add the webhook", "app/main.py", Before, "app/old.py"), c);
    }

    [Fact]
    public async Task A_real_file_s_lines_name_their_commit_and_edits_since_are_not_committed()
    {
        var git = new ProcessGitRunner();
        async Task Git(params string[] args) => await git.RunAsync(_root, ["-c", "user.name=Ada Lovelace", "-c", "user.email=ada@example.com", .. args], CancellationToken.None);
        await Git("init", "-q");
        File.WriteAllText(Path.Combine(_root, "a.py"), "one = 1\ntwo = 2\n");
        await Git("add", "a.py");
        await Git("commit", "-q", "-m", "first lines");
        File.WriteAllText(Path.Combine(_root, "a.py"), "one = 1\ntwo = 22\nthree = 3\n");
        File.WriteAllText(Path.Combine(_root, "new.py"), "x = 1\n");

        var work = new GitWorkbench(git);
        var blame = await work.BlameAsync(_root, "a.py", CancellationToken.None);
        var fresh = await work.BlameAsync(_root, "new.py", CancellationToken.None);

        Assert.Equal(3, blame.Lines.Count);
        Assert.NotNull(blame.Lines[0]);
        Assert.Null(blame.Lines[1]);
        Assert.Null(blame.Lines[2]);
        var c = blame.Commits[blame.Lines[0]!];
        Assert.Equal(("Ada Lovelace", "first lines", "a.py", (string?)null), (c.Author, c.Summary, c.Path, c.Previous));
        Assert.Equal("one = 1\ntwo = 2\n", (await work.AtAsync(_root, c.Hash, "a.py", CancellationToken.None))?.Replace("\r\n", "\n"));
        Assert.Empty(fresh.Lines);
    }
}
