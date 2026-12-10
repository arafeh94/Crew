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

    [Theory]
    [InlineData("Couldn't merge #12", "web: conflicts")]
    [InlineData("#12 merged into dev", "web · Export")]
    [InlineData("Your Jira token has probably expired", "Make a new one")]
    [InlineData("3 things need you", "")]
    [InlineData("Crew updated", "Now on version 1.0.343.")]
    [InlineData("Teams clock", "Couldn't clock you in")]
    [InlineData("Standup in 5 minutes", "A widget's note")]
    public void Not_about_me_never_catches_crews_own_messages(string title, string body)
    {
        var rule = new InboxRule(InboxRule.NotAboutMe, InboxRule.Ignore);
        Assert.False(InboxRules.Matches(rule, title, body, Me));
        Assert.Same(InboxRules.Outcome.None, InboxRules.Apply(title, body, [rule], Me));
    }

    [Fact]
    public void My_name_anywhere_in_it_makes_it_about_me()
    {
        const string title = "Sara commented on INSTRUCT-12", body = "“ask mohamad arafeh first” · Export";
        Assert.True(InboxRules.Matches(new InboxRule(InboxRule.AboutMe), title, body, Me));
        Assert.False(InboxRules.Matches(DeleteNotMine, title, body, Me));
        Assert.True(InboxRules.Matches(DeleteNotMine, title, "“ask Bo first” · Export", Me));
        Assert.False(InboxRules.Matches(new InboxRule(InboxRule.AboutMe), title, "", Me));
    }

    [Fact]
    public void Every_team_change_crew_writes_is_caught()
    {
        var (sara, bo) = (new Crew.Core.Jira.JiraUser("1", "Sara"), new Crew.Core.Jira.JiraUser("2", "Bo"));
        foreach (var kind in Enum.GetValues<Crew.Core.State.EventKind>().Where(k => k is not (Crew.Core.State.EventKind.Notice or Crew.Core.State.EventKind.Replied)))
            foreach (var actor in new[] { sara, bo })
            {
                var (title, body) = EventText.For(new Crew.Core.State.CrewEvent("1", "INSTRUCT-12", "Export", kind, sara, actor, "To Do", "In Review", DateTimeOffset.Now, false));
                Assert.True(InboxRules.Matches(DeleteNotMine, title, body, Me), title);
            }
        Assert.True(InboxRules.Matches(DeleteNotMine, EventText.Batch(12).Title, "", Me));
    }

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
