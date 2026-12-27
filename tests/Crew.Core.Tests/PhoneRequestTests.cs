using System.Text.Json.Nodes;
using Crew.Core.Phone;
using Crew.Core.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace Crew.Core.Tests;

public sealed class PhoneRequestTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _folder = new();
    private readonly FakeTimeProvider _time = new(T0);
    private readonly List<PhoneCommand> _done = [];
    private readonly List<(string Id, PhoneOutcome Outcome)> _results = [];
    private readonly List<string> _deleted = [];
    private Func<PhoneCommand, CancellationToken, Task<PhoneOutcome>> _act = (_, _) => Task.FromResult(PhoneOutcome.Done("Done."));

    public void Dispose() => _folder.Dispose();

    private PhoneRequests Runner() => new(new PhoneJournal(_folder.At("requests")), (c, ct) => { lock (_done) _done.Add(c); return _act(c, ct); },
        (id, o, _) => { lock (_results) _results.Add((id, o)); }, id => { lock (_deleted) _deleted.Add(id); }, _time);

    private static PhoneRecord Request(string id, string what, string args, DateTimeOffset? until = null) =>
        PhoneRecord.Of("request", id, ("do", what), ("args", JsonNode.Parse(args)), ("phoneId", "f1"), ("madeAt", T0), ("until", until ?? T0.AddMinutes(1)));

    private static PhoneRecord Comment(string id = "r_1") => Request(id, "issue.comment", """{"key":"A-1","text":"Hi"}""");

    [Fact]
    public async Task A_request_is_done_answered_and_deleted()
    {
        var r = Runner();
        r.Receive("r_item", Comment());
        await r.Idle();
        Assert.Equal(new PhoneCommand.IssueComment("A-1", "Hi"), Assert.Single(_done));
        Assert.Equal(("r_1", PhoneOutcome.Done("Done.")), Assert.Single(_results));
        Assert.Equal(["r_item"], _deleted);
    }

    [Fact]
    public async Task Delivered_again_it_isnt_done_again_but_answered_again()
    {
        var r = Runner();
        r.Receive("r_item", Comment());
        await r.Idle();
        r.Receive("r_item", Comment());
        await r.Idle();
        r = Runner(); // and after a restart
        r.Recover();
        r.Receive("r_item", Comment());
        await r.Idle();
        Assert.Single(_done);
        Assert.Equal(3, _results.Count);
        Assert.All(_results, x => Assert.Equal(PhoneResultState.Done, x.Outcome.State));
    }

    [Fact]
    public async Task One_that_waits_its_turn_says_so_and_nothing_waits_for_it()
    {
        var end = new TaskCompletionSource<PhoneOutcome>();
        _act = (c, _) => Task.FromResult(c is PhoneCommand.AskSend { Text: "Next" } ? PhoneOutcome.Waits("Next, when Claude is done.", end.Task) : PhoneOutcome.Done());
        var r = Runner();
        r.Receive("r_a", Request("r_1", "ask.send", """{"threadId":"t1","text":"Next"}"""));
        await r.Idle();
        Assert.Equal((PhoneResultState.Working, "Next, when Claude is done."), (_results[^1].Outcome.State, _results[^1].Outcome.Text));
        Assert.Empty(_deleted);
        r.Receive("r_b", Request("r_2", "ask.undo", """{"threadId":"t1","change":"c1"}"""));
        await r.Idle();
        Assert.Equal("r_2", _results[^1].Id);
        _time.Advance(TimeSpan.FromHours(1)); // however long the answer takes
        end.SetResult(PhoneOutcome.Done(made: "t1"));
        for (var i = 0; i < 200 && _deleted.Count < 2; i++) await Task.Delay(5);
        Assert.Equal(("r_1", PhoneOutcome.Done(made: "t1")), _results[^1]);

        // Crew closes while one waits: nobody knows, and it isn't sent again.
        end = new();
        r.Receive("r_c", Request("r_3", "ask.send", """{"threadId":"t1","text":"Next"}""", _time.GetUtcNow().AddMinutes(1)));
        await r.Idle();
        r.Stop();
        r = Runner();
        r.Recover();
        Assert.Equal(("r_3", PhoneResultState.Unsure), (_results[^1].Id, _results[^1].Outcome.State));
        Assert.Equal(3, _done.Count);
    }

    [Fact]
    public async Task Crew_stopping_in_the_middle_says_unsure_and_never_does_it_twice()
    {
        var started = new TaskCompletionSource();
        _act = async (_, ct) => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return PhoneOutcome.Done(); };
        var r = Runner();
        r.Receive("r_item", Comment());
        await started.Task;
        r.Stop(); // Crew ends here
        await r.Idle();
        Assert.Empty(_results);

        _act = (_, _) => Task.FromResult(PhoneOutcome.Done());
        r = Runner();
        r.Recover();
        r.Receive("r_item", Comment()); // the account still has it
        await r.Idle();
        Assert.Single(_done);
        Assert.All(_results, x => Assert.Equal(PhoneResultState.Unsure, x.Outcome.State));
        Assert.Contains("Look at the issue", _results[0].Outcome.Text);
    }

    [Fact]
    public async Task The_id_is_on_the_disk_before_anything_is_done()
    {
        string? state = null;
        _act = (_, _) => { state = new PhoneJournal(_folder.At("requests")).Get("r_1")?.State; return Task.FromResult(PhoneOutcome.Done()); };
        var r = Runner();
        r.Receive("r_item", Comment());
        await r.Idle();
        Assert.Equal(PhoneJournal.Begun, state);
    }

    [Fact]
    public async Task A_file_that_cant_be_read_counts_as_begun()
    {
        var r = Runner();
        r.Receive("r_item", Comment());
        await r.Idle();
        File.WriteAllText(Directory.GetFiles(_folder.At("requests")).Single(), "{ broken");
        r = Runner();
        r.Receive("r_item", Comment());
        await r.Idle();
        Assert.Single(_done);
        Assert.Equal(PhoneResultState.Unsure, _results[^1].Outcome.State);
    }

    [Fact]
    public async Task What_was_waiting_when_Crew_stopped_goes_on()
    {
        var hold = new TaskCompletionSource();
        _act = async (_, ct) => { await hold.Task.WaitAsync(ct); return PhoneOutcome.Done(); };
        var r = Runner();
        r.Receive("r_a", Comment("r_1"));
        r.Receive("r_b", Comment("r_2")); // the same issue: it waits
        await Until(() => { lock (_done) return _done.Count == 1; });
        r.Stop();
        await r.Idle();
        hold.SetResult();
        r = Runner();
        r.Recover();
        await r.Idle();
        Assert.Equal(2, _done.Count);
        Assert.Equal(PhoneResultState.Unsure, _results.Single(x => x.Id == "r_1").Outcome.State);
        Assert.Equal(PhoneResultState.Done, _results.Single(x => x.Id == "r_2").Outcome.State);
    }

    [Fact]
    public async Task Too_late_isnt_done()
    {
        var r = Runner();
        r.Receive("r_item", Request("r_1", "clock.in", "{}", T0.AddSeconds(-1)));
        r.Receive("r_item2", PhoneRecord.Of("request", "r_2", ("do", "clock.in"))); // says nothing about how long: never
        await r.Idle();
        Assert.Empty(_done);
        Assert.All(_results, x => Assert.Equal(PhoneResultState.Late, x.Outcome.State));
        Assert.Equal(2, _deleted.Count);
    }

    [Fact]
    public async Task Waiting_behind_another_it_can_become_too_late_and_never_longer_than_the_contract()
    {
        var hold = new TaskCompletionSource();
        _act = async (_, _) => { await hold.Task; return PhoneOutcome.Done(); };
        var r = Runner();
        r.Receive("r_a", Request("r_1", "clock.in", "{}", T0.AddSeconds(30)));
        await Until(() => { lock (_done) return _done.Count == 1; });
        r.Receive("r_b", Request("r_2", "clock.out", "{}", T0.AddDays(300))); // 30 seconds, whatever the phone says
        _time.Advance(TimeSpan.FromSeconds(31));
        hold.SetResult();
        await r.Idle();
        Assert.Single(_done);
        Assert.Equal(PhoneResultState.Late, _results.Single(x => x.Id == "r_2").Outcome.State);
    }

    [Fact]
    public async Task Deleting_it_before_it_starts_cancels_it()
    {
        var hold = new TaskCompletionSource();
        _act = async (_, _) => { await hold.Task; return PhoneOutcome.Done(); };
        var r = Runner();
        r.Receive("r_a", Comment("r_1"));
        r.Receive("r_b", Comment("r_2"));
        await Until(() => { lock (_done) return _done.Count == 1; });
        r.Cancelled("r_a"); // it runs already: nothing changes
        r.Cancelled("r_b");
        hold.SetResult();
        await r.Idle();
        Assert.Single(_done);
        Assert.Equal(["r_1"], _results.Where(x => x.Outcome.State == PhoneResultState.Done).Select(x => x.Id));
    }

    [Fact]
    public async Task One_at_a_time_per_target_and_others_beside_it()
    {
        var hold = new TaskCompletionSource();
        _act = async (c, _) => { if (c.Target == "issue:A-1") await hold.Task; return PhoneOutcome.Done(); };
        var r = Runner();
        r.Receive("r_a", Comment("r_1"));
        r.Receive("r_b", Request("r_2", "issue.move", """{"key":"A-1","move":"31"}"""));
        r.Receive("r_c", Request("r_3", "issue.comment", """{"key":"A-2","text":"x"}"""));
        await Until(() => { lock (_results) return _results.Any(x => x.Id == "r_3"); });
        lock (_done) Assert.Equal(2, _done.Count);
        hold.SetResult();
        await r.Idle();
        Assert.Equal(3, _done.Count);
    }

    [Fact]
    public async Task Over_two_seconds_it_says_working_first()
    {
        var hold = new TaskCompletionSource();
        _act = async (_, _) => { await hold.Task; return PhoneOutcome.Done(); };
        var r = Runner();
        r.Receive("r_a", Comment());
        await Until(() => { lock (_done) return _done.Count == 1; });
        await Until(() => { _time.Advance(TimeSpan.FromSeconds(1)); lock (_results) return _results.Count == 1; });
        Assert.Equal(PhoneResultState.Working, _results[0].Outcome.State);
        hold.SetResult();
        await r.Idle();
        Assert.Equal(PhoneResultState.Done, _results[1].Outcome.State);
    }

    [Fact]
    public async Task Errors_say_nothing_about_the_PC()
    {
        _act = (c, _) => c.Target == "issue:A-1" ? throw new InvalidOperationException(@"C:\Users\sara\secret token=abcdefgh")
            : Task.FromResult(PhoneOutcome.Failed(@"No access to C:\Users\sara\x.txt"));
        var r = Runner();
        r.Receive("r_a", Comment("r_1"));
        r.Receive("r_b", Request("r_2", "issue.comment", """{"key":"A-2","text":"x"}"""));
        await r.Idle();
        Assert.Equal(2, _results.Count);
        Assert.All(_results, x => { Assert.Equal(PhoneResultState.Failed, x.Outcome.State); Assert.DoesNotContain("sara", x.Outcome.Text); Assert.DoesNotContain("abcdefgh", x.Outcome.Text); });
    }

    [Fact]
    public async Task The_network_giving_up_in_the_middle_is_unsure()
    {
        _act = (_, _) => throw new HttpRequestException("reset");
        var r = Runner();
        r.Receive("r_a", Comment("r_1"));
        r.Receive("r_b", Request("r_2", "refresh", "{}"));
        await r.Idle();
        Assert.Equal(PhoneResultState.Unsure, _results.Single(x => x.Id == "r_1").Outcome.State);
        Assert.Equal(PhoneResultState.Failed, _results.Single(x => x.Id == "r_2").Outcome.State);
    }

    [Fact]
    public async Task What_this_Crew_doesnt_know_asks_for_an_update()
    {
        var r = Runner();
        r.Receive("r_a", Request("r_1", "disk.format", "{}"));
        await r.Idle();
        Assert.Empty(_done);
        Assert.Equal(PhoneOutcome.Failed("Update Crew on your PC."), _results.Single().Outcome);
    }

    public static readonly TheoryData<string, string> Bad = new()
    {
        { "open", "{}" }, { "open", """{"t":"issueText","k":"../x"}""" }, { "open", """{"t":"diff","k":"C:\\x"}""" }, { "open", """{"t":"prText","k":"a/b/c#1"}""" },
        { "open", """{"t":"me","k":"me"}""" }, { "open", """{"t":"message","k":"19:x","before":-4}""" }, { "open", """{"t":"output","k":"a b"}""" },
        { "card.done", "{}" }, { "card.done", """{"id":5}""" },
        { "issue.comment", """{"key":"A-1"}""" }, { "issue.comment", """{"key":"A-1","text":"  "}""" }, { "issue.comment", """{"key":"A-1 OR 1=1","text":"x"}""" },
        { "issue.move", """{"key":"A-1"}""" }, { "issue.move", """{"key":"a","move":"31"}""" }, { "issue.move", """{"key":"A-1","move":"\"; rm"}""" },
        { "issue.assign", """{"key":"A-1","personId":"a\nb"}""" }, { "issue.assign", """{"personId":"x"}""" },
        { "issue.draft", "{}" }, { "issue.draft", """{"picture":"bm90IGEganBlZw=="}""" }, { "issue.draft", """{"picture":"***"}""" },
        { "issue.create", """{"text":"x","type":"Bug","project":"A"}""" }, { "issue.create", """{"title":"x","type":"Bug","project":"a b"}""" }, { "issue.create", """{"title":"x","project":"A"}""" },
        { "ask.send", """{"text":"x"}""" }, { "ask.send", """{"projectId":"C:\\repo","text":"x"}""" }, { "ask.send", """{"projectId":"p"}""" },
        { "ask.send", """{"projectId":"p","text":"x","mode":"root"}""" }, { "ask.send", """{"projectId":"p","text":"x","model":"a;b"}""" },
        { "ask.answer", """{"threadId":"t","askId":"1"}""" }, { "ask.answer", """{"threadId":"t","text":"x"}""" },
        { "ask.stop", "{}" }, { "ask.stop", """{"threadId":"a/b"}""" }, { "ask.undo", """{"threadId":"t"}""" }, { "ask.undo", """{"threadId":"t","change":"a b"}""" },
        { "pr.merge", """{"key":"o/r#1","way":"force","head":"0123456789012345678901234567890123456789"}""" }, { "pr.merge", """{"key":"o/r#1","way":"merge"}""" },
        { "pr.merge", """{"key":"o/r#1","way":"merge","head":"main"}""" }, { "pr.merge", """{"key":"--repo","way":"merge","head":"0123456789012345678901234567890123456789"}""" },
        { "project.start", "{}" }, { "project.start", """{"id":"p & calc"}""" }, { "project.stop", """{"id":["p"]}""" },
        { "clock.in", """{"place":5}""" }, { "clock.in", """{"place":"a\nb"}""" },
        { "chat.send", """{"text":"x"}""" }, { "chat.send", """{"chatId":"c"}""" }, { "chat.send", """{"chatId":"c","personId":"p","text":"x"}""" },
        { "chat.read", "{}" }, { "meeting.answer", """{"id":"AAMk="}""" }, { "meeting.answer", """{"id":"AAMk=","answer":"yes"}""" }, { "meeting.answer", """{"id":"../x","answer":"accept"}""" },
    };

    [Theory, MemberData(nameof(Bad))]
    public void Args_that_arent_right_are_refused(string what, string args)
    {
        var (command, error) = PhoneCommands.Read("r_1", what, (JsonObject)JsonNode.Parse(args)!);
        Assert.Null(command);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal(error, PhoneText.Safe(error));
    }

    public static readonly TheoryData<string, string> Good = new()
    {
        { "open", """{"t":"issueText","k":"PROJ-12"}""" }, { "open", """{"t":"picture","k":"ab12/full"}""" }, { "open", """{"t":"prText","k":"owner/repo.x#12"}""" },
        { "open", """{"t":"message","k":"19:abc_def@unq.gbl.spaces","before":1798362000000}""" }, { "refresh", "{}" }, { "card.done", """{"id":"person:Sara K."}""" },
        { "issue.comment", """{"key":"A-1","text":"Hi @Sara\nline 2"}""" }, { "issue.move", """{"key":"A-1","move":"31"}""" }, { "issue.assign", """{"key":"A-1"}""" },
        { "issue.assign", """{"key":"A-1","personId":"712020:ab-cd"}""" }, { "issue.draft", """{"text":"x","picture":"/9j/4AAQSkZJ"}""" },
        { "issue.create", """{"title":"T","type":"Bug","project":"A","priority":"High"}""" }, { "ask.send", """{"projectId":"p1","text":"x","mode":"readonly","model":"claude/opus"}""" },
        { "ask.send", """{"threadId":"t1","picture":"/9j/4AAQSkZJ"}""" }, { "ask.answer", """{"threadId":"t","askId":"3","option":"1"}""" }, { "ask.stop", """{"threadId":"t"}""" },
        { "ask.undo", """{"threadId":"t","change":"c1"}""" }, { "pr.merge", """{"key":"o/r#1","way":"squash","head":"0123456789012345678901234567890123456789"}""" },
        { "pr.hide", """{"key":"o/r#1","hidden":false}""" }, { "pr.close", """{"key":"o/r#1","head":"0123456789012345678901234567890123456789"}""" }, { "pr.stop", """{"key":"o/r#1","run":"r1"}""" },
        { "project.start", """{"id":"p"}""" }, { "project.stop", """{"id":"p"}""" }, { "clock.in", """{"place":"Office"}""" }, { "clock.break", "{}" }, { "clock.back", "{}" }, { "clock.out", "{}" },
        { "chat.send", """{"chatId":"19:x@thread.v2","text":"x"}""" }, { "chat.send", """{"personId":"712020:ab","text":"x"}""" }, { "chat.read", """{"chatId":"19:x@thread.v2"}""" },
        { "meeting.answer", """{"id":"AAMkAG-_x=","answer":"maybe"}""" },
    };

    [Theory, MemberData(nameof(Good))]
    public void Every_do_of_the_contract_is_read(string what, string args)
    {
        var (command, error) = PhoneCommands.Read("r_1", what, (JsonObject)JsonNode.Parse(args)!);
        Assert.Null(error);
        Assert.NotNull(command);
    }

    [Fact]
    public void The_contract_and_the_code_know_the_same_requests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "docs", "phone-protocol.md"))) root = root.Parent;
        var doc = File.ReadAllText(Path.Combine(root.FullName, "docs", "phone-protocol.md"));
        var table = doc[doc.IndexOf("| do | args", StringComparison.Ordinal)..].Split('\n').Skip(2).TakeWhile(l => l.StartsWith('|'));
        var known = table.SelectMany(l => System.Text.RegularExpressions.Regex.Matches(l.Split('|')[1], "`([a-z.]+)`").Select(m => m.Groups[1].Value)).Order().ToList();
        Assert.All(known, k => Assert.NotNull(PhoneCommands.GoodFor(k)));
        Assert.Equal(known, Good.Select(g => (string)g[0]).Distinct().Order());
    }

    private static async Task Until(Func<bool> yes)
    {
        for (var i = 0; i < 1000 && !yes(); i++) await Task.Delay(5);
        Assert.True(yes());
    }
}
