using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>The Files tab's search in files: git grep's arguments and output, and where a line's matches are.</summary>
public class RepoSearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-grep-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ProcessGitRunner _git = new();

    public RepoSearchTests() => Directory.CreateDirectory(_root);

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
    public void Arguments_follow_the_switches_and_the_folder()
    {
        Assert.Equal(["grep", "-z", "-n", "--column", "-I", "--untracked", "--no-color", "-i", "-F", "-e", "hello"], RepoSearch.Args("hello", new(), null));
        Assert.Equal(["grep", "-z", "-n", "--column", "-I", "--untracked", "--no-color", "-w", "-P", "-e", @"\d+", "--", "src"],
            RepoSearch.Args(@"\d+", new(MatchCase: true, WholeWord: true, Regex: true), "src"));
        Assert.Contains("-E", RepoSearch.Args("x", new(Regex: true), null, perl: false));
    }

    [Fact]
    public void Output_parses_to_hits_and_stops_at_the_cap()
    {
        var output = "a.txt\01\07\0hello world\nsub/b.md\012\03\0  Hello: colon\r\n";
        var r = RepoSearch.Parse(output);
        Assert.Equal([new SearchHit("a.txt", 1, 7, "hello world"), new SearchHit("sub/b.md", 12, 3, "  Hello: colon")], r.Hits);
        Assert.False(r.More);
        var capped = RepoSearch.Parse(output, max: 1);
        Assert.Single(capped.Hits);
        Assert.True(capped.More);
    }

    [Fact]
    public void Marks_find_each_match_with_the_same_switches()
    {
        Assert.Equal([(0, 5), (12, 5)], RepoSearch.Marks("Hello world hello", "hello", new()));
        Assert.Equal([(12, 5)], RepoSearch.Marks("Hello world hello", "hello", new(MatchCase: true)));
        Assert.Equal([(0, 3), (9, 3)], RepoSearch.Marks("cat cat2 cat", "cat", new(WholeWord: true)));
        Assert.Equal([(4, 2)], RepoSearch.Marks("abc 42 x", @"\d+", new(Regex: true)));
        Assert.Empty(RepoSearch.Marks("abc", "(", new(Regex: true))); // not a regex .NET reads: no marks, no error
    }

    [Fact]
    public void A_long_line_is_cut_around_its_match()
    {
        var line = new string('x', 1000) + "NEEDLE" + new string('y', 1000);
        var (text, shift) = RepoSearch.Excerpt(line, 1000);
        Assert.Equal(960, shift);
        Assert.StartsWith(new string('x', 40) + "NEEDLE", text);
        Assert.Equal(RepoSearch.MaxText, text.Length);
        Assert.Equal(("code();", 4), RepoSearch.Excerpt("    code();", 4));
    }

    [Fact]
    public async Task Search_finds_tracked_and_new_files_not_ignored_ones_and_none_is_empty()
    {
        Task<string> Git(params string[] args) => _git.RunAsync(_root, args, CancellationToken.None);
        await Git("init", "-q", "-b", "main");
        await File.WriteAllTextAsync(Path.Combine(_root, ".gitignore"), "bin/\n");
        await File.WriteAllTextAsync(Path.Combine(_root, "a.txt"), "hello world\n");
        await Git("add", ".");
        Directory.CreateDirectory(Path.Combine(_root, "bin"));
        await File.WriteAllTextAsync(Path.Combine(_root, "bin", "out.txt"), "hello hidden\n");
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        await File.WriteAllTextAsync(Path.Combine(_root, "src", "new.txt"), "say HELLO\n");
        var bench = new GitWorkbench(_git);

        var all = await bench.SearchAsync(_root, "hello", new(), null, CancellationToken.None);
        Assert.Equal(["a.txt", "src/new.txt"], all.Hits.Select(h => h.Path).Order(StringComparer.Ordinal));
        var inSrc = await bench.SearchAsync(_root, "hello", new(), "src", CancellationToken.None);
        Assert.Equal([new SearchHit("src/new.txt", 1, 5, "say HELLO")], inSrc.Hits);
        Assert.Empty((await bench.SearchAsync(_root, "nothing-here", new(), null, CancellationToken.None)).Hits);
        Assert.Single((await bench.SearchAsync(_root, "w.rld", new(Regex: true), null, CancellationToken.None)).Hits);
    }
}
