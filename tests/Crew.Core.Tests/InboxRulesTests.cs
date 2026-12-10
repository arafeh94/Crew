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
    public void A_not_condition_needs_its_words_to_be_absent()
    {
        var rule = InboxRule.Of(["→ In Review", "{not} report"])!;
        Assert.False(InboxRules.Matches(rule, Moved, "Report sync")); // in the text
        Assert.True(InboxRules.Matches(rule, Moved, "Login page"));
        Assert.False(InboxRules.Matches(rule, "Ali replied on INSTRUCT-3", "Login page")); // the other one still has to match
        Assert.False(InboxRules.Matches(InboxRule.Of(["{not} -> in review"])!, Moved, ""));
        Assert.True(InboxRules.Matches(InboxRule.Of(["{not} bot"])!, Moved, "")); // alone: everything without it
    }

    [Fact]
    public void A_not_condition_keeps_its_words_and_is_blank_without_any()
    {
        Assert.Equal(["{not} bot", "ok"], InboxRule.Of([" {not}   bot ", "{not}", "ok"])!.Conditions);
        Assert.Null(InboxRule.Of(["{not}  "]));
        Assert.False(InboxRules.Matches(new InboxRule("{not} "), Moved, ""));
        Assert.Equal(("{not} bot", "bot"), (InboxRule.Condition("bot", not: true), InboxRule.WordsOf("{not} bot")));
        Assert.True(InboxRule.IsNot("{not} bot"));
        Assert.False(InboxRule.IsNot(InboxRule.NotAboutMe));
    }

    [Theory]
    [InlineData("contains replied on and not bot", "replied on", "{not} bot")]
    [InlineData("does not contain bot and Sara", "{not} bot", " ", "Sara")]
    [InlineData("is about me and → In Review", "{about me}", "→ In Review")]
    [InlineData("contains Sara and not about me", "Sara", "{not about me}")]
    public void Conditions_read_as_a_sentence(string sentence, params string[] conditions) => Assert.Equal(sentence, InboxRule.Sentence(conditions));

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

    [Fact]
    public void Old_rules_go_to_Focused()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<InboxRule>("{\"Contains\":\"replied on\",\"Action\":\"focus\"}")!;
        Assert.Equal([InboxRule.Focus], old.Actions);
        Assert.Equal(["Focused"], InboxRules.Apply("Ali replied on INSTRUCT-3", "", [old]).Tabs);
    }

    [Fact]
    public void Of_keeps_known_actions_and_names_tabs()
    {
        var rule = InboxRule.Of(["replied on"], [" tab:  Release   notes ", "READ", "fly", "tab:", "tab:mine", "tab:focused", "tab:favorites", "read"])!;
        Assert.Equal(["tab:Release notes", InboxRule.Read, InboxRule.Focus, InboxRule.Favorites], rule.Actions);
        Assert.Equal([InboxRule.Focus], InboxRule.Of(["x"], ["nothing known"])!.Actions);
        Assert.Equal([InboxRule.Focus], InboxRule.Of(["x"])!.Actions);
    }

    [Fact]
    public void Every_matching_rule_acts_until_one_says_stop()
    {
        List<InboxRule> rules =
        [
            InboxRule.Of(["replied on"], [InboxRule.Favorites, InboxRule.Important])!,
            InboxRule.Of(["INSTRUCT-3"], [InboxRule.Focus, InboxRule.Quiet, InboxRule.Stop])!,
            InboxRule.Of(["replied on"], [InboxRule.Delete])!,
            InboxRule.Of(["→ Done"], [InboxRule.Read, InboxRule.Ignore])!,
        ];
        var reply = InboxRules.Apply("Ali replied on INSTRUCT-3", "", rules);
        Assert.Equal(["Favorites", "Focused"], reply.Tabs);
        Assert.True(reply.Important && reply.Quiet);
        Assert.False(reply.Delete); // the stop came first
        Assert.False(reply.Silent);

        var other = InboxRules.Apply("Ali replied on INSTRUCT-9", "", rules);
        Assert.True(other.Delete && other.Silent);

        var done = InboxRules.Apply("Sara moved INSTRUCT-1: In Review → Done", "", rules);
        Assert.True(done.Read && done.Ignore && done.Silent);
        Assert.Empty(done.Tabs);

        Assert.Same(InboxRules.Outcome.None, InboxRules.Apply(Moved, "", rules));
    }

    [Fact]
    public void Tabs_are_the_rules_own_besides_Focused()
    {
        List<InboxRule> rules = [new("a"), InboxRule.Of(["b"], ["tab:Releases", InboxRule.Favorites])!, InboxRule.Of(["c"], ["tab:releases"])!];
        Assert.Equal(["Releases", "Favorites"], InboxRules.Tabs(rules));
    }

    private static readonly (string Title, string Body)[] Sample =
    [
        ("Sara replied on INSTRUCT-412", "Pushed the fix, can you retest?"),
        ("Omar moved INSTRUCT-398: In Progress → In Review", ""),
        ("Build failed on main", "weekly digest"),
    ];

    [Fact]
    public void MatchRules_needs_every_word_ignoring_case()
    {
        List<InboxRule> rules = [InboxRule.Of(["REPLIED ON", "instruct-412"])!, InboxRule.Of(["replied on", "INSTRUCT-398"])!];
        var caught = InboxRules.MatchRules(rules, Sample);
        Assert.Equal([0], caught[0]);
        Assert.Empty(caught[1]);
    }

    [Fact]
    public void MatchRules_skips_switched_off_rules()
    {
        List<InboxRule> rules = [InboxRule.Of(["build failed"])! with { Enabled = false }, InboxRule.Of(["main"])!];
        var caught = InboxRules.MatchRules(rules, Sample);
        Assert.Empty(caught[0]);
        Assert.Equal([2], caught[1]);
        Assert.Equal(InboxRules.Outcome.None, InboxRules.Apply("Build failed on main", "", [rules[0]]));
    }

    [Fact]
    public void MatchRules_runs_in_order_and_a_stop_ends_it()
    {
        List<InboxRule> rules =
        [
            InboxRule.Of(["INSTRUCT"], [InboxRule.Important])!,
            InboxRule.Of(["In Review"], [InboxRule.Favorites, InboxRule.Stop])!,
            InboxRule.Of(["INSTRUCT"], [InboxRule.Read])!,
        ];
        var caught = InboxRules.MatchRules(rules, Sample);
        Assert.Equal([0, 1], caught[0]); // every match applies, top first
        Assert.Equal([1], caught[1]);
        Assert.Equal([0], caught[2]); // the move stopped at rule 2
    }

    [Fact]
    public void Rules_saved_before_the_switch_are_on()
    {
        var rule = System.Text.Json.JsonSerializer.Deserialize<InboxRule>("""{"Contains":"replied on","Action":"focus"}""")!;
        Assert.True(rule.Enabled);
    }
}
