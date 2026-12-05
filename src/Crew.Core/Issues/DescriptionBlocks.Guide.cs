namespace Crew.Core.Issues;

public static partial class DescriptionBlocks
{
    /// <summary>
    /// How to write Crew blocks, for an AI writing a description (New issue's draft, the description editor's
    /// Improve). Each example here parses into its block (DescriptionBlocksTests checks it), so the prompt and the
    /// parser can't drift apart.
    /// </summary>
    public const string PromptGuide = """
        Crew blocks: Crew shows these as designed cards on the issue page; Jira shows them as plain lines, so they read
        fine there too. Use one only where it fits what the text says; plain paragraphs and "- " bullets stay the default.
        A block starts with a line ":::crew <type>" (optional key="value" after the type) and ends with a line ":::".
        One item per line; " - " separates an item's title from its note. No nesting.
        :::crew checklist title="Done when"
        - [ ] a checkable result
        :::
        :::crew scope
        in: a change that is part of the work
        out: something left for later
        :::
        :::crew steps
        First step - what it involves
        :::
        :::crew parts
        A component - what it does
        :::
        :::crew repro env="where it happens"
        1. a step to reproduce
        expected: what should happen
        actual: what happens
        :::
        :::crew callout tone="warn" title="Short title"
        A note to read before starting (tone: info, warn, decision or risk).
        :::
        :::crew files
        repo: path/to/file.ext - why it matters
        :::
        :::crew api
        GET /path/to/endpoint - what it returns
        :::
        :::crew links
        PROJ-123 - how it relates
        :::
        Only blocks whose content the text gives: never a block to fill a gap.
        """;
}
