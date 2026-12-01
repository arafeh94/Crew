using System.Text.Json;
using Crew.Core.Changes;
using Crew.Core.Jira;
using Crew.Core.State;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public class CommentEventTests
{
    private static readonly JiraUser Me = new("me", "Lead");

    private static JiraComment C(string id, JiraUser author, string text, params string[] mentions) =>
        new(id, author, T0.AddMinutes(int.Parse(id)), text, mentions);

    [Fact]
    public void TeamMemberComment_IsCommented()
    {
        var e = ChangeDetector.Comment(Issue(Fred), C("1", Sara, "Looking into it"), [], TestSettings())!;
        Assert.Equal(EventKind.Commented, e.Kind);
        Assert.Equal("Sara", e.Member.DisplayName);
        Assert.Equal(("Sara commented on PROJ-1", "“Looking into it” · Fix login"), EventText.For(e));
        Assert.False(ChangeDetector.ShouldToast(e, TestSettings())); // feed only
    }

    [Fact]
    public void OutsiderOnTeamIssue_IsCommented_ForTheAssignee()
    {
        var e = ChangeDetector.Comment(Issue(Fred), C("1", Outsider, "Any news?"), [], TestSettings())!;
        Assert.Equal(EventKind.Commented, e.Kind);
        Assert.Equal("Fred", e.Member.DisplayName);
    }

    [Fact]
    public void OutsiderOnOutsideIssue_IsIgnored() =>
        Assert.Null(ChangeDetector.Comment(Issue(Outsider), C("1", Outsider, "x"), [], TestSettings()));

    [Fact]
    public void AnswerAfterMyComment_IsReplied_AndToasts()
    {
        var mine = C("1", Me, "@Sara what's left?");
        var e = ChangeDetector.Comment(Issue(Sara), C("2", Sara, "Just the tests"), [mine], TestSettings())!;
        Assert.Equal(EventKind.Replied, e.Kind);
        Assert.Equal("Sara replied on PROJ-1", EventText.For(e).Title);
        Assert.True(ChangeDetector.ShouldToast(e, TestSettings()));
    }

    [Fact]
    public void MentioningMe_IsReplied_EvenFromOutsider() =>
        Assert.Equal(EventKind.Replied, ChangeDetector.Comment(Issue(Outsider), C("1", Outsider, "@Lead can you look", "me"), [], TestSettings())!.Kind);

    [Fact]
    public void MyOwnComment_IsIgnored() =>
        Assert.Null(ChangeDetector.Comment(Issue(Sara), C("1", Me, "x"), [], TestSettings()));

    [Fact]
    public void Snippet_OneLine_Clipped()
    {
        Assert.Equal("a b c", ChangeDetector.Snippet("a\n\n b   c "));
        Assert.Equal(140, ChangeDetector.Snippet(new string('x', 300)).Length);
    }

    [Fact]
    public void Adf_MentionIds()
    {
        var adf = JsonDocument.Parse("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"mention","attrs":{"id":"me","text":"@Lead"}},{"type":"text","text":" hi"},{"type":"mention","attrs":{"id":"me"}}]}]}""").RootElement;
        Assert.Equal(["me"], Adf.MentionIds(adf));
    }
}
