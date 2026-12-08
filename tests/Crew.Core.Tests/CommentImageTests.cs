using System.Text.Json;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class CommentImageTests
{
    private static readonly List<TeamMember> Team = [new("s1", "sam.astor"), new("l1", "Lena Hart")];

    private static UploadFile Png(string name) => new(name, [1, 2, 3], "image/png");

    [Fact]
    public async Task EditAsync_puts_the_new_text_as_wiki_with_its_mentions_and_pictures_kept()
    {
        var jira = new FakeJira();
        await new CommentService(jira).EditAsync("proj-1", "10042", "@sam include some images\n\n[image: shot.png]", Team, ["shot.png"], CancellationToken.None);
        var (method, path, body) = Assert.Single(jira.RawCalls);
        Assert.Equal("PUT", method);
        Assert.Equal("/rest/api/2/issue/PROJ-1/comment/10042", path);
        var wiki = JsonDocument.Parse(body!).RootElement.GetProperty("body").GetString()!;
        Assert.Contains("[~accountid:s1]", wiki); // the mention stays a mention
        Assert.Contains("!shot.png|thumbnail!", wiki); // the picture stays where it was

        jira.RawAnswer = (403, "{\"errorMessages\":[\"You do not have permission to edit the comment.\"]}");
        var refused = await Assert.ThrowsAsync<JiraException>(() =>
            new CommentService(jira).EditAsync("PROJ-1", "10042", "changed", Team, [], CancellationToken.None));
        Assert.Contains("permission", refused.Message);
        await Assert.ThrowsAsync<JiraException>(() => new CommentService(jira).EditAsync("PROJ-1", "10042", "  ", Team, [], CancellationToken.None));
    }

    [Fact]
    public async Task PostAsync_WithoutImages_UsesAdfAsBefore()
    {
        var jira = new FakeJira();
        await new CommentService(jira).PostAsync("proj-1", "hello", Team, CancellationToken.None);
        Assert.Single(jira.Comments);
        Assert.Empty(jira.WikiComments);
        Assert.Empty(jira.Uploaded);
    }

    [Fact]
    public async Task PostAsync_WithImages_UploadsThenPostsWikiWithThumbnails()
    {
        var jira = new FakeJira();
        var posted = await new CommentService(jira).PostAsync("PROJ-1", "@sam see this", Team, CancellationToken.None, [Png("my shot.png"), Png("b.png")]);

        Assert.Equal(2, jira.Uploaded.Count);
        Assert.Empty(jira.Comments);
        var (key, body) = Assert.Single(jira.WikiComments);
        Assert.Equal("PROJ-1", key);
        Assert.StartsWith("[~accountid:s1] see this\n\n!my-shot-", body);
        Assert.Contains("|thumbnail!", body);
        Assert.Contains("!" + jira.Uploaded[1].File.FileName + "|thumbnail!", body);
        Assert.NotEqual(jira.Uploaded[0].File.FileName, jira.Uploaded[1].File.FileName);
        Assert.Equal("w1", posted.Id);
    }

    [Fact]
    public async Task PostAsync_OtherFiles_AreLinkedNotShown()
    {
        var jira = new FakeJira();
        await new CommentService(jira).PostAsync("PROJ-1", "logs attached", Team, CancellationToken.None,
            [Png("a.png"), new UploadFile("report final.pdf", [1], "application/pdf")]);
        var body = jira.WikiComments[0].Body;
        Assert.Matches(@"!a-\d{8}-\d{6}\.png\|thumbnail!", body);
        Assert.Matches(@"\[\^report-final-\d{8}-\d{6}-2\.pdf\]$", body);
    }

    [Fact]
    public void FileCards_ReadAsFileTokens_AndSaveBackAsLinks()
    {
        var adf = JsonDocument.Parse("""
            {"type":"doc","content":[
              {"type":"paragraph","content":[{"type":"text","text":"Logs:"}]},
              {"type":"mediaGroup","content":[{"type":"media","attrs":{"type":"file","alt":"run.log"}},{"type":"media","attrs":{"type":"file"}}]}
            ]}
            """).RootElement;
        var markup = Adf.ToMarkup(adf);
        Assert.Contains("[file: run.log]\n[file]", markup);
        Assert.DoesNotMatch(Adf.ImageTokens, markup);
        Assert.Contains("[file: run.log]", Adf.ToPlainText(adf));
        Assert.Equal("Logs:\n\n[^run.log]", DescriptionService.ToWiki("Logs:\n\n[file: run.log]", Team, new HashSet<string>(["run.log"])));
    }

    [Fact]
    public async Task PostAsync_ImagesOnly_IsAllowed_EmptyIsNot()
    {
        var jira = new FakeJira();
        var svc = new CommentService(jira);
        await svc.PostAsync("PROJ-1", "  ", Team, CancellationToken.None, [Png("a.png")]);
        Assert.Matches(@"^!a-\d{8}-\d{6}\.png\|thumbnail!$", jira.WikiComments[0].Body);
        await Assert.ThrowsAsync<JiraException>(() => svc.PostAsync("PROJ-1", "  ", Team, CancellationToken.None, []));
    }

    [Fact]
    public async Task PostAsync_TooLargeImage_IsRefused()
    {
        var jira = new FakeJira();
        var big = new UploadFile("big.png", new byte[CommentService.MaxImageBytes + 1], "image/png");
        await Assert.ThrowsAsync<JiraException>(() => new CommentService(jira).PostAsync("PROJ-1", "x", Team, CancellationToken.None, [big]));
        Assert.Empty(jira.Uploaded);
    }

    [Fact]
    public void WikiBody_EscapesFormatting_KeepsUnknownMentionsAsText()
    {
        var body = CommentService.WikiBody("a *b* _c_ [d] {e} @nobody @lena!\n# x", Team, []);
        // _c_ is italic and "# x" a heading now (Jira formats); the rest stays escaped text.
        Assert.Equal("a \\*b\\* _c_ \\[d\\] \\{e\\} @nobody [~accountid:l1]\\!\n\nh1. x", body);
    }

    [Theory]
    [InlineData("my shot.png", 0, "my-shot-20261201-091500.png")]
    [InlineData("x.JPG", 1, "x-20261201-091500-2.jpg")]
    [InlineData("###", 0, "image-20261201-091500.png")]
    public void UploadName_IsSafeAndUnique(string original, int index, string expected) =>
        Assert.Equal(expected, CommentService.UploadName(original, "20261201-091500", index));

    [Fact]
    public void ToPlainText_ShowsImagesAsTokens()
    {
        var adf = JsonDocument.Parse("""
            {"type":"doc","content":[
              {"type":"paragraph","content":[{"type":"text","text":"Look:"}]},
              {"type":"mediaSingle","content":[{"type":"media","attrs":{"id":"u1","type":"file","alt":"shot.png"}}]},
              {"type":"mediaSingle","content":[{"type":"media","attrs":{"id":"u2","type":"file"}}]}
            ]}
            """).RootElement;
        var text = Adf.ToPlainText(adf);
        Assert.Equal("Look:\n[image: shot.png][image]", text);
        var tokens = Adf.ImageTokens.Matches(text);
        Assert.Equal(2, tokens.Count);
        Assert.Equal("shot.png", tokens[0].Groups["name"].Value);
        Assert.Equal("", tokens[1].Groups["name"].Value);
    }
}
