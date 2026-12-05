using Crew.Core.Ai;
using Crew.Core.Signals;

namespace Crew.Core.Tests;

public class DecisionEngineTests
{
    private static CrewSignal Signal(string kind, string title, string body = "") => new(kind, title, body, "PROJ-1", false, DateTimeOffset.UtcNow);

    [Fact]
    public void A_signal_goes_to_the_first_switched_on_rule_for_its_kind_and_words()
    {
        var off = new DecisionRule { Enabled = false, Model = "jeff.a" };
        var status = new DecisionRule { Events = [SignalKinds.Status], Model = "jeff.status" };
        var urgent = new DecisionRule { Events = [SignalKinds.Comment], Words = ["urgent"], Model = "jeff.urgent" };
        var anyComment = new DecisionRule { Events = [SignalKinds.Comment], Model = "jeff.comment" };
        var rules = new List<DecisionRule> { off, status, urgent, anyComment };

        Assert.Same(urgent, DecisionEngine.RuleFor(Signal(SignalKinds.Comment, "Sam commented on PROJ-1", "This is URGENT please"), rules));
        Assert.Same(anyComment, DecisionEngine.RuleFor(Signal(SignalKinds.Comment, "Sam commented on PROJ-1", "looks fine"), rules));
        Assert.Same(status, DecisionEngine.RuleFor(Signal(SignalKinds.Status, "PROJ-1 To Do → In Progress"), rules));
        Assert.Null(DecisionEngine.RuleFor(Signal(SignalKinds.TerminalDone, "Terminal finished"), rules));
    }

    [Fact]
    public void A_rule_without_events_or_words_takes_every_signal_but_one_without_a_model_takes_none()
    {
        Assert.NotNull(DecisionEngine.RuleFor(Signal(SignalKinds.Notice, "Anything"), [new DecisionRule { Model = "jeff.x" }]));
        Assert.Null(DecisionEngine.RuleFor(Signal(SignalKinds.Notice, "Anything"), [new DecisionRule()]));
    }

    [Theory]
    [InlineData("flag_perfect (confidence 0.92)", "flag_perfect", 0.92, false)]
    [InlineData("today (confidence 0.40) [abstained: low confidence]", "today", 0.40, true)]
    [InlineData("\"stop\"", "stop", null, false)]
    public void Jeffs_answer_reads_as_value_confidence_and_abstained(string text, string value, double? confidence, bool abstained)
    {
        var a = DecisionEngine.ParseAnswer(text)!;
        Assert.Equal(value, a.Value);
        Assert.Equal(confidence, a.Confidence);
        Assert.Equal(abstained, a.Abstained);
    }

    [Fact]
    public void A_blank_answer_is_none() => Assert.Null(DecisionEngine.ParseAnswer("  "));

    [Fact]
    public void Only_a_sure_answer_is_acted_on()
    {
        Assert.True(DecisionEngine.Sure(new("flag_perfect", 0.8, false), 0.6));
        Assert.False(DecisionEngine.Sure(new("flag_perfect", 0.5, false), 0.6));
        Assert.False(DecisionEngine.Sure(new("flag_perfect", 0.9, true), 0.6));
        Assert.True(DecisionEngine.Sure(new("flag_perfect", null, false), 0.6));
    }

    [Fact]
    public void An_answer_that_is_an_action_is_that_action_else_the_rules_mapping()
    {
        var rule = new DecisionRule { Answers = new() { ["now"] = "flag_notify", ["today"] = "flag_perfect", ["later"] = "not_an_action" } };
        Assert.Equal("flag_report", DecisionEngine.ActionFor(rule, "flag_report"));
        Assert.Equal("flag_notify", DecisionEngine.ActionFor(rule, "NOW"));
        Assert.Null(DecisionEngine.ActionFor(rule, "this week"));
        Assert.Null(DecisionEngine.ActionFor(rule, "later"));
    }

    [Fact]
    public void Each_action_does_its_own_thing_to_the_notification()
    {
        Assert.True(DecisionEngine.Outcome("flag_perfect") is { Important: true, Silent: false } p && p.Tabs.Contains("Focused"));
        Assert.True(DecisionEngine.Outcome("flag_report") is { Important: true } r && r.Tabs.Contains(DecisionEngine.ReportedTab));
        Assert.True(DecisionEngine.Outcome("flag_ignore") is { Read: true, Ignore: true, Delete: false });
        Assert.True(DecisionEngine.Outcome("flag_delete").Delete);
        Assert.False(DecisionEngine.Outcome("flag_notify").Silent);
        Assert.True(DecisionEngine.Notifies("flag_notify"));
        Assert.False(DecisionEngine.Notifies("flag_ignore"));
    }

    [Fact]
    public void The_broadcast_reaches_every_listener_even_after_one_throws()
    {
        var heard = new List<string>();
        void Throws(CrewSignal _) => throw new InvalidOperationException();
        void Hears(CrewSignal s) => heard.Add(s.Title);
        CrewBus.Published += Throws;
        CrewBus.Published += Hears;
        try { CrewBus.Publish(Signal(SignalKinds.Notice, "hello")); }
        finally { CrewBus.Published -= Throws; CrewBus.Published -= Hears; }
        Assert.Equal(["hello"], heard);
    }

    [Fact]
    public void A_model_reads_in_words() =>
        Assert.Equal("agents · after result · next", DecisionEngine.ModelLabel("jeff", "jeff.agents.after-result.next"));
}
