using Crew.Core.Text;

namespace Crew.Core.Tests;

public class WordsTests
{
    // "|" marks the caret.
    [Theory]
    [InlineData("the same dictio|tnnary twice", "dictiotnnary")]
    [InlineData("the same |dictiotnnary twice", "dictiotnnary")]
    [InlineData("the same dictiotnnary| twice", "dictiotnnary")] // right after the word
    [InlineData("why don|'t you", "don't")]
    [InlineData("it’s| fine", "it’s")]
    [InlineData("'quoted|' word", "quoted")]
    [InlineData("an école| here", "école")]
    public void Finds_the_word_at_the_caret(string marked, string word)
    {
        var (text, caret) = Split(marked);
        var span = Words.At(text, caret);
        Assert.NotNull(span);
        Assert.Equal(word, span.Value.Of(text));
    }

    [Theory]
    [InlineData("two  | spaces")]
    [InlineData("|")]
    [InlineData("12|34")]
    [InlineData("a, |, b")]
    public void No_word_when_the_caret_touches_no_letter(string marked)
    {
        var (text, caret) = Split(marked);
        Assert.Null(Words.At(text, caret));
    }

    [Theory]
    [InlineData("a teacher|s list", true)]
    [InlineData("call snake_ca|se here", false)]
    [InlineData("call camelCa|se here", false)]
    [InlineData("the HTT|P call", false)]
    [InlineData("see file.p|y", false)]
    [InlineData("see obj.na|me", false)]
    [InlineData("the end of a sentenc|e. Next", true)]
    [InlineData("version v|2", false)]
    [InlineData("in `buil|d` here", false)]
    [InlineData("mail me@hom|e", false)]
    public void Only_words_people_write_are_spell_checked(string marked, bool prose)
    {
        var (text, caret) = Split(marked);
        Assert.Equal(prose, Words.IsProse(text, Words.At(text, caret)!.Value));
    }

    [Fact]
    public void Replaces_the_word_and_puts_the_caret_after_it()
    {
        const string text = "the same dictiotnnary twice";
        var span = Words.At(text, 12)!.Value;
        Assert.Equal(("the same dictionary twice", 19), Words.Replace(text, span, "dictionary"));
    }

    private static (string Text, int Caret) Split(string marked) => (marked.Replace("|", ""), marked.IndexOf('|'));
}
