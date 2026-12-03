using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class DiffReviewTests
{
    private static readonly DiffRange Backend = new("schools_backend", @"C:\code\backend", "feat/x", "origin/feat/x", "dev", "origin/dev");
    private static readonly DiffRange Web = new("schools_web", @"C:\code\web", "feat/x", "origin/feat/x", "dev", "origin/dev");

    private static IReadOnlyList<DiffRow> Rows()
    {
        var rows = new List<DiffRow>();
        for (var i = 1; i <= 20; i++) rows.Add(new DiffRow(i, $"line {i}", i, $"line {i}", DiffKind.Same));
        rows.Insert(10, new DiffRow(null, null, 11, "added()", DiffKind.Added));
        for (var i = 11; i < rows.Count; i++) if (rows[i].NewNo is { } n) rows[i] = rows[i] with { NewNo = n + 1 };
        rows.Add(new DiffRow(21, "old tail", 22, "new tail", DiffKind.Changed));
        return rows;
    }

    private static IReadOnlyList<(DiffFile, IReadOnlyList<DiffRow>)> Files() =>
    [
        (new DiffFile(Backend, "app/models.py", null, 'M', 2, 1), Rows()),
        (new DiffFile(Web, "src/api.ts", null, 'A', 22, 0), Rows()),
    ];

    [Fact]
    public void Prompt_shows_each_change_with_context_and_new_line_numbers()
    {
        var p = DiffReview.Prompt("INSTRUCT-836", "Jira task: INSTRUCT-836 — Sync copies", Files());
        Assert.Contains("### repo: schools_backend · file: app/models.py", p);
        Assert.Contains("### repo: schools_web · file: src/api.ts · new file", p);
        Assert.Contains("      11 + added()", p);
        Assert.Contains("   21       - old tail", p);
        Assert.Contains("      22 + new tail", p);
        Assert.Contains("    6     6   line 6", p);       // 5 lines of context before the addition
        Assert.DoesNotContain("    4     4   line 4", p); // further away: folded
        Assert.Contains("⋯", p);
        Assert.Contains("Jira task: INSTRUCT-836", p);
    }

    [Fact]
    public void Prompt_leaves_out_files_past_the_size_limit_and_says_which()
    {
        var p = DiffReview.Prompt("K-1", null, Files(), maxChars: DiffReview.Prompt("K-1", null, [Files()[0]]).Length + 10);
        Assert.Contains("app/models.py", p);
        Assert.Contains("Left out for size (don't comment on them): schools_web: src/api.ts", p);
    }

    [Fact]
    public void Keeps_comments_on_real_lines_and_moves_stray_ones_to_the_closest()
    {
        var kept = DiffReview.Keep(
        [
            new ReviewComment("schools_backend", "app/models.py", 11, "BUG", "Breaks when empty."),
            new ReviewComment("schools_web", "/src/API.ts", 99, "nit", "Name it better."),
            new ReviewComment("", "models.py", 22, "risk", "Short path."),
            new ReviewComment("x", "nope.py", 1, "bug", "Unknown file."),
            new ReviewComment("schools_backend", "app/models.py", 3, "bug", "  "),
        ], Files());
        Assert.Equal(3, kept.Count);
        Assert.Equal(new ReviewComment("schools_backend", "app/models.py", 11, "bug", "Breaks when empty."), kept[0]);
        Assert.Equal(new ReviewComment("schools_backend", "app/models.py", 22, "risk", "Short path."), kept[1]);
        Assert.Equal(new ReviewComment("schools_web", "src/api.ts", 22, "suggestion", "Name it better."), kept[2]);
    }

    [Fact]
    public async Task Runs_on_the_ai_chain_and_returns_the_kept_comments()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult("```json\n" + """
            {"summary":"Merge after one fix.","comments":[{"repo":"schools_backend","file":"app/models.py","line":11,"severity":"bug","text":"`added()` can throw."}]}
            """ + "\n```", null, "claude", "opus", null, 10));
        var (r, error) = await DiffReview.RunAsync(relay, "p", Files(), new CrewSettings { AiFallbackToAuto = false }, CancellationToken.None);
        Assert.Null(error);
        Assert.Equal("Merge after one fix.", r!.Summary);
        Assert.Single(r.Comments);
        Assert.Equal("readonly", relay.Requests[0].Mode);
        Assert.NotNull(relay.Requests[0].Schema);
    }
}
