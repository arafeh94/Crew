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
