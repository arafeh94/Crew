using System.Text.Json;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class DescriptionTests
{
    private static readonly TeamMember[] Team = [new("s1", "Sam Astor")];

    [Fact]
    public void ToWiki_KnownImagesBecomeThumbnails_UrlsAndMentionsKept()
    {
        var text = "@Sam Astor see https://x.io/a_b~c and **this**\n\n[image: shot_1.png]\n\n[image: gone.png]";
        var wiki = DescriptionService.ToWiki(text, Team, new HashSet<string>(["shot_1.png"]));
        Assert.Equal("[~accountid:s1] see https://x.io/a_b~c and *this*\n\n!shot_1.png|thumbnail!\n\n\\[image: gone.png\\]", wiki);
    }

    [Fact]
    public async Task Save_KeepsBold()
    {
        var jira = new FakeJira();
        await new DescriptionService(jira).SaveAsync("PROJ-1", "we need someone **creative** !!soon!!", Team, [], [], CancellationToken.None);
        Assert.Equal("we need someone *creative* soon", Assert.Single(jira.WikiDescriptions).Item2);
    }

    [Fact]
    public async Task Save_UploadsOnlyImagesStillInTheText()
    {
        var jira = new FakeJira();
        var kept = new UploadFile("new-1.png", [1], "image/png");
        var removed = new UploadFile("new-2.png", [2], "image/png");
        await new DescriptionService(jira).SaveAsync("PROJ-1", "Fix it\n[image: new-1.png]\n[image: old.png]", Team, ["old.png"], [kept, removed], CancellationToken.None);
        Assert.Equal("new-1.png", Assert.Single(jira.Uploaded).File.FileName);
        var (_, body) = Assert.Single(jira.WikiDescriptions);
        Assert.Equal("Fix it\n!new-1.png|thumbnail!\n!old.png|thumbnail!", body);
    }

    [Fact]
    public async Task Save_UploadsAPastedTextFileAndLinksIt()
    {
        var jira = new FakeJira();
        var log = new UploadFile("pasted-text-1.txt", [65], "text/plain");
        await new DescriptionService(jira).SaveAsync("PROJ-1", "The log:\n[file: pasted-text-1.txt]", Team, [], [log], CancellationToken.None);
        Assert.Equal("pasted-text-1.txt", Assert.Single(jira.Uploaded).File.FileName);
        var (_, body) = Assert.Single(jira.WikiDescriptions);
        Assert.Equal("The log:\n[^pasted-text-1.txt]", body);
    }

    [Fact]
    public void ToWiki_TextBoxLineEndings_KeepParagraphs()
    {
        var wiki = DescriptionService.ToWiki("First line.\r\rSecond line.\rSame paragraph.", Team, new HashSet<string>());
        Assert.Equal("First line.\n\nSecond line.\nSame paragraph.", wiki);
    }

    [Fact]
    public void Writer_PutsBackDroppedImages()
    {
        Assert.Equal("Better text.\n\n[image: a.png]", DescriptionWriter.KeepImages("text [image: a.png]", "Better text."));
        Assert.Equal("x [image: a.png] y", DescriptionWriter.KeepImages("[image: a.png]", "x [image: a.png] y"));
    }

    [Fact]
    public void AdfLink_KeepsItsAddress()
    {
        var adf = JsonDocument.Parse("""
            {"type":"doc","content":[{"type":"paragraph","content":[
              {"type":"text","text":"the spec","marks":[{"type":"link","attrs":{"href":"https://x.io/spec"}}]},
              {"type":"text","text":" and "},
              {"type":"text","text":"https://x.io/a","marks":[{"type":"link","attrs":{"href":"https://x.io/a"}}]}]}]}
            """).RootElement;
        Assert.Equal("[the spec](https://x.io/spec) and https://x.io/a", Adf.ToMarkup(adf));
    }
}
