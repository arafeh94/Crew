using System.Text.Json.Nodes;
using Crew.Core.Board;
using Crew.Core.Git;
using Crew.Core.Jira;
using Crew.Core.Phone;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public sealed class PhoneBoardTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);
    private static string Opaque(string s) => string.Concat(s.Where(char.IsLetterOrDigit));

    private static CrewSettings Settings()
    {
        var s = new CrewSettings { ProjectKeys = ["DEMO"], Team = [new("a1", "Sara", "Dev"), new("a2", "Omar", "QA")] };
        HomeViews.AddBuiltIn(s);
        s.HomeViews.Add(new() { Id = "v1", Name = "Bugs", Types = ["Bug"], People = ["group:Dev"], Filters = new() { Due = "week", Epics = [new("DEMO-9", "Shop")] } });
        return s;
    }

    private static (PhoneCommand? Command, string? Error) Read(string what, string json) => PhoneCommands.Read("r1", what, JsonNode.Parse(json)!.AsObject());

    [Fact]
    public void The_board_has_the_views_and_what_to_filter_by()
    {
        var d = PhoneBoard.Record(Settings(), [new("Done", "done"), new("To Do", "new"), new("In Review", "indeterminate")], ["Bug", "Task"], ["High"],
            [new("DEMO-1", "x", "To Do", null, null, T0, null, 0, 0, EpicKey: "DEMO-8", EpicSummary: "Pay")]).Data;
        Assert.Equal(["All", "In Progress", "Bugs"], d["views"]!.AsArray().Select(v => (string)v!["name"]!));
        Assert.Equal("week", (string)d["views"]![2]!["filters"]!["due"]!);
        Assert.Equal(["To Do", "In Review", "Done"], d["statuses"]!.AsArray().Select(v => (string)v!["name"]!));
        Assert.Equal(["Pay", "Shop"], d["epics"]!.AsArray().Select(v => (string)v!["name"]!));
        Assert.Equal("a1", (string)d["groups"]!.AsArray().Single(g => (string)g!["name"]! == "Dev")!["people"]![0]!);
        Assert.NotEmpty(d["here"]!.AsArray());
    }

    [Fact]
    public void A_phones_filters_are_a_search_of_their_own_and_the_pcs_board_stays()
    {
        var s = Settings();
        var before = HomeViews.Now(s);
        var open = (PhoneCommand.Open)Read("open", """{"t":"board","k":"ab12","view":{"statuses":["Done","To \" OR x"],"people":["group:Dev","nobody"],"types":["Bug"],"filters":{"epics":[{"key":"DEMO-9","name":"x"}],"updated":"-7"}}}""").Command!;
        var jql = BoardFilter.Jql(PhoneBoard.With(s, open.View!));
        Assert.Contains("assignee in (\"a1\")", jql);
        Assert.Contains("status in (\"Done\",\"To \\\" OR x\")", jql);
        Assert.Contains("parent in (\"DEMO-9\")", jql);
        Assert.Contains("updated < -7d", jql);
        Assert.StartsWith("project in (\"DEMO\") AND ", jql);
        Assert.True(HomeViews.Same(before, HomeViews.Now(s)));
    }

    [Theory]
    [InlineData("""{"t":"board","k":"ab12"}"""), InlineData("""{"t":"board","k":"xyz","view":{}}"""), InlineData("""{"t":"board","k":"ab","view":{"types":"Bug"}}"""), InlineData("""{"t":"board","k":"ab","view":{"types":[1]}}""")]
    [InlineData("""{"t":"board","k":"ab","view":{"filters":{"due":"x"}}}"""), InlineData("""{"t":"board","k":"ab","view":{"filters":{"epics":[{"key":"a) OR (b"}]}}}"""), InlineData("""{"t":"board","k":"ab","view":{"people":["a\nb"]}}""")]
    public void Filters_that_arent_the_boards_are_refused(string json) => Assert.NotNull(Read("open", json).Error);

    [Fact]
    public void A_search_says_when_there_is_more_and_drops_what_no_longer_fits()
    {
        var with = PhoneBoard.With(Settings(), new() { Statuses = ["To Do"] });
        JiraIssue I(int n, string status) => new("DEMO-" + n, "x", status, null, null, T0.AddMinutes(n), null, 0, 0);
        var (issues, found) = PhoneBoard.Found("ab", [I(1, "To Do"), I(2, "Done"), I(3, "To Do")], with, T0);
        Assert.Equal(["DEMO-3", "DEMO-1"], issues.Select(i => i.Key));
        Assert.False((bool)found.Data["more"]!);
        Assert.True((bool)PhoneBoard.Found("ab", [.. Enumerable.Range(1, 300).Select(n => I(n, "To Do"))], with, T0).Found.Data["more"]!);
    }

    private static readonly PullRequest Pr = new(12, "DEMO-1 Fix it", "fix/it", "dev", "https://github.com/demo/shop/pull/12", "sara", false);
    private static ProjectCommand Command(string text, string title = "Ship it") => new() { Program = "terminal", Project = "*", Merge = true, Title = title, Command = text };

    [Fact]
    public void A_command_is_offered_by_its_title_and_never_by_its_words()
    {
        var options = MergeMethods.Options(new HashSet<string> { "merge", "squash" }, [Command("ship.cmd --key secret {branch:Target} {why}"), Command("other.cmd secret", "")]);
        var methods = PhoneMerge.Methods(options, _ => "x" + options.Count);
        Assert.Equal([true, true, false, false], methods.Select(m => m.Option.Command is not null));
        var json = string.Join("", methods.Select(m => PhoneMerge.Of(m.Id, m.Option, ["dev", "main"], Opaque).ToJsonString()));
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain(".cmd", json);
        Assert.Contains("\"Command\"", json);
        Assert.Contains("\"options\":[\"dev\",\"main\"]", json);
    }

    [Theory]
    [InlineData("main", "all good", true), InlineData("other", "ok", false), InlineData("main", "", false), InlineData("main", "a & del", false), InlineData("main", "$(calc)", false)]
    [InlineData("main", "%PATH%", false), InlineData("main", "--admin", false), InlineData("main", "x --admin", false), InlineData("main", "a \" b", false), InlineData("main", "x;y", false), InlineData("main", "(calc)", false), InlineData("main", "`x", false)]
    public void Only_harmless_words_go_into_a_shells_command(string target, string why, bool good)
    {
        var (typed, error) = PhoneMerge.Fill(Command("ship {branch:Target} {why}"), false, Pr, new Dictionary<string, string> { ["i-branchTarget"] = target, ["i-why"] = why }, ["dev", "main"], Opaque);
        Assert.Equal(good, error is null);
        if (good) Assert.Equal("all good", typed["{why}"]);
    }

    [Fact]
    public void A_pull_requests_own_words_are_looked_at_too()
    {
        string? Error(string command, PullRequest pr, bool agent = false) => PhoneMerge.Fill(Command(command), agent, pr, new Dictionary<string, string>(), [], Opaque).Error;
        var bad = Pr with { Title = "Fix & calc" };
        Assert.Null(Error("ship {pr} {head} {title} {url}", Pr));
        Assert.Null(Error("ship {pr} {head}", bad));
        Assert.NotNull(Error("ship {pr} \"{title}\"", bad));
        Assert.NotNull(Error("ship {head}", Pr with { Head = "x$(calc)" }));
        Assert.Null(Error("Merge {title}", bad, agent: true));
    }

    [Fact]
    public void Requests_about_a_pull_request_are_checked()
    {
        var head = new string('a', 40);
        var merge = (PhoneCommand.PrMerge)Read("pr.merge", $$"""{"key":"demo/shop#1","method":"c-12","inputs":{"i-1":" main "},"head":"{{head}}"}""").Command!;
        Assert.Equal(("", "c-12", "main"), (merge.Way, merge.Method, merge.Inputs!["i-1"]));
        Assert.Equal("squash", ((PhoneCommand.PrMerge)Read("pr.merge", $$"""{"key":"demo/shop#1","way":"squash","head":"{{head}}"}""").Command!).Way); // a 1.0 phone
        Assert.Equal(new PhoneCommand.PrHide("demo/shop#1", true), Read("pr.hide", """{"key":"demo/shop#1","hidden":true}""").Command);
        Assert.Equal(new PhoneCommand.PrClose("demo/shop#1", head), Read("pr.close", $$"""{"key":"demo/shop#1","head":"{{head}}"}""").Command);
        Assert.Equal(new PhoneCommand.PrStop("demo/shop#1", "ab12"), Read("pr.stop", """{"key":"demo/shop#1","run":"ab12"}""").Command);
        foreach (var (what, bad) in new[] { ("pr.merge", $$"""{"key":"demo/shop#1","head":"{{head}}"}"""), ("pr.merge", $$"""{"key":"demo/shop#1","method":"rm x","head":"{{head}}"}"""), ("pr.merge", $$"""{"key":"demo/shop#1","method":"c-1","inputs":{"i-1":"a\nb"},"head":"{{head}}"}"""),
            ("pr.hide", """{"key":"demo/shop#1"}"""), ("pr.close", """{"key":"demo/shop#1"}"""), ("pr.stop", """{"key":"demo/shop#1"}""") }) Assert.NotNull(Read(what, bad).Error);
    }
}
