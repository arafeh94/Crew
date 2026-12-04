using Crew.Core.Changes;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class InboxRulesTests
{
    private const string Moved = "Sara moved INSTRUCT-12: In Progress → In Review";

    [Theory]
    [InlineData("→ In Review")]
    [InlineData("-> in review")]
    [InlineData("to In Review")]
    [InlineData("  moved   INSTRUCT-12 ")]
    [InlineData("report sync")] // in the text, not the title
    public void Matches_words_in_the_title_or_text(string words) =>
        Assert.True(InboxRules.Matches(new InboxRule(words), Moved, "Report sync"));

    [Theory]
    [InlineData("→ Done")]
    [InlineData("In Review → ")] // moved into review, not out of it
    [InlineData("")]
    [InlineData("   ")]
    public void Ignores_other_words(string words) =>
        Assert.False(InboxRules.Matches(new InboxRule(words), Moved, "Report sync"));

    [Fact]
    public void Focused_when_any_rule_matches()
    {
        List<InboxRule> rules = [new("→ Done"), new("replied on")];
        Assert.True(InboxRules.IsFocused("Ali replied on INSTRUCT-3", "“ok” · Login", rules));
        Assert.False(InboxRules.IsFocused(Moved, "Report sync", rules));
        Assert.False(InboxRules.IsFocused(Moved, "Report sync", []));
    }

    [Fact]
    public void Every_condition_must_match()
    {
        var rule = new InboxRule("→ In Review", InboxRule.Focus, ["INSTRUCT-12", "report"]);
        Assert.True(InboxRules.Matches(rule, Moved, "Report sync")); // the last one is in the text
        Assert.False(InboxRules.Matches(rule, "Sara moved INSTRUCT-9: In Progress → In Review", "Report sync"));
        Assert.False(InboxRules.Matches(rule, Moved, "Login page"));
    }

    [Fact]
    public void Blank_conditions_are_left_out()
    {
        Assert.True(InboxRules.Matches(new InboxRule("", InboxRule.Focus, ["  ", "In Review"]), Moved, ""));
        Assert.False(InboxRules.Matches(new InboxRule(" ", InboxRule.Focus, [""]), Moved, ""));
    }

    [Fact]
    public void Of_keeps_the_conditions_with_words()
    {
        var rule = InboxRule.Of([" replied on ", "", "INSTRUCT-4"])!;
        Assert.Equal(["replied on", "INSTRUCT-4"], rule.Conditions);
        Assert.Equal(["one"], InboxRule.Of(["", "one"])!.Conditions);
        Assert.Null(InboxRule.Of(["", "  "]));
    }

    [Theory]
    [InlineData(Moved, "→ In Review")]
    [InlineData("Fred moved Sara's INSTRUCT-9: To Do → In Progress", "→ In Progress")]
    [InlineData("INSTRUCT-4 assigned to Sara", "assigned to Sara")]
    [InlineData("Sara unassigned from INSTRUCT-4", "unassigned from")]
    [InlineData("Ali replied on INSTRUCT-3", "replied on")]
    [InlineData("Ali commented on INSTRUCT-3", "commented on")]
    [InlineData("Sara started INSTRUCT-7", "started")]
    [InlineData("Crew update ready", "Crew update ready")]
    public void Suggests_the_kind_of_change(string title, string words) => Assert.Equal(words, InboxRules.Suggest(title));

    [Fact]
    public void Suggestion_matches_its_notification() =>
        Assert.True(InboxRules.Matches(new InboxRule(InboxRules.Suggest(Moved)), Moved, ""));
}
