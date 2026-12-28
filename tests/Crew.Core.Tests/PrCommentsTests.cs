using Crew.Core.Git;

namespace Crew.Core.Tests;

public class PrCommentsTests
{
    private sealed class FakeGh : IGitRunner
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];
        public Queue<Func<string>> Answers { get; } = new();

        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            Calls.Add(args);
            return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue()() : "{}");
        }
    }

    private static readonly ReviewComment Risk = new("schools_backend", "core/copying/updater.py", 165, "risk", "A key only in the source is dropped.");

    [Fact]
    public void Claudes_comments_are_marked_and_read_back_as_people_see_them()
    {
        var body = PrComments.Body(Risk);
        Assert.StartsWith("**Crew AI** · Risk\n\nA key only in the source is dropped.", body);
        Assert.Equal(("A key only in the source is dropped.", true, "risk", 165), PrComments.Read(body));
        Assert.Equal(("A key only in the source is dropped.", true, "risk", 165), PrComments.Read(PrComments.Body(Risk, onFile: true)));
        Assert.Equal(("Good catch, fixed.", false, null, null), PrComments.Read(" Good catch, fixed. "));
    }

    [Fact]
    public void The_recommendation_is_posted_as_its_own_paragraph_and_shown_apart()
    {
        var fixing = Risk with { Fix = "Copy the keys only the source has before saving." };
        var body = PrComments.Body(fixing);
        Assert.Contains("A key only in the source is dropped.\n\n**Recommendation:** Copy the keys only the source has before saving.\n\n<!--", body);
        var (text, _, severity, _) = PrComments.Read(body);
        Assert.Equal(("A key only in the source is dropped.", "Copy the keys only the source has before saving."), PrComments.Advice(text, severity));
        Assert.Equal("A key only in the source is dropped.", PrComments.Words(Risk)); // no fix: nothing added
    }

    [Theory]
    // Comments posted before the recommendation was a field of its own: advice in the last sentence.
    [InlineData("risk", "Saving twice loses the first edit. Call `save()` once, after the loop.",
        "Saving twice loses the first edit.", "Call `save()` once, after the loop.")]
    [InlineData("bug", "`total` is read before it's set (see `load()`). Consider computing it first.",
        "`total` is read before it's set (see `load()`).", "Consider computing it first.")]
    [InlineData("question", "A teacher can be in two schools here. Should both get the copy?",
        "A teacher can be in two schools here.", "Should both get the copy?")]
    // A last sentence that explains, or a single sentence: all of it is the explanation.
    [InlineData("risk", "It breaks on an empty list. That happens on a first login.", "It breaks on an empty list. That happens on a first login.", null)]
    [InlineData("suggestion", "Use a set (e.g. `seen`) so the lookup stays fast.", "Use a set (e.g. `seen`) so the lookup stays fast.", null)]
    [InlineData("risk", "Slow on big lists, e.g. Use is rare. Fine otherwise.", "Slow on big lists, e.g. Use is rare. Fine otherwise.", null)]
    public void Older_comments_show_their_advice_apart(string severity, string text, string explanation, string? advice) =>
        Assert.Equal((explanation, advice), PrComments.Advice(text, severity));

    [Fact]
    public async Task Posts_on_the_line_and_on_the_file_when_github_refuses_the_line()
    {
        var gh = new FakeGh();
        gh.Answers.Enqueue(() => throw new InvalidOperationException("gh: Validation Failed (HTTP 422)"));
        await new PrComments(gh).PostAsync("C:/repo", 12, "abc", Risk, CancellationToken.None);
        Assert.Equal(2, gh.Calls.Count);
        Assert.Contains("line=165", gh.Calls[0]);
        Assert.Contains("side=RIGHT", gh.Calls[0]);
        Assert.Contains("commit_id=abc", gh.Calls[0]);
        Assert.Contains("repos/{owner}/{repo}/pulls/12/comments", gh.Calls[0]);
        Assert.Contains("subject_type=file", gh.Calls[1]);
        Assert.DoesNotContain("line=165", gh.Calls[1]);
        Assert.Contains(gh.Calls[1], a => a.StartsWith("body=**Crew AI** · Risk · line 165"));
    }

    [Fact]
    public void Reads_threads_from_github()
    {
        var threads = PrComments.ParseThreads("""
            {"data":{"repository":{"pullRequest":{"reviewThreads":{"nodes":[
              {"id":"T1","isResolved":false,"resolvedBy":null,"path":"core/copying/updater.py","line":165,"originalLine":160,
               "comments":{"nodes":[
                 {"databaseId":11,"body":BODY,"createdAt":"2026-12-03T11:36:00Z","author":{"login":"arafeh94"}},
                 {"databaseId":12,"body":"Fixed in the next commit.","createdAt":"2026-12-03T12:00:00Z","author":{"login":"mohamad"}}]}},
              {"id":"T2","isResolved":true,"resolvedBy":{"login":"arafeh94"},"path":"app/models.py","line":null,"originalLine":40,
               "comments":{"nodes":[{"databaseId":21,"body":"Why this default?","createdAt":"2026-12-03T10:00:00Z","author":{"login":"rana"}}]}}
            ]}}}}}
            """.Replace("BODY", System.Text.Json.JsonSerializer.Serialize(PrComments.Body(Risk))));
        Assert.Equal(2, threads.Count);
        var t = threads[0];
        Assert.True(t.ByClaude);
        Assert.Equal("risk", t.Severity);
        Assert.Equal(165, t.Line);
        Assert.False(t.Resolved);
        Assert.Equal(11, t.Notes[0].Id);
        Assert.Equal("A key only in the source is dropped.", t.Notes[0].Text);
        Assert.Equal("mohamad", t.Notes[1].Author);
        Assert.False(t.Notes[1].Claude);
        Assert.False(threads[1].ByClaude);
        Assert.Equal(40, threads[1].Line); // outdated: where it was
        Assert.Equal("arafeh94", threads[1].ResolvedBy);
        Assert.False(t.Left); // no diffSide: the branch's side
    }

    [Fact]
    public void Your_own_comments_can_be_edited_but_not_claudes_or_other_peoples()
    {
        var threads = PrComments.ParseThreads("""
            {"data":{"repository":{"pullRequest":{"reviewThreads":{"nodes":[
              {"id":"T1","isResolved":false,"path":"a.py","line":7,
               "comments":{"nodes":[
                 {"databaseId":1,"body":BODY,"createdAt":"2026-12-03T10:00:00Z","viewerDidAuthor":true,"author":{"login":"arafeh94"}},
                 {"databaseId":2,"body":"Why twice?","createdAt":"2026-12-03T10:05:00Z","viewerDidAuthor":true,"author":{"login":"arafeh94"}},
                 {"databaseId":3,"body":"Fixed.","createdAt":"2026-12-03T10:09:00Z","viewerDidAuthor":false,"author":{"login":"rana"}},
                 {"databaseId":4,"body":"Old answer","createdAt":"2026-12-03T10:10:00Z","author":{"login":"sam"}}]}}
            ]}}}}}
            """.Replace("BODY", System.Text.Json.JsonSerializer.Serialize(PrComments.Body(Risk))));
        var notes = Assert.Single(threads).Notes;
        Assert.Equal([false, true, false, false], notes.Select(n => n.Editable)); // Claude's, mine, rana's, sam's (no flag)
        Assert.True(notes[0].Mine); // posted from my account, but Claude's words
    }

    [Fact]
    public async Task An_edit_changes_the_comments_text_on_github()
    {
        Assert.Equal(["api", "repos/{owner}/{repo}/pulls/comments/2905", "-X", "PATCH", "-f", "body=why are you building the same dictionary twice?"],
            PrComments.EditArgs(2905, "why are you building the same dictionary twice?"));
        var gh = new FakeGh();
        await new PrComments(gh).EditAsync("C:/r", 2905, "Fixed typo", CancellationToken.None);
        Assert.Equal(PrComments.EditArgs(2905, "Fixed typo"), Assert.Single(gh.Calls));
    }

    [Fact]
    public void The_thread_query_asks_who_wrote_each_comment()
    {
        var gh = new FakeGh();
        _ = new PrComments(gh).ThreadsAsync("C:/r", 4, CancellationToken.None);
        Assert.Contains("viewerDidAuthor", Assert.Single(gh.Calls).Last());
    }

    [Fact]
    public void A_thread_on_a_deleted_line_is_on_the_left()
    {
        var threads = PrComments.ParseThreads("""
            {"data":{"repository":{"pullRequest":{"reviewThreads":{"nodes":[
              {"id":"T1","isResolved":false,"resolvedBy":null,"path":"a.py","line":12,"originalLine":12,"diffSide":"LEFT",
               "comments":{"nodes":[{"databaseId":1,"body":"Why remove this?","createdAt":"2026-12-03T10:00:00Z","author":{"login":"rana"}}]}},
              {"id":"T2","isResolved":false,"resolvedBy":null,"path":"a.py","line":12,"originalLine":12,"diffSide":"RIGHT",
               "comments":{"nodes":[{"databaseId":2,"body":"Nice.","createdAt":"2026-12-03T10:00:00Z","author":{"login":"rana"}}]}}
            ]}}}}}
            """);
        Assert.Equal((true, 12), (threads[0].Left, threads[0].Line));
        Assert.Equal((false, 12), (threads[1].Left, threads[1].Line));
    }

    [Fact]
    public async Task One_call_reads_the_pull_request_its_threads_and_the_latest_verdict()
    {
        var gh = new FakeGh();
        gh.Answers.Enqueue(() => """
            {"data":{"repository":{"pullRequest":{"number":891,"title":"t","headRefName":"h","headRefOid":"4f7f867","baseRefName":"dev","url":"u","isDraft":false,
              "author":{"__typename":"User","login":"ann"},"mergeable":"MERGEABLE","state":"OPEN","comments":{"totalCount":3},
              "talk":{"nodes":[
                {"body":"**Claude's review**\n\nNot ready.\n\n<!-- crew-review-summary -->","createdAt":"2026-12-02T10:00:00Z"},
                {"body":"LGTM","createdAt":"2026-12-02T11:00:00Z"},
                {"body":"**Claude's review**\n\nReady after one fix.\n\n<!-- crew-review-summary -->","createdAt":"2026-12-03T10:00:00Z"}]},
              "reviewThreads":{"nodes":[{"id":"T1","isResolved":false,"path":"a.py","line":4,"diffSide":"RIGHT",
                "comments":{"nodes":[{"databaseId":5,"body":"Why?","createdAt":"2026-12-03T10:00:00Z","author":{"login":"sam"}}]}}]}}}}}
            """);
        var r = await new PrComments(gh).ReviewAsync("C:/r", 891, CancellationToken.None);
        var query = Assert.Single(gh.Calls).Last();
        Assert.Contains("talk:comments(last:100)", query);
        Assert.Contains("fragment Full on PullRequest", query);
        Assert.Equal("Ready after one fix.", r.Verdict!.Value.Text);
        Assert.Equal(("T1", 4), (Assert.Single(r.Threads).Id, r.Threads[0].Line));
        Assert.Equal(("4f7f867", 3, "C:/r"), (r.Details!.HeadSha, r.Details.Comments, r.Details.Repo));
        Assert.Null(PrComments.ParseReview("C:/r", """{"data":{"repository":{"pullRequest":null}}}""").Details);
    }

    [Fact]
    public void Suggests_the_threads_people_first_then_the_repos()
    {
        var people = PrComments.ParsePeople("arafeh94\nmohamad-h\nrana-k\ndependabot[bot]\nMOHAMAD-H\n");
        Assert.Equal(["arafeh94", "mohamad-h", "rana-k", "dependabot[bot]"], people);
        Assert.Equal(["mohamad-h", "rana-k"], PrComments.Suggest("", ["mohamad-h"], ["rana-k"]).Select(s => s.Handle));
        Assert.Equal(["rana-k", "arafeh94"], PrComments.Suggest("ra", [], people).Select(s => s.Handle)); // starts with, then contains
        Assert.DoesNotContain(PrComments.Suggest("dep", [], people), s => s.Handle.EndsWith("[bot]"));
    }
    [Fact]
    public void CommentArgs_OneLineOnTheBranch()
    {
        var args = PrComments.CommentArgs(913, "783d8c9", "app/services/ticket_service.py", left: false, start: 76, line: 76, "Why here?");
        Assert.Equal(["api", "repos/{owner}/{repo}/pulls/913/comments", "-X", "POST", "-f", "body=Why here?", "-f", "commit_id=783d8c9",
            "-f", "path=app/services/ticket_service.py", "-F", "line=76", "-f", "side=RIGHT"], args);
    }

    [Fact]
    public void CommentArgs_ARangeOnTheBase()
    {
        var args = PrComments.CommentArgs(913, "abc", "a.py", left: true, start: 50, line: 54, "These go");
        Assert.Contains("side=LEFT", args);
        Assert.Equal(["-F", "start_line=50", "-f", "start_side=LEFT"], args.Skip(args.Count - 4));
    }

    [Fact]
    public async Task CommentAsync_PinsItToTheHead()
    {
        var gh = new FakeGh();
        gh.Answers.Enqueue(() => "783d8c9\n");
        gh.Answers.Enqueue(() => "{}");
        await new PrComments(gh).CommentAsync("repo", 913, "a.py", false, 0, 12, "@sam look", CancellationToken.None);
        Assert.Equal(2, gh.Calls.Count);
        Assert.Contains("commit_id=783d8c9", gh.Calls[1]);
        Assert.Contains("body=@sam look", gh.Calls[1]);
        Assert.DoesNotContain(gh.Calls[1], a => a.StartsWith("start_line", StringComparison.Ordinal));
    }
}
