using System.Text.Json;
using Crew.Core.Jira;

namespace Crew.Core.Tests;

public class MarkupTests
{
    private static Adf.Mention? Sam(string w) => w.Equals("sam", StringComparison.OrdinalIgnoreCase) ? new Adf.Mention("s1", "sam.astor") : null;

    private const string Sample = "@sam add `config` to **membership**:\n\n- column `config`\n- helper `have('x')`\n\n1. first\n2. second\n\n```python\ndef have(p):\n    return p in perms\n```";

    [Fact]
    public void Numbered_items_apart_count_on()
    {
        var lists = Markup.Parse("1. Where?\n\n2. When?\nText\n3) Who?\n4) Why?").OfType<Markup.OrderedList>().ToList();
        Assert.Equal([1, 2, 3], lists.Select(l => l.Start));
        Assert.Equal(["Who?", "Why?"], lists[2].Items);
    }

    [Theory]
    [InlineData("Got it.\n\n**Sta", "Got it.\n\n**Sta**")]
    [InlineData("**Stats:** the top", "**Stats:** the top")]
    [InlineData("a **", "a")]
    [InlineData("a *", "a")]
    [InlineData("**Stats:*", "**Stats:**")]
    [InlineData("run `git lo", "run `git lo`")]
    [InlineData("**run `git", "**run `git`**")]
    [InlineData("`a ** b` and", "`a ** b` and")]
    [InlineData("```\nx = `", "```\nx = `")]
    public void Text_still_being_written_closes_its_open_marks(string soFar, string shown) => Assert.Equal(shown, Markup.CloseOpen(soFar));

    [Fact]
    public void Parse_FindsParagraphsListsAndCode()
    {
        var blocks = Markup.Parse(Sample);
        Assert.IsType<Markup.Paragraph>(blocks[0]);
        Assert.Equal(["column `config`", "helper `have('x')`"], ((Markup.BulletList)blocks[1]).Items);
        Assert.Equal(["first", "second"], ((Markup.OrderedList)blocks[2]).Items);
        var code = (Markup.CodeBlock)blocks[3];
        Assert.Equal("python", code.Language);
        Assert.Equal("def have(p):\n    return p in perms", code.Text);
    }

    [Fact]
    public void ToAdf_UsesRealJiraFormatting()
    {
        var doc = JsonDocument.Parse(JsonSerializer.Serialize(Markup.ToAdf(Sample, Sam))).RootElement.GetProperty("content");
        var p = doc[0].GetProperty("content");
        Assert.Equal("mention", p[0].GetProperty("type").GetString());
        Assert.Equal("config", p[2].GetProperty("text").GetString());
        Assert.Equal("code", p[2].GetProperty("marks")[0].GetProperty("type").GetString());
        Assert.Equal("strong", p[4].GetProperty("marks")[0].GetProperty("type").GetString());
        Assert.Equal("bulletList", doc[1].GetProperty("type").GetString());
        Assert.Equal("orderedList", doc[2].GetProperty("type").GetString());
        Assert.Equal("codeBlock", doc[3].GetProperty("type").GetString());
        Assert.Equal("python", doc[3].GetProperty("attrs").GetProperty("language").GetString());
    }

    [Fact]
    public void ToWiki_UsesWikiFormatting()
    {
        var wiki = Markup.ToWiki(Sample, Sam);
        Assert.Equal(
            "[~accountid:s1] add {{config}} to *membership*:\n\n* column {{config}}\n* helper {{have('x')}}\n\n# first\n# second\n\n{code:python}\ndef have(p):\n    return p in perms\n{code}",
            wiki);
    }

    [Fact]
    public void ToWiki_UnknownLanguage_PlainCodeBlock() =>
        Assert.Equal("{code}\nx\n{code}", Markup.ToWiki("```weird\nx\n```", _ => null));

    [Fact]
    public void AdfToMarkup_RoundTripsFormatting()
    {
        var adf = JsonDocument.Parse(JsonSerializer.Serialize(Markup.ToAdf(Sample, Sam))).RootElement;
        Assert.Equal(Sample.Replace("@sam", "@sam.astor"), Adf.ToMarkup(adf));
    }

    /// <summary>A bullet list as Jira hands back wiki "* (/) a": an emoji, then the text.</summary>
    private static JsonElement Bullets(params string[][] items) => JsonDocument.Parse(JsonSerializer.Serialize(new
    {
        type = "doc",
        content = new[]
        {
            new
            {
                type = "bulletList",
                content = items.Select(parts => new
                {
                    type = "listItem",
                    content = new[]
                    {
                        new
                        {
                            type = "paragraph",
                            content = parts.Select(x => x.StartsWith(':') && x.EndsWith(':')
                                ? (object)new { type = "emoji", attrs = new { shortName = x, text = x } }
                                : new { type = "text", text = x }).ToArray(),
                        },
                    },
                }).ToArray(),
            },
        },
    })).RootElement;

    [Fact]
    public void AdfToMarkup_reads_check_mark_bullets_as_checklist_boxes()
    {
        var adf = Bullets([":check_mark:", " Done thing"], [":question:", " Open thing"], [":check_mark:", " :check_mark: Twice"], ["Plain"]);
        Assert.Equal("- [x] Done thing\n- [ ] Open thing\n- [x] Twice\n- Plain", Adf.ToMarkup(adf).Trim().Replace("\r\n", "\n"));
    }

    [Fact]
    public void A_ticked_box_survives_the_save_to_Jira_and_back()
    {
        // Saved as wiki "* (/) a", read back as a check-mark emoji bullet: still a tick, and SetCheck can clear it.
        Assert.Contains("* (/) a", Markup.ToWiki("- [x] a", _ => null));
        var read = Adf.ToMarkup(Bullets([":check_mark:", " a"])).Trim();
        Assert.Equal("- [x] a", read);
        Assert.Equal("- [ ] a", Crew.Core.Issues.DescriptionBlocks.SetCheck(read, 0, false));
    }
}
