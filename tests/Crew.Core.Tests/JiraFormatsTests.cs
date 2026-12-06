using System.Text.Json;
using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.Core.Tests;

/// <summary>Jira's formatting (headings, marks, quotes, rules, task lists, tables, panels, expands, dates) read into
/// Crew's Markup, drawn as blocks, and written back to Jira without loss.</summary>
public class JiraFormatsTests
{
    [Fact]
    public async Task Updated_is_one_small_read_of_the_issue()
    {
        var jira = new Fakes.FakeJira { RawAnswer = (200, """{"key":"PROJ-1","fields":{"updated":"2026-12-06T10:16:48.233+0200"}}""") };
        IJiraClient client = jira;
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 8, 16, 48, 233, TimeSpan.Zero), await client.UpdatedAsync("PROJ-1", CancellationToken.None));
        Assert.Equal(("GET", "/rest/api/3/issue/PROJ-1?fields=updated", (string?)null), jira.RawCalls.Single());
        jira.RawAnswer = (404, """{"errorMessages":["Issue does not exist"]}""");
        Assert.Null(await client.UpdatedAsync("PROJ-1", CancellationToken.None));
        jira.RawAnswer = (200, "not json");
        Assert.Null(await client.UpdatedAsync("PROJ-1", CancellationToken.None));
    }

    private static Adf.Mention? None(string _) => null;

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    private static JsonElement Adf_(string markup) => Json(JsonSerializer.Serialize(Markup.ToAdf(markup, None)));

    private const string AllFormats = """
        {"type":"doc","content":[
          {"type":"heading","attrs":{"level":2},"content":[{"type":"text","text":"Steps"}]},
          {"type":"paragraph","content":[
            {"type":"text","text":"bold","marks":[{"type":"strong"}]},{"type":"text","text":" "},
            {"type":"text","text":"slanted","marks":[{"type":"em"}]},{"type":"text","text":" "},
            {"type":"text","text":"gone","marks":[{"type":"strike"}]},{"type":"text","text":" "},
            {"type":"text","text":"under","marks":[{"type":"underline"}]},{"type":"text","text":" "},
            {"type":"text","text":"x()","marks":[{"type":"code"}]},{"type":"text","text":" on "},
            {"type":"date","attrs":{"timestamp":"1767225600000"}}]},
          {"type":"blockquote","content":[{"type":"paragraph","content":[{"type":"text","text":"quoted"}]}]},
          {"type":"rule"},
          {"type":"taskList","attrs":{"localId":"t"},"content":[
            {"type":"taskItem","attrs":{"localId":"a","state":"DONE"},"content":[{"type":"text","text":"done"}]},
            {"type":"taskItem","attrs":{"localId":"b","state":"TODO"},"content":[{"type":"text","text":"todo"}]}]},
          {"type":"table","content":[
            {"type":"tableRow","content":[
              {"type":"tableHeader","content":[{"type":"paragraph","content":[{"type":"text","text":"Name"}]}]},
              {"type":"tableHeader","content":[{"type":"paragraph","content":[{"type":"text","text":"Value"}]}]}]},
            {"type":"tableRow","content":[
              {"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"a|b"}]}]},
              {"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"1"}]}]}]}]},
          {"type":"panel","attrs":{"panelType":"warning"},"content":[{"type":"paragraph","content":[{"type":"text","text":"careful"}]}]},
          {"type":"expand","attrs":{"title":"More"},"content":[{"type":"paragraph","content":[{"type":"text","text":"hidden"}]}]}
        ]}
        """;

    private const string AllMarkup =
        "## Steps\n\n" +
        "**bold** _slanted_ ~~gone~~ ++under++ `x()` on 2026-01-01\n\n" +
        "> quoted\n\n" +
        "---\n\n" +
        "- [x] done\n- [ ] todo\n\n" +
        "| Name | Value |\n| --- | --- |\n| a\\|b | 1 |\n\n" +
        ":::panel warning\ncareful\n:::\n\n" +
        ":::expand More\nhidden\n:::";

    [Fact]
    public void Adf_ReadsEveryFormatAsMarkup() =>
        Assert.Equal(AllMarkup, Adf.ToMarkup(Json(AllFormats)));

    [Fact]
    public void Markup_RoundTripsThroughAdf() =>
        Assert.Equal(AllMarkup, Adf.ToMarkup(Adf_(AllMarkup)));

    [Fact]
    public void Parse_FindsEveryBlock()
    {
        var blocks = Markup.Parse(AllMarkup);
        Assert.Equal(new Markup.Heading(2, "Steps"), blocks[0]);
        Assert.IsType<Markup.Paragraph>(blocks[1]);
        Assert.Equal(["quoted"], ((Markup.Quote)blocks[2]).Lines);
        Assert.IsType<Markup.Rule>(blocks[3]);
        Assert.Equal([new Markup.TaskItem(true, "done"), new Markup.TaskItem(false, "todo")], ((Markup.TaskList)blocks[4]).Items);
        var table = (Markup.Table)blocks[5];
        Assert.True(table.Header);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(["a|b", "1"], table.Rows[1]);
        Assert.Equal(new Markup.Panel("warning", "careful"), blocks[6]);
        Assert.Equal(new Markup.Expand("More", "hidden"), blocks[7]);
    }

    [Fact]
    public void Inlines_CarryTheirStyles()
    {
        var parts = Markup.Inlines("**b** _i_ ~~s~~ ++u++ `c` [doc](https://x.io/d)").Where(p => p.Text.Trim().Length > 0).ToList();
        Assert.Equal(Markup.Style.Bold, parts[0].Style);
        Assert.Equal(Markup.Style.Italic, parts[1].Style);
        Assert.Equal(Markup.Style.Strike, parts[2].Style);
        Assert.Equal(Markup.Style.Underline, parts[3].Style);
        Assert.Equal(Markup.Style.Code, parts[4].Style);
        Assert.Equal(("doc", "https://x.io/d"), (parts[5].Text, parts[5].Href));
    }

    [Theory]
    [InlineData("snake_case_name stays")]
    [InlineData("a + b ++ c")]
    [InlineData("2 * 3 * 4")]
    public void Inlines_LeaveOrdinaryTextAlone(string line) =>
        Assert.Equal(line, Markup.PlainText(line));

    [Fact]
    public void ToAdf_WritesJiraNodes()
    {
        var content = Adf_(AllMarkup).GetProperty("content");
        Assert.Equal(["heading", "paragraph", "blockquote", "rule", "taskList", "table", "panel", "expand"],
            content.EnumerateArray().Select(n => n.GetProperty("type").GetString()));
        Assert.Equal(2, content[0].GetProperty("attrs").GetProperty("level").GetInt32());
        Assert.Equal("warning", content[6].GetProperty("attrs").GetProperty("panelType").GetString());
        Assert.Equal("More", content[7].GetProperty("attrs").GetProperty("title").GetString());
        Assert.Equal("tableHeader", content[5].GetProperty("content")[0].GetProperty("content")[0].GetProperty("type").GetString());
    }

    [Fact]
    public void ToWiki_WritesJiraWikiFormatting()
    {
        var wiki = Markup.ToWiki("## Steps\n\n_i_ ~~s~~ ++u++ [doc](https://x.io/d)\n\n- [x] done\n\n| H |\n| --- |\n| c |", None);
        Assert.Contains("h2. Steps", wiki);
        Assert.Contains("_i_ -s- +u+ [doc|https://x.io/d]", wiki);
        Assert.Contains("* (/) done", wiki);
        Assert.Contains("||H||", wiki);
        Assert.Contains("|c|", wiki);
    }

    [Fact]
    public void Description_BoldLinesBecomeHeadings_WithoutTheirMarks()
    {
        var blocks = DescriptionBlocks.Parse("**Description**\n\nThe page breaks.\n\n**Expected Behavior**\n\n- it loads\n- it saves");
        Assert.Equal("**Description**", Assert.IsType<DescriptionBlocks.Heading>(blocks[0]).Text);
        Assert.Equal("**Expected Behavior**", Assert.IsType<DescriptionBlocks.Heading>(blocks[2]).Text);
        Assert.Equal("Expected Behavior", Markup.PlainText(((DescriptionBlocks.Heading)blocks[2]).Text));
    }

    [Fact]
    public void Description_KeepsAPanelWhole()
    {
        var blocks = DescriptionBlocks.Parse("intro\n\n:::panel info\none\n\ntwo\n:::\n\nafter");
        Assert.Equal(":::panel info\none\n\ntwo\n:::", Assert.IsType<DescriptionBlocks.Box>(blocks[1]).Text);
        Assert.IsType<DescriptionBlocks.Paragraph>(blocks[2]);
    }
}
