using System.Formats.Tar;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class ReviewCodeTests
{
    private static readonly DiffRange Backend = new("schools_backend", @"C:\code\backend", "feat/x", "origin/feat/x", "dev", "origin/dev");

    private static MemoryStream Tar(params (string Name, string Text)[] files)
    {
        var ms = new MemoryStream();
        using (var w = new TarWriter(ms, TarEntryFormat.Pax, leaveOpen: true))
            foreach (var (name, text) in files)
                w.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)) });
        ms.Position = 0;
        return ms;
    }

    [Fact] public void Extract_writes_the_files_and_nothing_outside_the_folder()
    {
        var folder = Directory.CreateTempSubdirectory("crew-code").FullName;
        var n = ReviewCode.Extract(Tar(("app/service.py", "def list_programs(): pass"), ("../escape.txt", "no")), folder);

        Assert.Equal(1, n);
        Assert.Equal("def list_programs(): pass", File.ReadAllText(Path.Combine(folder, "app", "service.py")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(folder)!, "escape.txt")));
    }

    [Fact] public void With_the_code_the_prompt_says_to_open_it_before_commenting()
    {
        var f = new DiffFile(Backend, "app/routes.py", null, 'M', 1, 0);
        IReadOnlyList<DiffRow> rows = [new(null, null, 1, "x = 1", DiffKind.Added)];

        var looks = DiffReview.FilePrompt("K-1", null, f, rows, canLook: true);
        var blind = DiffReview.FilePrompt("K-1", null, f, rows);

        Assert.Contains("open that code and read it first", looks);
        Assert.Contains("If the code already handles it, say nothing", looks);
        Assert.Contains("comment only on what this file itself shows", blind);
        Assert.DoesNotContain("working folder", blind);
    }

    /// <summary>git: <c>archive -o</c> writes a tar holding the service.</summary>
    private sealed class FakeGit : IGitRunner
    {
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            if (args[0] == "archive")
            {
                using var to = File.Create(args[args.ToList().IndexOf("-o") + 1]);
                Tar(("app/service.py", "def list_programs(scope): check(scope)")).CopyTo(to);
            }
            return Task.FromResult("");
        }
    }

    private sealed class NoGh : IGitRunner
    {
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) => Task.FromResult(args[0] == "api" ? "{}" : "");
    }

    [Fact] public async Task The_review_works_in_the_branchs_code_and_removes_it_after()
    {
        var relay = new FakeRelay();
        string? seen = null;
        relay.Results.Enqueue(new("""{"comments":[]}""", null, "claude", "opus", null, 10));
        relay.Results.Enqueue(new("""{"summary":"Fine."}""", null, "claude", "opus", null, 10));
        var store = new ReviewStore(Directory.CreateTempSubdirectory("crew-review").FullName);
        IReadOnlyList<DiffRow> rows = [new(null, null, 1, "x = 1", DiffKind.Added)];
        var runner = new ReviewRunner(relay, (_, _) => Task.FromResult(rows), new PrComments(new NoGh()),
            new CrewSettings { AiFallbackToAuto = false }, store, git: new FakeGit());
        var job = new ReviewJob("K-1", null, [new DiffFile(Backend, "app/routes.py", null, 'M', 1, 0)], new Dictionary<string, int>());

        relay.OnAsk = r => { if (r.Cwd is { } cwd) seen ??= File.ReadAllText(Path.Combine(cwd, "app", "service.py")); };
        var done = await runner.RunAsync(job, 1, CancellationToken.None);

        Assert.Equal(ReviewState.Done, done.State);
        Assert.Equal("def list_programs(scope): check(scope)", seen);
        Assert.Contains("working folder", relay.Requests[0].Prompt);
        Assert.False(Directory.Exists(Path.Combine(store.Folder, "code")) && Directory.EnumerateFileSystemEntries(Path.Combine(store.Folder, "code")).Any());
    }
}
