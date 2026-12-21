using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace Crew.Core.Tests;

/// <summary>Key-only issue cards: read once a session, in batches, as their cards come into view.</summary>
public class IssueFillTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private static JiraIssue Issue(string key, string status = "Done") =>
        new(key, "Summary of " + key, status, new JiraUser("acc-sara", "Sara"), null, T0, null, 0, 0, StatusCategory: "done", Type: "Bug");

    private sealed class Fill
    {
        public readonly FakeJira Jira = new();
        public readonly FakeTimeProvider Clock = new(T0);
        public readonly List<string> Found = [];
        public readonly List<string> Missing = [];
        public readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase);
        public readonly IssueFill It;

        public Fill(TimeSpan? gather = null) =>
            It = new IssueFill(() => Jira, Known.Contains, i => Found.Add(i.Key), keys => Missing.AddRange(keys), Clock, gather ?? TimeSpan.Zero);

        public int Searches => Jira.Jqls.Count;
    }

    [Fact]
    public async Task Cards_that_come_into_view_together_share_one_search_and_each_key_is_read_once()
    {
        var f = new Fill(IssueFill.Gather);
        f.Jira.Board.AddRange([Issue("PROJ-1"), Issue("PROJ-2"), Issue("PROJ-3")]);
        f.It.Want(["PROJ-1"]);
        f.It.Want(["proj-2", "PROJ-1"]);
        Assert.Equal(0, f.Searches); // still gathering
        f.Clock.Advance(IssueFill.Gather);
        await f.It.Idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, f.Searches);
        Assert.Contains("key in (\"PROJ-1\",\"PROJ-2\")", f.Jira.Jqls[0]);
        Assert.Equal(["PROJ-1", "PROJ-2"], f.Found.Order());

        f.It.Want(["PROJ-1", "PROJ-2"]); // seen again (a scroll back, the chat opened again): not asked again
        f.Clock.Advance(IssueFill.Gather);
        await f.It.Idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, f.Searches);
        Assert.Equal("Summary of PROJ-2", f.It.Held("proj-2")?.Summary); // kept for cards built later
    }

    [Fact]
    public async Task Keys_crew_already_has_are_not_asked_and_many_keys_go_in_batches()
    {
        var f = new Fill();
        f.Known.Add("PROJ-1");
        var many = Enumerable.Range(2, IssueFill.Batch + 5).Select(n => $"PROJ-{n}").ToList();
        f.Jira.Board.AddRange(many.Select(k => Issue(k)));
        f.It.Want(["PROJ-1", .. many]);
        await f.It.Idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, f.Searches);
        Assert.DoesNotContain(f.Jira.Jqls, q => q.Contains("\"PROJ-1\""));
        Assert.Equal(many.Count, f.Found.Count);
    }

    [Fact]
    public void A_key_jira_does_not_return_stays_missing_and_is_not_asked_again()
    {
        var f = new Fill();
        f.Jira.Board.Add(Issue("PROJ-1"));
        f.It.Want(["PROJ-1", "PROJ-404"]);
        Assert.Equal(["PROJ-1"], f.Found);
        Assert.Equal(["PROJ-404"], f.Missing);
        Assert.True(f.It.IsMissing("proj-404"));
        Assert.False(f.It.IsMissing("PROJ-1"));
        f.It.Want(["PROJ-404"]);
        Assert.Equal(1, f.Searches);
    }

    [Fact]
    public void When_jira_refuses_the_search_for_a_key_it_names_that_key_is_missing_and_the_rest_are_read()
    {
        var f = new Fill();
        f.Jira.Board.AddRange([Issue("PROJ-1"), Issue("PROJ-12")]);
        f.Jira.SearchThrows = q => q.Contains("\"PROJ-9\"")
            ? new JiraException(400, "Jira refused the request: An issue with key 'PROJ-9' does not exist for field 'key'.") : null;
        f.It.Want(["PROJ-1", "PROJ-9", "PROJ-12"]);
        Assert.Equal(["PROJ-9"], f.Missing); // PROJ-1 isn't taken for PROJ-12, nor PROJ-9 for PROJ-1
        Assert.Equal(["PROJ-1", "PROJ-12"], f.Found.Order());
        Assert.Equal(2, f.Searches);
    }

    [Fact]
    public void When_jira_refuses_without_naming_a_key_the_keys_are_asked_in_halves_and_one_still_refused_is_asked_later()
    {
        var f = new Fill();
        f.Jira.Board.AddRange([Issue("PROJ-1"), Issue("PROJ-2"), Issue("PROJ-3"), Issue("PROJ-4")]);
        f.Jira.SearchThrows = q => q.Contains("\"PROJ-4\"") ? new JiraException(400, "Jira refused the request: the query is not valid") : null;
        f.It.Want(["PROJ-1", "PROJ-2", "PROJ-3", "PROJ-4"]);
        Assert.Equal(["PROJ-1", "PROJ-2", "PROJ-3"], f.Found.Order());
        Assert.Empty(f.Missing); // a refusal that names no key, even alone: a failed read, not a missing issue
        Assert.False(f.It.IsMissing("PROJ-4"));

        f.Jira.SearchThrows = null;
        f.Clock.Advance(IssueFill.RetryAfter);
        f.It.Want(["PROJ-4"]);
        Assert.Equal(["PROJ-1", "PROJ-2", "PROJ-3", "PROJ-4"], f.Found.Order());
    }

    [Fact]
    public void A_refusal_that_is_not_about_any_key_stops_the_halving_at_the_first_single_key_and_marks_none_missing()
    {
        var f = new Fill();
        var keys = Enumerable.Range(1, IssueFill.Batch).Select(n => $"PROJ-{n}").ToList();
        f.Jira.Board.AddRange(keys.Select(k => Issue(k)));
        f.Jira.SearchThrows = _ => new JiraException(400, "Jira refused the request: Field 'cf[10020]' does not exist.");
        f.It.Want(keys);
        Assert.Equal(6, f.Searches); // 50, 25, 12, 6, 3, 1: not 2n-1 (99)
        Assert.Empty(f.Missing);
        Assert.Empty(f.Found);

        f.Jira.SearchThrows = null;
        f.It.Want(keys);
        Assert.Equal(6, f.Searches); // too soon
        f.Clock.Advance(IssueFill.RetryAfter);
        f.It.Want(keys);
        Assert.Equal(7, f.Searches);
        Assert.Equal(keys.Count, f.Found.Count);
    }

    [Fact]
    public void When_jira_asks_to_slow_down_the_run_stops_and_the_batches_not_read_go_back()
    {
        var f = new Fill();
        var many = Enumerable.Range(1, IssueFill.Batch * 2 + 5).Select(n => $"PROJ-{n}").ToList();
        f.Jira.Board.AddRange(many.Select(k => Issue(k)));
        f.Jira.SearchThrows = _ => new JiraException(429, "Jira is busy, try again later.");
        f.It.Want(many);
        Assert.Equal(1, f.Searches); // the other batches aren't sent into the slow-down
        Assert.Empty(f.Missing);

        f.Jira.SearchThrows = null;
        f.It.Want(many);
        Assert.Equal(1, f.Searches); // the quiet period
        f.Clock.Advance(IssueFill.RetryAfter);
        f.It.Want(many);
        Assert.Equal(4, f.Searches);
        Assert.Equal(many.Count, f.Found.Count);
    }

    [Fact]
    public async Task Keys_that_come_in_while_a_search_fails_go_back_with_it_and_idle_is_the_run_under_way()
    {
        var f = new Fill(IssueFill.Gather);
        f.Jira.Board.AddRange([Issue("PROJ-1"), Issue("PROJ-2")]);
        f.Jira.SearchThrows = _ =>
        {
            f.It.Want(["PROJ-2"]); // a card comes into view while the search is out: waits for the run
            return new HttpRequestException("no network");
        };
        f.It.Want(["PROJ-1"]);
        var run = f.It.Idle;
        Assert.False(run.IsCompleted); // gathering: Idle is the run under way
        f.Clock.Advance(IssueFill.Gather);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, f.Searches);
        Assert.True(f.It.Idle.IsCompleted); // nothing left running: PROJ-2 went back, not into a search

        f.Jira.SearchThrows = null;
        f.Clock.Advance(IssueFill.RetryAfter);
        f.It.Want(["PROJ-1", "PROJ-2"]);
        f.Clock.Advance(IssueFill.Gather);
        await f.It.Idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, f.Searches);
        Assert.Equal(["PROJ-1", "PROJ-2"], f.Found.Order());
    }

    [Fact]
    public void Words_that_are_not_keys_are_missing_without_a_search()
    {
        var f = new Fill();
        f.It.Want(["not a key", "PROJ"]);
        Assert.Equal(0, f.Searches); // never "key in ()"
        Assert.Equal(["NOT A KEY", "PROJ"], f.Missing.Order());
    }

    [Fact]
    public void A_failed_search_gives_its_keys_back_to_be_asked_after_a_while()
    {
        var f = new Fill();
        f.Jira.Board.Add(Issue("PROJ-1"));
        f.Jira.SearchThrows = _ => new HttpRequestException("no network");
        f.It.Want(["PROJ-1"]);
        Assert.Empty(f.Found);
        Assert.Empty(f.Missing); // not known to be gone
        f.Jira.SearchThrows = null;
        f.It.Want(["PROJ-1"]);
        Assert.Equal(1, f.Searches); // too soon
        f.Clock.Advance(IssueFill.RetryAfter);
        f.It.Want(["PROJ-1"]);
        Assert.Equal(["PROJ-1"], f.Found);
    }

    [Fact]
    public void A_change_published_later_reaches_the_kept_copy()
    {
        var f = new Fill();
        f.Jira.Board.Add(Issue("PROJ-1", "In Review"));
        f.It.Want(["PROJ-1"]);
        f.It.Apply(new IssuePatch("PROJ-1") { Status = "Done", StatusCategory = "done" });
        Assert.Equal("Done", f.It.Held("PROJ-1")?.Status);
    }

    [Fact]
    public void A_card_read_carries_only_what_a_card_shows_and_fills_an_empty_card()
    {
        var read = Issue("PROJ-1") with { Priority = "High", EpicKey = "PROJ-9", Due = new DateOnly(2027, 1, 5) };
        var card = IssuePatch.Card(read);
        Assert.Equal(("Summary of PROJ-1", "Done", "Bug", "Sara"), (card.Summary, card.Status, card.Type, card.Assignee?.DisplayName));
        Assert.False(card.SetsEpic);
        Assert.False(card.SetsDue);
        Assert.Null(card.Updated);
        Assert.Null(card.Priority);

        var filled = card.AsIssue()!;
        Assert.Equal(("PROJ-1", "Summary of PROJ-1", "Done", "done"), (filled.Key, filled.Summary, filled.Status, filled.StatusCategory));
        Assert.Null(new IssuePatch("PROJ-1") { Status = "Done" }.AsIssue()); // an edit of one field can't fill a card
    }
}
