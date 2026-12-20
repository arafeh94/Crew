using Crew.Core.Jira;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>An answer being written is drawn block by block: where the blocks are cut.</summary>
public class MarkupBlocksTests
{
    [Fact]
    public void Paragraphs_are_cut_at_blank_lines()
    {
        Assert.Equal(["One line.\nSame paragraph.", "Two."], Markup.Blocks("One line.\nSame paragraph.\n\n\nTwo."));
    }

    [Fact]
    public void A_code_block_with_blank_lines_stays_whole()
    {
        var text = "Run:\n\n```python\nimport os\n\nprint(1)\n```\n\nDone.";

        Assert.Equal(["Run:", "```python\nimport os\n\nprint(1)\n```", "Done."], Markup.Blocks(text));
    }

    [Fact]
    public void A_list_with_blank_lines_between_its_items_stays_whole()
    {
        var text = "Steps:\n\n1. First\n\n2. Second\n   more about it\n\n- also\n\nAfter.";

        Assert.Equal(["Steps:\n\n1. First\n\n2. Second\n   more about it\n\n- also", "After."], Markup.Blocks(text));
    }

    [Fact]
    public void A_code_block_still_open_is_one_block_to_the_end()
    {
        Assert.Equal(["Here:", "```\na\n\nb"], Markup.Blocks("Here:\n\n```\na\n\nb"));
        Assert.Empty(Markup.Blocks("\n\n"));
    }
}
