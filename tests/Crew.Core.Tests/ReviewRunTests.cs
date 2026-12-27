using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class ReviewRunTests
{
    private static readonly DiffRange Backend = new("schools_backend", @"C:\code\backend", "feat/x", "origin/feat/x", "dev", "origin/dev");
    private static DiffFile File(string path) => new(Backend, path, null, 'M', 2, 1);

    private static IReadOnlyList<DiffRow> Rows() =>
    [
        new(10, "a = 1", 10, "a = 1", DiffKind.Same),
        new(null, null, 11, "b = added()", DiffKind.Added),
    ];

    private static AskResult Comment(int line) =>
        new("```json\n{\"comments\":[{\"line\":" + line + ",\"severity\":\"bug\",\"text\":\"`added()` can throw.\",\"checked\":\"this file\"}]}\n```", null, "claude", "opus", null, 10);

    private static AskResult Verdict => new("""{"summary":"One bug to fix first."}""", null, "claude", "opus", null, 10);

    /// <summary>gh: the head commit, no threads yet, and posting works unless told to refuse.</summary>
    private sealed class FakeGh(bool refuse = false) : IGitRunner
    {
        public readonly List<IReadOnlyList<string>> Calls = [];
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            lock (Calls) Calls.Add(args);
            if (args[0] == "pr" && args[1] == "view") return Task.FromResult("abc123\n");
            if (args[0] == "api" && args[1] == "graphql") return Task.FromResult("{}");
            if (args[0] == "api" && refuse) throw new InvalidOperationException("HTTP 403");
            return Task.FromResult("");
        }
    }

    private static (ReviewRunner Runner, ReviewStore Store) Runner(FakeRelay relay, FakeGh gh)
    {
        var store = new ReviewStore(Directory.CreateTempSubdirectory("crew-review").FullName);
        var runner = new ReviewRunner(relay, (_, _) => Task.FromResult(Rows()), new PrComments(gh), new CrewSettings { AiFallbackToAuto = false }, store);
        return (runner, store);
    }

    [Fact] public async Task Comments_go_on_the_pull_request_and_progress_is_saved()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Comment(11));
        relay.Results.Enqueue(Verdict);
        var gh = new FakeGh();
        var (runner, store) = Runner(relay, gh);
        var job = new ReviewJob("K-1", "Add b", [File("app/models.py")], new Dictionary<string, int> { [Backend.RepoPath] = 7 });

        var done = await runner.RunAsync(job, 42, CancellationToken.None);

        Assert.Equal(ReviewState.Done, done.State);
        Assert.Equal((1, 1, 0, 1), (done.Done, done.Comments, done.Failed, done.CommentedFiles));
        Assert.Empty(done.Local);
        Assert.Contains(gh.Calls, c => c[0] == "api" && c.Contains("commit_id=abc123") && c.Contains("path=app/models.py"));
        Assert.Contains(gh.Calls, c => c[0] == "pr" && c[1] == "comment" && c.Contains("7"));
        var saved = store.Read("K-1")!;
        Assert.Equal(ReviewState.Done, saved.State);
        Assert.Equal(42, saved.Pid);
        Assert.Equal("One bug to fix first.", saved.Verdict);
    }

    [Fact] public async Task Without_a_pull_request_comments_stay_in_Crew()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Comment(11));
        relay.Results.Enqueue(Verdict);
        var gh = new FakeGh();
        var (runner, _) = Runner(relay, gh);
        var done = await runner.RunAsync(new ReviewJob("K-1", null, [File("app/models.py")], new Dictionary<string, int>()), 1, CancellationToken.None);
        var kept = Assert.Single(done.Local);
        Assert.Equal(Backend.RepoPath, kept.RepoPath);
        Assert.Equal(11, kept.Comment.Line);
        Assert.Empty(gh.Calls);
    }

    [Fact] public async Task A_comment_GitHub_refuses_is_kept_in_Crew()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Comment(11));
        relay.Results.Enqueue(Verdict);
        var (runner, _) = Runner(relay, new FakeGh(refuse: true));
        var done = await runner.RunAsync(new ReviewJob("K-1", null, [File("app/models.py")], new Dictionary<string, int> { [Backend.RepoPath] = 7 }), 1, CancellationToken.None);
        Assert.Equal(1, done.Refused);
        Assert.Single(done.Local);
    }

    private static AskResult Whole(string path, int line) =>
        new("{\"comments\":[{\"path\":\"" + path + "\",\"line\":" + line + ",\"severity\":\"bug\",\"text\":\"The caller still sends the old name.\",\"fix\":\"Rename it.\",\"checked\":\"app/api.py:11\"}]}", null, "codex", "gpt", null, 10);
    private static AskResult Nothing => new("""{"comments":[]}""", null, "codex", "gpt", null, 10);

    [Fact] public async Task The_whole_change_is_looked_at_after_its_files()
    {
        var relay = new FakeRelay();
        foreach (var r in new[] { Nothing, Nothing, Whole("app/api.py", 11), Verdict }) relay.Results.Enqueue(r);
        var gh = new FakeGh();
        var (runner, _) = Runner(relay, gh);
        var done = await runner.RunAsync(new ReviewJob("K-1", null, [File("app/models.py"), File("app/api.py")], new Dictionary<string, int> { [Backend.RepoPath] = 7 }), 1, CancellationToken.None);
        Assert.Equal((ReviewState.Done, 2, 1, 1, false), (done.State, done.Done, done.Comments, done.CommentedFiles, done.FilesOnly));
        Assert.Contains("### app/models.py", relay.Requests[2].Prompt);
        Assert.Contains("### app/api.py", relay.Requests[2].Prompt);
        Assert.Contains(gh.Calls, c => c[0] == "api" && c.Contains("path=app/api.py"));
    }

    [Fact] public async Task When_the_look_at_the_whole_change_fails_the_review_says_so()
    {
        var relay = new FakeRelay();
        foreach (var r in new[] { Nothing, Nothing, new AskResult("not json", null, "codex", "gpt", null, 10) }) relay.Results.Enqueue(r);
        var (runner, _) = Runner(relay, new FakeGh());
        var done = await runner.RunAsync(new ReviewJob("K-1", null, [File("app/models.py"), File("app/api.py")], new Dictionary<string, int>()), 1, CancellationToken.None);
        Assert.Equal(ReviewState.Done, done.State);
        Assert.True(done.FilesOnly);
        Assert.Contains("the check across files didn't finish", ReviewNotice.For(done).Body);
    }

    [Fact] public void The_whole_change_keeps_only_new_comments_on_its_own_files()
    {
        var said = new[] { new ReviewComment("schools_backend", "app/api.py", 11, "bug", "x") };
        DiffReview.Raw Raw(string path) => new(11, "bug", "Breaks.", "Fix it.", "app/api.py:11", path);
        var kept = DiffReview.KeepWhole([Raw("app/api.py"), Raw("app\\models.py"), Raw("elsewhere.py")], [(File("app/api.py"), Rows()), (File("app/models.py"), Rows())], said);
        Assert.Equal("app/models.py", Assert.Single(kept).Path);
    }

    [Fact] public async Task Every_file_failing_fails_the_review()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult("not json", null, "claude", "opus", null, 10));
        var (runner, store) = Runner(relay, new FakeGh());
        var done = await runner.RunAsync(new ReviewJob("K-1", null, [File("app/models.py")], new Dictionary<string, int>()), 1, CancellationToken.None);
        Assert.Equal(ReviewState.Failed, done.State);
        Assert.NotNull(store.Read("K-1")!.Error);
    }

    [Fact] public void Jobs_round_trip_and_keys_make_safe_names()
    {
        var store = new ReviewStore(Directory.CreateTempSubdirectory("crew-review").FullName);
        var job = new ReviewJob("schools_backend#12", "t", [File("a/b.py")], new Dictionary<string, int> { [Backend.RepoPath] = 12 });
        var back = ReviewStore.ReadJob(store.WriteJob(job))!;
        Assert.Equal(job.Key, back.Key);
        Assert.Equal(job.Files[0], back.Files[0]);
        Assert.Equal(12, back.Prs[Backend.RepoPath]);
        Assert.Equal("SCHOOLS_BACKEND_12", ReviewStore.Name("schools_backend#12"));
        Assert.Null(store.Read("NOPE-1"));
    }

    [Fact] public async Task All_lists_reviews_and_Delete_forgets_one()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Comment(11));
        relay.Results.Enqueue(Verdict);
        var (runner, store) = Runner(relay, new FakeGh());
        var job = new ReviewJob("K-1", null, [File("app/models.py")], new Dictionary<string, int>());
        store.WriteJob(job);
        await runner.RunAsync(job, 1, CancellationToken.None);
        Assert.Equal("K-1", Assert.Single(store.All()).Key); // the job file isn't a review
        store.Delete("K-1");
        Assert.Empty(store.All());
    }
}
