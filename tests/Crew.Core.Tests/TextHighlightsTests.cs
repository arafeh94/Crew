using Crew.Core.Issues;
using Xunit;
using static Crew.Core.Issues.TextHighlights;

namespace Crew.Core.Tests;

public class TextHighlightsTests
{
    private static string Marked(string text) =>
        string.Join(" | ", Find(text).Select(s => $"{s.Kind}:{text.Substring(s.Start, s.Length)}"));

    [Fact]
    public void Finds_caps_phrases_requirement_words_and_issue_keys()
    {
        Assert.Equal("Caps:UPDATE FROM AHMAD", Marked("UPDATE FROM AHMAD."));
        Assert.Equal("Warn:Do not | Warn:missing", Marked("Do not force it, just show that the LO is missing in red."));
        Assert.Equal("Warn:At least", Marked("At least we should show a popup."));
        Assert.Equal("Key:INSTRUCT-987", Marked("Same as INSTRUCT-987 but for tutors."));
    }

    [Fact]
    public void Leaves_ordinary_text_alone()
    {
        Assert.Equal("", Marked("The side panel should be reusable, starting with quiz previews."));
        Assert.Equal("", Marked("An AI tool, a UI change and the LO list.")); // single capitalised abbreviations
        Assert.Equal("", Marked("Mustard is mustered.")); // whole words only
        Assert.Empty(Find(""));
    }

    [Fact]
    public void Spans_never_overlap()
    {
        var spans = Find("DO NOT MERGE before INSTRUCT-12 is done, it must wait.");
        Assert.Equal("Caps:DO NOT MERGE | Key:INSTRUCT-12 | Warn:must", string.Join(" | ", spans.Select(s => $"{s.Kind}:{"DO NOT MERGE before INSTRUCT-12 is done, it must wait.".Substring(s.Start, s.Length)}")));
        for (var i = 1; i < spans.Count; i++) Assert.True(spans[i].Start >= spans[i - 1].Start + spans[i - 1].Length);
    }
}
