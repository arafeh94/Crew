using System.Text.Json;
using Crew.Core.Jira;

namespace Crew.Core.Tests;

public class MarkupTests
{
    private static Adf.Mention? Sam(string w) => w.Equals("sam", StringComparison.OrdinalIgnoreCase) ? new Adf.Mention("s1", "sam.astor") : null;

    private const string Sample = "@sam add `config` to **membership**:\n\n- column `config`\n- helper `have('x')`\n\n1. first\n2. second\n\n```python\ndef have(p):\n    return p in perms\n```";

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
}
