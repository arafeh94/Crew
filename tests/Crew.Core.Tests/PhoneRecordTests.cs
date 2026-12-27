using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Crew.Core.Phone;
using Crew.Core.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace Crew.Core.Tests;

public sealed class PhoneRecordTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _folder = new();
    private readonly FakePhoneCloud _cloud = new();
    private readonly FakeTimeProvider _time = new(T0);
    private readonly PhoneIds _ids = new(new byte[32]);

    public void Dispose() => _folder.Dispose();

    private PhonePublisher Publisher() => new(_cloud, _ids, _folder.At("sent.json"), _time) { Serving = true };
    private static PhoneRecord Issue(string key, string title) => PhoneRecord.Of("issue", key, ("title", title));

    [Fact]
    public void A_record_is_the_contracts_envelope_without_empty_fields()
    {
        var r = PhoneRecord.Of("issue", "PROJ-1", ("title", "Läuft"), ("due", null), ("priority", ""), ("updated", T0), ("moves", new JsonArray()));
        Assert.Equal("{\"v\":1,\"t\":\"issue\",\"k\":\"PROJ-1\",\"d\":{\"title\":\"Läuft\",\"updated\":" + T0.ToUnixTimeMilliseconds() + "}}", r.ToText());
        Assert.Equal("Läuft", PhoneRecord.Parse(r.ToText())!.Text("title"));
    }

    [Theory]
    [InlineData(null), InlineData(""), InlineData("no json"), InlineData("[]"), InlineData("""{"v":2,"t":"x","k":"y","d":{}}""")]
    [InlineData("""{"v":1,"t":5,"k":"y","d":{}}"""), InlineData("""{"v":1,"t":"x","k":"y"}"""), InlineData("""{"v":1,"t":"x","k":"y","d":{"a":1,"a":2}}""")]
    public void What_isnt_a_record_is_ignored(string? text) => Assert.Null(PhoneRecord.Parse(text));

    [Fact]
    public void Ids_say_nothing_and_stay_the_same()
    {
        var id = _ids.Of("issue", "PROJ-1");
        Assert.Matches(new Regex(@"\Ap_[0-9a-f]{32}\z"), id);
        Assert.Equal(id, new PhoneIds(new byte[32]).Of("issue", "PROJ-1"));
        Assert.NotEqual(id, new PhoneIds(PhoneIds.NewSecret()).Of("issue", "PROJ-1")); // nobody without the secret can work it out
        Assert.NotEqual(id, _ids.Of("issueText", "PROJ-1"));
    }

    [Fact]
    public void Only_what_changed_is_written_also_after_a_restart()
    {
        Publisher().Sync("issue", [Issue("A-1", "One"), Issue("A-2", "Two")]);
        Assert.Equal(2, _cloud.Log.Count);
        var again = Publisher(); // Crew started again
        again.Sync("issue", [Issue("A-1", "One"), Issue("A-2", "Two")]);
        Assert.Equal(2, _cloud.Log.Count);
        again.Sync("issue", [Issue("A-1", "One!")]);
        Assert.Equal(4, _cloud.Log.Count); // one written, one deleted
        Assert.Equal(["A-1"], _cloud.Records("issue").Select(r => r.Key));
    }

    [Fact]
    public void A_scope_leaves_the_others_alone()
    {
        var p = Publisher();
        p.Sync("comment", [PhoneRecord.Of("comment", "A-1/1", ("text", "x")), PhoneRecord.Of("comment", "A-2/1", ("text", "y"))]);
        p.Sync("comment", [], k => k.StartsWith("A-1/", StringComparison.Ordinal));
        Assert.Equal(["A-2/1"], _cloud.Records("comment").Select(r => r.Key));
    }

    [Fact]
    public void Nothing_is_written_while_it_doesnt_serve()
    {
        var p = Publisher();
        p.Serving = false;
        p.Sync("issue", [Issue("A-1", "One")]);
        Assert.False(p.Open(PhoneRecord.Of("diff", "d1", ("name", "a.cs"))));
        Assert.Empty(_cloud.Log);
    }

    [Fact]
    public void What_was_opened_leaves_after_7_days_and_results_after_1()
    {
        var p = Publisher();
        p.Sync("issue", [Issue("A-1", "One")]);
        p.Open(PhoneRecord.Of("picture", "x", ("data", "AA")));
        p.Open(PhoneRecord.Of("diff", "y", ("name", "a.cs")));
        p.Open(PhoneRecord.Of("result", "r_1", ("state", "done")));
        _time.Advance(TimeSpan.FromHours(25));
        p.CleanUp();
        Assert.Empty(_cloud.Records("result"));
        Assert.Single(_cloud.Records("picture"));
        _time.Advance(TimeSpan.FromDays(5));
        p.Open(PhoneRecord.Of("diff", "y", ("name", "a.cs"))); // opened again, nothing changed: not sent, but it stays longer
        var sent = _cloud.Log.Count;
        _time.Advance(TimeSpan.FromDays(2));
        p = Publisher();
        p.CleanUp();
        Assert.Equal(sent + 1, _cloud.Log.Count);
        Assert.Empty(_cloud.Records("picture"));
        Assert.Single(_cloud.Records("diff"));
        Assert.Single(_cloud.Records("issue"));
    }

    [Fact]
    public void An_opened_record_stays_when_it_leaves_the_set()
    {
        var p = Publisher();
        var text = PhoneRecord.Of("issueText", "A-1", ("text", "x"));
        p.Sync("issueText", [text]);
        p.Open(text);
        p.Sync("issueText", []);
        Assert.Single(_cloud.Records("issueText"));
        _time.Advance(TimeSpan.FromDays(8));
        p.CleanUp();
        Assert.Empty(_cloud.Records("issueText"));
    }

    [Fact]
    public void Another_PCs_records_go_after_a_minute_and_a_change_to_ours_is_written_again()
    {
        var p = Publisher();
        p.Sync("issue", [Issue("A-1", "One")]);
        p.Heard(new("p_00000000000000000000000000000000", Issue("A-1", "Old").ToText()));
        p.CleanUp();
        Assert.DoesNotContain(_cloud.Log, c => c.Text is null);
        _time.Advance(TimeSpan.FromSeconds(61));
        p.CleanUp();
        Assert.Equal("p_00000000000000000000000000000000", Assert.Single(_cloud.Log, c => c.Text is null).Id);
        p.Heard(new(_ids.Of("issue", "A-1"), null));
        p.Sync("issue", [Issue("A-1", "One")]);
        Assert.Equal(2, _cloud.Log.Count(c => c.Text is not null));
    }

    [Fact]
    public void A_record_over_the_limit_is_cut_to_it()
    {
        const int max = 4000;
        string Fit(PhoneRecord r) { var t = PhoneTrim.Fit(r, max)!; Assert.True(Encoding.UTF8.GetByteCount(t) <= max); return t; }

        var lines = new JsonArray([.. Enumerable.Range(1, 500).Select(n => (JsonNode?)$"line {n}")]);
        var output = PhoneRecord.Parse(Fit(PhoneRecord.Of("output", "p", ("lines", lines))))!;
        Assert.Equal("line 500", (string?)output.Data["lines"]!.AsArray()[^1]); // the newest stay

        JsonNode Hunk(int n) => new JsonObject { ["head"] = "@@ " + n, ["lines"] = new JsonArray([.. Enumerable.Range(1, 40).Select(i => (JsonNode?)new JsonArray("+", null, i, "text " + i))]) };
        var diff = PhoneRecord.Parse(Fit(PhoneRecord.Of("diff", "d", ("name", "a.cs"), ("hunks", new JsonArray(Hunk(1), Hunk(2), Hunk(3), Hunk(4), Hunk(5), Hunk(6))))))!;
        Assert.True((bool)diff.Data["cut"]!);
        Assert.Equal("@@ 1", (string?)diff.Data["hunks"]![0]!["head"]); // the start stays

        var text = PhoneRecord.Parse(Fit(PhoneRecord.Of("issueText", "A-1", ("text", string.Concat(Enumerable.Repeat("سلام 🌙 ", 2000))))))!;
        Assert.EndsWith("…", text.Text("text"));
        Assert.Null(PhoneTrim.Fit(PhoneRecord.Of("picture", "x", ("data", new string('A', 9000))), max)); // a picture can't be cut

        var files = new JsonArray([.. Enumerable.Range(1, 200).Select(n => (JsonNode?)new JsonObject { ["ref"] = "g-" + n, ["name"] = $"file{n}.cs" })]);
        var turn = PhoneRecord.Parse(Fit(PhoneRecord.Of("turn", "t/1", ("text", "Done."), ("steps", new JsonArray("Read a.cs")), ("changes", new JsonArray(new JsonObject { ["id"] = "c1", ["files"] = files })))))!;
        Assert.Equal(("c1", 200), ((string?)turn.Data["changes"]![0]!["id"], (int)turn.Data["changes"]![0]!["files"]!)); // the change and its Undo stay
        Assert.NotNull(turn.Data["steps"]);
    }

    [Fact]
    public void The_limit_is_the_SDKs()
    {
        var p = Publisher();
        _cloud.MaxItemBytes = 300;
        p.Put(PhoneRecord.Of("issueText", "A-1", ("text", new string('x', 1000))));
        Assert.True(Encoding.UTF8.GetByteCount(_cloud.Items.Values.Single()) <= 300);
        _cloud.MaxItemBytes = 4 * 1024 * 1024;
        p.Put(PhoneRecord.Of("issueText", "A-1", ("text", new string('x', 1000))));
        Assert.Equal(1000, _cloud.Records("issueText").Single().Text("text")!.Length);
    }

    [Theory]
    [InlineData(@"Couldn't open C:\Users\sara\proj\secret.txt now", "Couldn't open secret.txt now")]
    [InlineData(@"see \\server\share\a\b.log", "see b.log")]
    [InlineData("at /home/sara/x/y.py:12", "at y.py:12")]
    [InlineData("https://example.com/home/x and src/App.cs", "https://example.com/home/x and src/App.cs")]
    [InlineData("API_KEY=abcdef123456", "API_KEY=•••")]
    [InlineData("Authorization: Bearer abcdefghijk", "Authorization: Bearer •••")]
    [InlineData("postgres://sara:hunter22@db/x", "postgres://•••@db/x")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123", "•••")]
    [InlineData("It took 12:30 and a/b/c", "It took 12:30 and a/b/c")]
    public void No_secrets_or_local_paths_leave_the_PC(string text, string safe) => Assert.Equal(safe, PhoneText.Safe(text));

    [Fact]
    public void Env_values_are_hidden_and_the_projects_paths_start_at_the_project()
    {
        Assert.Equal("using ••• in src\\App.cs", PhoneText.Safe(@"using s3cr3t-value in C:\work\my app\src\App.cs", ["s3cr3t-value", "on"], @"C:\work\my app"));
        Assert.Equal("src/App.cs", PhoneText.Safe("c:/work/my app/src/App.cs", null, @"C:\work\my app\"));
    }

    [Fact]
    public void Who_looks_is_known_for_90_seconds()
    {
        var p = new PhonePresence(_time);
        PhoneRecord Phone(DateTimeOffset at, string? key = "abc") => PhoneRecord.Of("phone", "f1", ("name", "Pixel"), ("seenAt", at),
            ("looking", key is null ? null : new JsonObject { ["t"] = "thread", ["k"] = key }));
        Assert.False(p.Heard(Phone(T0.AddHours(-1)))); // waited while the PC was off
        Assert.False(p.Anyone);
        Assert.True(p.Heard(Phone(T0)));
        Assert.Equal([("thread", "abc")], p.Looking);
        p.Heard(Phone(T0, null));
        Assert.Empty(p.Looking);
        Assert.True(p.Anyone);
        _time.Advance(TimeSpan.FromSeconds(91));
        Assert.False(p.Anyone);
    }
}
