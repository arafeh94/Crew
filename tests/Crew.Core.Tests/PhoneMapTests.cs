using System.Text.Json.Nodes;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Jira;
using Crew.Core.Phone;
using Crew.Core.State;
using Crew.Core.Teams;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public sealed class PhoneMapTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);
    private static readonly JiraUser Sara = new("712020:sara", "Sara K");
    private static string Safe(string? t) => PhoneText.Safe(t);

    [Theory]
    [InlineData("To Do", "new", "todo"), InlineData("In Progress", "indeterminate", "doing"), InlineData("In Review", "indeterminate", "review"), InlineData("Ready for QA", "indeterminate", "review")]
    [InlineData("Blocked", "new", "blocked"), InlineData("Done", "done", "done"), InlineData("Tested", "done", "done"), InlineData("Something", null, "doing")]
    public void Statuses_are_one_of_five(string status, string? category, string kind) => Assert.Equal(kind, PhoneMap.StatusKind(status, category));

    [Fact]
    public void A_due_day_is_the_same_day_in_every_zone()
    {
        var due = PhoneMap.Day(new DateOnly(2026, 12, 31))!.Value;
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), DateTimeOffset.FromUnixTimeMilliseconds(due));
    }

    [Fact]
    public void An_issues_pictures_are_named_where_they_are()
    {
        var comment = new IssueComment(Sara, T0, "Look: [image: b.png]", "77");
        var issue = new IssueDetail("PROJ-1", "Login fails", "To Do", "new", "Bug", Sara, null, "High", T0, T0, null, "Text [image: a.png]", [comment], 1,
            [new("10", "a.png", "image/png", 5), new("11", "b.png", "image/png", 5), new("12", "log.txt", "text/plain", 5)]);
        var (text, comments) = PhoneMap.IssueText(issue, [new Transition("31", "Start", "In Progress", "indeterminate")], u => u.DisplayName);
        Assert.Equal("a-PROJ-1-10", (string?)Assert.Single(text.Data["pictures"]!.AsArray())!["ref"]);
        Assert.Equal("doing", (string?)text.Data["moves"]![0]!["kind"]);
        var c = Assert.Single(comments);
        Assert.Equal("PROJ-1/77", c.Key);
        Assert.Equal(("PROJ-1", "11"), PhoneMap.AttachmentOf((string)c.Data["pictures"]![0]!["ref"]!));
        Assert.Null(PhoneMap.AttachmentOf("a-PROJ-1-10/../x"));
    }

    private static GitThread Asking() => GitThread.New("dev", T0, title: "Fix it") with
    {
        Turns =
        [
            new(ChatTurn.User, "Fix it\n\n" + AgentAttachments.Heading + "\n- C:\\Users\\sara\\x.png", T0),
            new(ChatTurn.Claude, "I changed C:\\work\\shop\\a.cs.\nShall I add tests?", T0.AddMinutes(1), By: "claude · opus") { Steps = [new KeptStep("Read a.cs", 2.4)] },
            new("change", "card1", T0.AddMinutes(1), Plan: ["Fix the login\n\nmore", "", "dev", "abc123", "committed"]),
        ],
        State = GitThreadState.Waiting,
        Next = ["Yes, add them", "No"],
    };

    [Fact]
    public void A_threads_turns_have_their_changes_and_question_and_no_local_paths()
    {
        var t = Asking();
        Assert.Equal("asks", PhoneMap.Thread(t, "p1", "shop", "claude/opus", Safe).Text("state"));
        var turns = PhoneMap.Turns(t, Safe, h => h == "abc123" ? [new("g-1", "src/login/a.cs", 9, 3), new("g-2", "logo.png", -1, -1), new("g-3", "b.cs", 1, 0)] : null, _ => null);
        Assert.Equal(2, turns.Count);
        Assert.Equal("Fix it", turns[0].Text("text"));
        Assert.StartsWith("I changed a.cs", turns[1].Text("text"));
        var change = turns[1].Data["changes"]![0]!;
        Assert.Equal(("card1", "Fix the login", 10, 3), ((string?)change["id"], (string?)change["title"], (int)change["added"]!, (int)change["removed"]!));
        Assert.Equal("""[{"ref":"g-1","name":"a.cs","folder":"src/login","added":9,"removed":3},{"ref":"g-2","name":"logo.png","added":0,"removed":0},{"ref":"g-3","name":"b.cs","added":1,"removed":0}]""",
            change["files"]!.ToJsonString());
        var ask = turns[1].Data["ask"]!;
        Assert.Equal("Shall I add tests?", (string?)ask["text"]);
        Assert.Equal("No", (string?)ask["options"]![1]!["title"]);
        Assert.DoesNotContain("sara", string.Concat(turns.Select(x => x.ToText())));
        Assert.DoesNotContain("C:", string.Concat(turns.Select(x => x.ToText())));
    }

    [Fact]
    public void Only_the_open_question_can_be_answered()
    {
        var t = Asking();
        Assert.Equal("No", PhoneMap.AnswerTo(t, "1", "1", null));
        Assert.Equal("Later", PhoneMap.AnswerTo(t, "1", null, "Later"));
        Assert.Null(PhoneMap.AnswerTo(t, "1", "2", null));
        Assert.Null(PhoneMap.AnswerTo(t, "0", "1", null));
        Assert.Null(PhoneMap.AnswerTo(t with { State = GitThreadState.Working }, "1", "1", null));
    }

    [Fact]
    public void The_turn_being_written_is_replaced_by_the_finished_one()
    {
        var t = Asking() with { State = GitThreadState.Working };
        t = t with { Turns = [t.Turns[0]] };
        var writing = PhoneMap.Writing(t, "So far", ["Reading"], T0, T0.AddSeconds(5), Safe);
        var done = PhoneMap.Turns(t with { Turns = [.. t.Turns, new(ChatTurn.Claude, "All of it", T0)] }, Safe, _ => null, _ => null)[^1];
        Assert.Equal(writing.Key, done.Key);
        Assert.False((bool)writing.Data["done"]!);
    }

    [Fact]
    public void An_answer_picked_up_after_a_restart_is_the_same_turn_once()
    {
        var folder = Path.Combine(Path.GetTempPath(), "crew-phone-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new GitThreadStore(folder);
            var t = Asking() with { State = GitThreadState.Working, Next = null, Job = new GitJob("ask-1", "claude", "opus", ReadOnly: true) };
            t = t with { Turns = [t.Turns[0]] };
            store.Put("r", t);
            var before = PhoneMap.Writing(t, "So f", [], T0, T0.AddSeconds(5), Safe).Key;
            var again = Assert.Single(new GitThreadStore(folder).Interrupted("r"));
            Assert.Equal(before, PhoneMap.WritingKey(again));
            Assert.Equal(before, PhoneMap.Writing(again, "So far", [], T0, T0.AddSeconds(9), Safe).Key);
            var done = again with { State = GitThreadState.Waiting, Job = null, Turns = [.. again.Turns, new(ChatTurn.Claude, "All of it. Shall I go on?", T0)], Next = ["Yes"] };
            Assert.Null(PhoneMap.WritingKey(done));
            Assert.Equal(before, Assert.Single(PhoneMap.Turns(done, Safe, _ => null, _ => null), r => r.Text("by") == "claude").Key);
            Assert.Equal("Yes", PhoneMap.AnswerTo(done, "1", "0", null));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void A_permission_is_said_on_the_phone_and_answered_on_the_PC()
    {
        var t = Asking() with { State = GitThreadState.Working };
        var runs = new AgentRuns();
        Assert.Null(PhoneMap.Waits(runs));
        runs.Apply(new RelayEvent { Agent = "a1", Name = "Rami", Title = "Tests", State = "running" }, T0);
        runs.Apply(new RelayEvent { Agent = "a1", Task = "t1", Asks = new RelayQuestion("Bash", "Wants to run a command", @"del C:\Users\sara\x") }, T0);
        var thread = PhoneMap.Thread(t, "p1", "shop", null, Safe, PhoneMap.Waits(runs));
        Assert.Equal(("asks", "Rami wants to run a command. Answer it in Crew on your PC."), (thread.Text("state"), thread.Text("status")));
        Assert.DoesNotContain("del", thread.ToText());
        Assert.Null(PhoneMap.AnswerTo(t, "1", "0", null)); // nothing the phone sends answers it
        Assert.Equal("done", PhoneMap.Thread(t with { State = GitThreadState.Done }, "p1", "shop", null, Safe, PhoneMap.Waits(runs)).Text("state"));
        runs.Apply(new RelayEvent { Agent = "a1", Answered = true }, T0);
        Assert.Null(PhoneMap.Waits(runs));
        runs.Apply(new RelayEvent { Task = "t0", Asks = new RelayQuestion("Edit", "Wants to change a file", "a.cs") }, T0);
        Assert.StartsWith("Crew AI wants to change a file.", PhoneMap.Waits(runs));
    }

    [Fact]
    public void A_pull_request_has_its_commit_and_whose_turn_it_is()
    {
        var pr = new PrDetails(new(12, "Add login", "feat/login", "dev", "https://github.com/acme/shop/pull/12", "omar", false), @"C:\work\shop", [], [],
            [new("sara", PrReviewState.Pending)], "", "MERGEABLE", 0, 10, 2, T0, "OPEN", "0123456789012345678901234567890123456789");
        var r = PhoneMap.Pr(pr, [new("test", null, PrCheck.Pass, null), new("lint", null, PrCheck.Pending, null)], "sara", ["squash", "merge"]);
        Assert.Equal("acme/shop#12", r.Key);
        Assert.Equal(pr.HeadSha, r.Text("head"));
        Assert.Equal("running", r.Text("checks"));
        Assert.True((bool)r.Data["forMe"]!);
        Assert.False((bool)r.Data["mine"]!);
        Assert.DoesNotContain("work", r.ToText());
    }

    [Fact]
    public void A_diff_has_hunks_with_three_lines_around()
    {
        var rows = Enumerable.Range(1, 40).Select(n => new DiffRow(n, "line " + n, n, "line " + n, DiffKind.Same)).ToList();
        rows[9] = new(10, "old", 10, "new", DiffKind.Changed);
        rows[29] = new(30, "gone", null, null, DiffKind.Removed);
        var hunks = PhoneMap.Diff("d-1", "a.cs", rows, cut: false).Data["hunks"]!.AsArray();
        Assert.Equal(2, hunks.Count);
        Assert.Equal("@@ -7,7 +7,7 @@", (string?)hunks[0]!["head"]);
        Assert.Equal(["-", "+"], hunks[0]!["lines"]!.AsArray().Select(l => (string)l![0]!).Where(k => k != " "));
        Assert.Equal(8, hunks[0]!["lines"]!.AsArray().Count);
    }

    [Theory]
    [InlineData(".env", true), InlineData("web/.env.local", true), InlineData("certs/a.pem", true), InlineData("id_rsa", true), InlineData("src/env.ts", false), InlineData("a.environment.cs", false)]
    public void Files_with_secrets_are_known(string path, bool secret) => Assert.Equal(secret, PhoneMap.IsSecretFile(path));

    [Fact]
    public void Output_is_the_last_200_lines_without_colours()
    {
        var text = string.Join("\r\n", Enumerable.Range(1, 300).Select(n => $"\u001b[32mline {n}\u001b[0m"));
        var lines = PhoneMap.Output("p", text, T0, Safe).Data["lines"]!.AsArray();
        Assert.Equal(200, lines.Count);
        Assert.Equal("line 300", (string?)lines[^1]);
    }

    [Fact]
    public void Code_keeps_its_paths_and_loses_its_secrets()
    {
        Assert.Equal("open(\"/etc/hosts\"); token = next();", PhoneText.Code("open(\"/etc/hosts\"); token = next();"));
        Assert.Equal("key = •••", PhoneText.Code("key = ghp_abcdefghijklmnopqrstuvwx"));
        Assert.Equal("url = •••", PhoneText.Code("url = my-env-value", ["my-env-value"]));
    }

    [Fact]
    public void A_card_and_a_meeting()
    {
        var card = PhoneMap.Card(new ActionCard("PROJ-1", "Sara K", "No news for 5 days", "Ask for news", "Any news?", "high"), Sara.AccountId);
        Assert.Equal(ActionTaken.TargetOf("PROJ-1", "Sara K"), card.Key);
        Assert.Equal("Any news?", card.Text("reply"));
        var e = new CalendarEvent("AAMk=", "", T0, T0.AddHours(1), false, "Room 1", new("Omar", "o@x"), [new("Sara", "s@x", "required", MeetingResponse.None)], true, "https://teams/x",
            MeetingResponse.NotAnswered, false, true, "busy", false, "Hello", null, null, "singleInstance");
        var m = PhoneMap.Meeting(e);
        Assert.Equal(("(No title)", "none", "Sara"), (m.Text("title"), m.Text("answer"), (string?)m.Data["people"]![0]));
    }

    [Fact]
    public void A_merge_can_be_tied_to_the_commit_that_was_shown()
    {
        Assert.Equal(["pr", "merge", "12", "--squash", "--match-head-commit", "abc"], PullRequests.MergeArgs(12, "squash", false, null, null, "abc"));
        Assert.DoesNotContain("--match-head-commit", PullRequests.MergeArgs(12, "squash", false, null));
    }
}
