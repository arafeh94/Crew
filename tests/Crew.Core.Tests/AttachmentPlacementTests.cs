using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.Core.Tests;

public class AttachmentPlacementTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static IssueDetail Issue(string description, IReadOnlyList<IssueComment> comments, params JiraAttachment[] files) =>
        new("PROJ-1", "S", "To Do", null, "Task", null, null, null, T0, T0, null, description, comments, comments.Count, files);

    private static JiraAttachment File(string id, string name) => new(id, name, null, 1000);

    [Fact]
    public void Loose_AreTheAttachmentsNoTextShows()
    {
        var comment = new IssueComment(null, T0.AddHours(1), "see [file: log.txt] and [image]");
        var issue = Issue("before [image: design.png]", [comment],
            File("10", "design.png"), File("11", "paste.png"), File("12", "log.txt"), File("13", "spec.pdf"), File("14", "photo.jpg"));

        var p = AttachmentPlacement.Of(issue);

        Assert.Equal(["spec.pdf", "photo.jpg"], p.Loose.Select(a => a.FileName));
        Assert.Equal("paste.png", Assert.Single(p.UnnamedImages[comment]).FileName);
        Assert.Empty(p.UnnamedImages[issue.Description]);
    }

    [Fact]
    public void Loose_InUploadOrder_AndAllWhenThereIsNoText()
    {
        var p = AttachmentPlacement.Of(Issue("", [], File("30", "b.zip"), File("4", "a.png"), File("100", "c.pdf")));
        Assert.Equal(["a.png", "b.zip", "c.pdf"], p.Loose.Select(a => a.FileName));
    }

    [Fact]
    public void UnnamedTokens_TakeImagesAndFilesInOrder_DescriptionFirst()
    {
        var older = new IssueComment(null, T0.AddHours(1), "[image]");
        var newer = new IssueComment(null, T0.AddHours(2), "[file] [image]");
        // Comments arrive newest first; placement goes oldest first.
        var issue = Issue("[image]", [newer, older],
            File("1", "one.png"), File("2", "two.png"), File("3", "three.png"), File("4", "doc.pdf"), File("5", "spare.png"));

        var p = AttachmentPlacement.Of(issue);

        Assert.Equal("one.png", Assert.Single(p.UnnamedImages[issue.Description]).FileName);
        Assert.Equal("two.png", Assert.Single(p.UnnamedImages[older]).FileName);
        Assert.Equal("three.png", Assert.Single(p.UnnamedImages[newer]).FileName);
        Assert.Equal("doc.pdf", Assert.Single(p.UnnamedFiles[newer]).FileName);
        Assert.Equal("spare.png", Assert.Single(p.Loose).FileName);
    }
}
