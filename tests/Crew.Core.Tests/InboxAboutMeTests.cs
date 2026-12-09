using Crew.Core.Changes;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class InboxAboutMeTests
{
    private const string Me = "Mohamad Arafeh";
    private static readonly InboxRule DeleteNotMine = new(InboxRule.NotAboutMe, InboxRule.Delete);

    [Theory]
    [InlineData("Sara moved INSTRUCT-12: In Progress → In Review")]          // a teammate's task
    [InlineData("Sara commented on INSTRUCT-12")]                            // someone else's thread
    [InlineData("INSTRUCT-9 assigned to Sara")]
    public void Not_about_me_deletes_what_isnt_mine(string title)
    {
        var o = InboxRules.Apply(title, "", [DeleteNotMine], Me);
        Assert.True(o.Delete);
        Assert.True(o.Silent);
    }

    [Theory]
    [InlineData("INSTRUCT-9 assigned to Mohamad Arafeh")]
    [InlineData("Sara moved Mohamad Arafeh's INSTRUCT-12: In Progress → In Review")]
    [InlineData("Mohamad Arafeh started INSTRUCT-3")]
    [InlineData("Sara replied on INSTRUCT-12")]
    public void Not_about_me_keeps_what_is_mine(string title) =>
        Assert.False(InboxRules.Apply(title, "", [DeleteNotMine], Me).Delete);

    [Fact]
    public void Not_about_me_matches_nothing_while_my_name_is_unknown() =>
        Assert.False(InboxRules.Apply("Sara commented on INSTRUCT-12", "", [DeleteNotMine], me: null).Delete);

    [Fact]
    public void About_me_joins_words_like_any_condition()
    {
        var rule = new InboxRule(InboxRule.AboutMe, InboxRule.Important, And: ["In Review"]);
        Assert.True(InboxRules.Matches(rule, "Sara moved Mohamad Arafeh's INSTRUCT-12: In Progress → In Review", "", Me));
        Assert.False(InboxRules.Matches(rule, "Sara moved Mohamad Arafeh's INSTRUCT-12: To Do → In Progress", "", Me));
        Assert.False(InboxRules.Matches(rule, "Sara moved Bo's INSTRUCT-12: In Progress → In Review", "", Me));
    }

    [Fact]
    public void A_rule_keeps_its_about_me_condition_and_reads_it_in_words()
    {
        var rule = InboxRule.Of([InboxRule.NotAboutMe], [InboxRule.Delete])!;
        Assert.Equal([InboxRule.NotAboutMe], rule.Conditions);
        Assert.Equal("not about me", InboxRule.Describe(rule.Contains));
        Assert.True(InboxRule.IsAboutMe(rule.Contains));
        Assert.False(InboxRule.IsAboutMe("about me")); // typed words stay words
    }

    [Fact]
    public void Counting_in_Settings_uses_my_name_too()
    {
        var caught = InboxRules.MatchRules([DeleteNotMine], [("Sara commented on INSTRUCT-12", ""), ("Sara replied on INSTRUCT-12", "")], Me);
        Assert.Equal([0], caught[0]);
    }
}
