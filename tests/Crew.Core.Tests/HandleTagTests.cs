using Crew.Core.Issues;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class HandleTagTests
{
    private static readonly TeamMember[] Team =
    [
        new("a1", "Mohammad Ahmad"),
        new("b1", "mohammad.yehya"),
        new("c1", "Sam Astor"),
    ];

    [Fact]
    public void FullNameWithSpaces_BecomesHandle()
    {
        var handle = Handles.For(Team).Single(kv => kv.Value.AccountId == "a1").Key;
        var text = Handles.Tag("@Mohammad Ahmad could you post an update?", Team);
        Assert.Equal($"@{handle} could you post an update?", text);
        Assert.Equal("a1", Assert.Single(CommentService.Mentioned(text, Team)).AccountId);
    }

    [Fact]
    public void OtherText_Unchanged()
    {
        Assert.Equal("@sam thanks, Mohammad Ahmad said ok", Handles.Tag("@sam thanks, Mohammad Ahmad said ok", Team));
        Assert.Equal("@Sam Astorx", Handles.Tag("@Sam Astorx", Team));
    }
}

public class MeHandleTests
{
    [Fact]
    public void AtMe_ResolvesToSignedInUser_InParserAndComments()
    {
        TeamMember[] team = [new("s1", "Sam Astor")];
        var old = Handles.Me;
        try
        {
            Handles.Me = null;
            Assert.NotNull(Handles.Resolve("me", team).Error);
            Handles.Me = new TeamMember("me1", "Lead Person");
            Assert.Equal("me1", Handles.Resolve("me", team).Member!.AccountId);
            Assert.Contains(Handles.Suggest("m", team), x => x.Handle == "me");
            var (cmd, err) = QuickIssueParser.Parse("@task @me \"check the logs\"", team);
            Assert.Null(err);
            Assert.Equal("me1", cmd!.Assignee!.AccountId);
            Assert.Equal("me1", Assert.Single(CommentService.Mentioned("@me please look", team)).AccountId);
        }
        finally { Handles.Me = old; }
    }
}
