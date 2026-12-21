using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class DiffReviewTests
{
    [Theory]
    [InlineData("Not ready yet: two things to fix.", "Not ready yet: two things to fix.")]
    [InlineData("{\"summary\": \"Not ready yet: two things to fix.\"}", "Not ready yet: two things to fix.")]
    [InlineData("```json\n{\"summary\": \"Close.\"}\n```", "Close.")]
    [InlineData("{\"other\": 1}", "{\"other\": 1}")]
    public void A_verdict_wrapped_in_json_shows_only_its_text(string verdict, string shown) =>
        Assert.Equal(shown, DiffReview.Unwrap(verdict));

    private static readonly DiffRange Backend = new("schools_backend", @"C:\code\backend", "feat/x", "origin/feat/x", "dev", "origin/dev");

    private static IReadOnlyList<DiffRow> Rows()
    {
        var rows = new List<DiffRow>();
        for (var i = 1; i <= 20; i++) rows.Add(new DiffRow(i, $"line {i}", i, $"line {i}", DiffKind.Same));
        rows.Insert(10, new DiffRow(null, null, 11, "added()", DiffKind.Added));
        for (var i = 11; i < rows.Count; i++) if (rows[i].NewNo is { } n) rows[i] = rows[i] with { NewNo = n + 1 };
        rows.Add(new DiffRow(21, "old tail", 22, "new tail", DiffKind.Changed));
        return rows;
    }

    private static DiffFile File(string path, char status = 'M') => new(Backend, path, null, status, 2, 1);

    [Fact]
    public void File_prompt_shows_each_change_with_a_little_context_and_asks_for_plain_words()
    {
        var p = DiffReview.FilePrompt("INSTRUCT-836", "Jira task: INSTRUCT-836 — Sync copies", File("app/models.py"), Rows());
        Assert.Contains("### app/models.py", p);
        Assert.Contains("      11 + added()", p);
        Assert.Contains("   21       - old tail", p);
        Assert.Contains("      22 + new tail", p);
        Assert.Contains("    8     8   line 8", p);       // 3 lines of context before the addition
        Assert.DoesNotContain("    6     6   line 6", p); // further away: folded
        Assert.Contains("⋯", p);
        Assert.Contains("Jira task: INSTRUCT-836", p);
        Assert.Contains("Plain everyday English", p);
        Assert.Contains($"At most {DiffReview.MaxPerFile} comments", p);
    }

    [Theory]
    [InlineData("app/models.py", 'M', true)]
    [InlineData("core/copying/updater.py", 'A', true)]
    [InlineData("docs/content-bank-sync-plan.md", 'A', false)]
    [InlineData("core/copying/README.md", 'M', false)]
    [InlineData("migrations/versions/b4d81f6e2c93_add_item.py", 'A', false)]
    [InlineData("web/package-lock.json", 'M', false)]
    [InlineData("static/app.min.js", 'M', false)]
    [InlineData("app/old.py", 'D', false)]
    public void Reviews_code_only(string path, char status, bool expected) =>
        Assert.Equal(expected, DiffReview.Reviewable(File(path, status)));

    [Fact]
    public void Keeps_a_few_comments_on_real_lines_worst_first()
    {
        var kept = DiffReview.Keep(
        [
            new DiffReview.Raw(11, "BUG", "Breaks when empty.", Checked: "this file"),
            new DiffReview.Raw(99, "nit", "Name it better.", Checked: "this file"),
            new DiffReview.Raw(3, "risk", "  ", Checked: "this file"),
            new DiffReview.Raw(5, "question", "Why?", Checked: "this file"),
            new DiffReview.Raw(6, "risk", "Slow on big lists.", Checked: "this file"),
        ], File("app/models.py"), Rows());
        Assert.Equal(3, kept.Count);
        Assert.Equal(new ReviewComment("schools_backend", "app/models.py", 6, "risk", "Slow on big lists."), kept[0]);
        Assert.Equal(new ReviewComment("schools_backend", "app/models.py", 11, "bug", "Breaks when empty."), kept[1]);
        Assert.Equal(new ReviewComment("schools_backend", "app/models.py", 22, "suggestion", "Name it better."), kept[2]); // moved to the last line
    }

    [Fact]
    public async Task Reviews_a_file_on_the_ai_chain()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult("```json\n" + """{"comments":[{"line":11,"severity":"bug","text":"`added()` can throw.","checked":"this file"}]}""" + "\n```", null, "claude", "opus", null, 10));
        var (comments, error) = await DiffReview.ReviewFileAsync(relay, "K-1", null, File("app/models.py"), Rows(), new CrewSettings { AiFallbackToAuto = false }, CancellationToken.None);
        Assert.Null(error);
        Assert.Equal(11, Assert.Single(comments).Line);
        Assert.Equal("readonly", relay.Requests[0].Mode);
        Assert.NotNull(relay.Requests[0].Schema);
    }

    [Fact]
    public void A_comment_that_names_nothing_it_checked_is_dropped()
    {
        Assert.True(DiffReview.TryParse(new AskResult("""{"comments":[{"line":11,"severity":"risk","text":"If the service doesn't check it, a chair could list other departments."},{"line":6,"severity":"bug","text":"Breaks when empty.","checked":"app/models.py:6"}]}""", null, "claude", "opus", null, 10), out var raw));
        Assert.Equal(6, Assert.Single(DiffReview.Keep(raw!, File("app/models.py"), Rows())).Line);
    }

    [Fact]
    public void Each_comment_carries_its_fix_apart_from_what_goes_wrong()
    {
        Assert.Contains("fix", DiffReview.FilePrompt("K-1", null, File("app/models.py"), Rows()));
        Assert.True(DiffReview.TryParse(new AskResult("""{"comments":[{"line":11,"severity":"bug","text":"Breaks when empty.","fix":" Return early when `items` is empty. ","checked":"this file"},{"line":6,"severity":"question","text":"Why twice?","fix":"","checked":"app/models.py:6"}]}""", null, "claude", "opus", null, 10), out var raw));
        var kept = DiffReview.Keep(raw!, File("app/models.py"), Rows());
        Assert.Equal("Return early when `items` is empty.", kept.Single(c => c.Line == 11).Fix);
        Assert.Null(kept.Single(c => c.Line == 6).Fix); // a question asks; it has no fix
    }

    [Fact]
    public async Task The_verdict_falls_back_to_a_count()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult("not json", null, "claude", "opus", null, 10));
        var said = new[] { new ReviewComment("r", "a.py", 1, "bug", "x"), new ReviewComment("r", "a.py", 2, "risk", "y"), new ReviewComment("r", "b.py", 3, "risk", "z") };
        var v = await DiffReview.VerdictAsync(relay, "K-1", said, 2, new CrewSettings { AiFallbackToAuto = false }, CancellationToken.None);
        Assert.Equal("3 things to look at before merging: 1 bug, 2 risks.", v);
        Assert.Equal("Looks good to merge: nothing worth raising.", await DiffReview.VerdictAsync(relay, "K-1", [], 2, new CrewSettings(), CancellationToken.None));
    }
}
