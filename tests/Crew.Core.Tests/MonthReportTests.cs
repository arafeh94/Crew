using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Reports;

namespace Crew.Core.Tests;

public class MonthReportTests
{
    private static DetailedIssue T(string key, string summary, string description = "work", string? parent = null, int day = 10) =>
        new(new JiraIssue(key, summary, "Done", new JiraUser("a1", "Ann"), null, DateTimeOffset.UtcNow,
            new DateTimeOffset(2026, 11, day, 12, 0, 0, TimeSpan.Zero), 0, 0, StatusCategory: "done", Type: "Task"), description, parent);

    [Fact]
    public void Jql_covers_the_month()
    {
        var jql = MonthReports.Jql(["INSTRUCT"], ["a1", "b1"], 2026, 12);
        Assert.Contains("statusCategoryChangedDate >= \"2026-12-01\" AND statusCategoryChangedDate < \"2027-01-01\"", jql);
        Assert.Contains("assignee in (\"a1\",\"b1\")", jql);
    }

    [Fact]
    public void Check_drops_unknown_keys_uses_each_key_once_and_keeps_left_out_tasks()
    {
        var tasks = new[] { T("P-1", "Login"), T("P-2", "Reset A", ""), T("P-3", "Reset B", ""), T("P-4", "Forgotten") };
        var items = MonthReports.Check(
            [new ScoredItem(["P-2", "P-3", "P-99"], "Group: resets", 3), new ScoredItem(["P-1", "P-2"], "", 12)],
            tasks);
        Assert.Equal(3, items.Count);
        Assert.Equal(["P-1"], items[0].Keys);
        Assert.Equal(10, items[0].Score);                  // clamped
        Assert.Equal("Login", items[0].Title);             // empty title → summary
        Assert.Equal(["P-2", "P-3"], items[1].Keys);
        Assert.True(items[1].Estimated);                  // no descriptions
        Assert.Null(items[2].Score);                       // left out by the AI, still listed
        Assert.Equal(["P-4"], items[2].Keys);
    }

    [Fact]
    public void Prompt_is_the_leads_template_with_placeholders_filled()
    {
        const string template = "Score {member} for {MONTH}.\nAnchors:\n{anchors}\nTasks:\n{tasks}\nAnswer as JSON.";
        var p = MonthReports.Prompt(template, "Ann", "November 2026", [T("P-1", "Webhooks"), T("P-2", "Tenant webhook", parent: "P-1"), T("P-3", "Reporting", "")],
            [new ScoreAnchor("P-9", "Alert delivery", 5)]);
        Assert.StartsWith("Score Ann for November 2026.\nAnchors:\n- P-9 Alert delivery -> 5\nTasks:\n- P-1 [Task] Webhooks (parent of 1 tasks in this list): work\n", p);
        Assert.Contains("- P-2 [Task] Tenant webhook (child of P-1, also in this list): work", p);
        Assert.Contains("- P-3 [Task] Reporting: no description\nAnswer as JSON.", p);
        Assert.Contains("(none yet)", MonthReports.Prompt("{anchors} {tasks}", "Ann", "Nov", [T("P-1", "x")], []));
    }

    [Fact]
    public void No_prompt_or_no_tasks_placeholder_means_no_reports()
    {
        Assert.NotNull(MonthReports.Problem(""));
        Assert.NotNull(MonthReports.Problem("Score these."));
        Assert.Null(MonthReports.Problem("Score {member}: {tasks}"));
    }

    [Fact]
    public void Notes_spot_a_cleanup_day_and_a_running_month()
    {
        var tasks = Enumerable.Range(1, 30).Select(n => T($"P-{n}", "x", day: n <= 22 ? 26 : n % 20 + 1)).ToList();
        var report = new MonthReport(2026, 11, DateTimeOffset.UtcNow, true, tasks.Count, [], []);
        var notes = MonthReports.Notes(tasks, report, DateTimeOffset.UtcNow);
        Assert.Contains(notes, n => n.Contains("isn't over"));
        Assert.Contains(notes, n => n.StartsWith("22 of 30 tasks were closed on Nov 26"));
    }

    [Fact]
    public void Lead_score_changes_totals_and_the_cache_round_trips()
    {
        var member = new MemberReport("a1", "Ann", [new ScoredItem(["P-1"], "Login", 4), new ScoredItem(["P-2", "P-3"], "Group", 2)], InReview: 3);
        var report = new MonthReport(2026, 11, DateTimeOffset.UtcNow, false, 3, [member], ["note"], "m");
        Assert.Equal(6, report.Members[0].Sum);
        var changed = report.WithScore("a1", 1, 5);
        Assert.Equal(9, changed.Members[0].Sum);
        Assert.True(changed.Members[0].Items[1].Lead);
        Assert.Equal(4.5, changed.Members[0].Average);

        var dir = Path.Combine(Path.GetTempPath(), "crew-reports-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new ReportStore(dir);
            Assert.Null(store.Load(2026, 11));
            store.Save(changed);
            var back = store.Load(2026, 11)!;
            Assert.Equal(9, back.Members[0].Sum);
            Assert.Equal(3, back.Members[0].InReview);
            Assert.Equal("November 2026", back.Title);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Parses_items_and_note()
    {
        var json = "{\"items\":[{\"keys\":[\"P-1\"],\"title\":\"Login\",\"score\":4,\"estimated\":true}],\"note\":\"Solid month.\"}";
        Assert.True(MonthReports.TryParse(new AskResult(json, null, null, null, null, 1), out var s));
        Assert.Equal(4, s!.Items[0].Score);
        Assert.True(s.Items[0].Estimated);
        Assert.Equal("Solid month.", s.Note);
    }

    [Fact]
    public void A_run_cut_short_is_kept_and_found_again()
    {
        var dir = Path.Combine(Path.GetTempPath(), "crew-run-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ReportStore(dir);
            var done = new MemberReport("a1", "Ann", [new ScoredItem(["X-1"], "Thing", 7)]);
            store.SaveRun(new ReportRun(2026, 11, DateTimeOffset.Now, [done], "p/m"));
            store.SaveRun(new ReportRun(2026, 10, DateTimeOffset.Now, [], null, Running: false));

            var run = store.LoadRun(2026, 11);
            Assert.Equal(7, run!.Done.Single().Items.Single().Score);
            Assert.Equal("p/m", run.Model);
            Assert.Equal(11, Assert.Single(store.Interrupted()).Month); // a failed run doesn't restart by itself

            store.DeleteRun(2026, 11);
            Assert.Null(store.LoadRun(2026, 11));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
