using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class ChatMarkupTests
{
    [Fact]
    public void Teams_formatting_reads_as_markup()
    {
        var html = "<h2>Notes</h2><p>It is <strong>ready</strong> on <em>dev</em>, call <code>GET /x</code>.</p>" +
                   "<ul><li><p>one</p></li><li>two <b>bold</b></li></ul><ol start=\"3\"><li>three</li><li>four</li></ol>" +
                   "<blockquote><p>a</p><p>b</p></blockquote><codeblock class=\"Python\"><code>def f():<br>    return 1 &lt; 2</code></codeblock>" +
                   "<table><tbody><tr><td><p><strong>Env</strong></p></td><td><strong>State</strong></td></tr><tr><td>dev</td><td>a|b</td></tr></tbody></table>" +
                   "<p>See <a href=\"https://example.com/a_(b)\">the plan</a></p>";

        Assert.Equal("""
            ## Notes
            It is **ready** on _dev_, call `GET /x`.
            - one
            - two **bold**
            3. three
            4. four
            > a
            > b
            ```python
            def f():
                return 1 < 2
            ```
            | Env | State |
            | --- | --- |
            | dev | a\|b |

            See [the plan](https://example.com/a_%28b%29)
            """.ReplaceLineEndings("\n"), ChatText.Markup(html));
    }

    [Fact]
    public void Words_links_mentions_and_spaces_stay_as_they_were()
    {
        Assert.Equal("a **b** c", ChatText.Markup("<p>a<b> b </b>c</p>").Replace("  ", " "));
        Assert.Equal("@Layla Hammoud thanks 👍", ChatText.Markup("<at id=\"0\">Layla Hammoud</at> thanks <emoji id=\"yes\" alt=\"👍\"></emoji>"));
        Assert.Equal("https://example.com/x", ChatText.Markup("<a href=\"https://example.com/x\">https://example.com/x</a>"));
        Assert.Equal("one\ntwo\n\nthree", ChatText.Markup("<p>one</p><p>two</p><p>&nbsp;</p><p>three</p>"));
        Assert.Equal("**done**", ChatText.Markup("<p>**done**</p>"));
        Assert.Equal("plain <b>kept</b>", ChatText.Markup("plain <b>kept</b>", html: false));
        Assert.Equal("open **bold**", ChatText.Markup("<p>open <b>bold")); // never closed
    }

    [Theory]
    [InlineData("# Title\nSome **bold** and _it_ and `x < y`\n\n- a\n- b")]
    [InlineData("1. a\n2. b")]
    [InlineData("- [x] done\n- [ ] to do")]
    [InlineData("> said\n> twice")]
    [InlineData("```json\n{\n  \"a\": 1\n}\n```")]
    [InlineData("| A | B |\n| --- | --- |\n| 1 | 2 |")]
    [InlineData("see [the plan](https://example.com/p?a=1&b=2)")]
    public void What_is_typed_comes_back_the_same_from_teams(string typed)
    {
        var (html, _) = ChatText.Formatted(typed, null);
        Assert.Equal(typed.Replace("\n\n", "\n"), ChatText.Markup(html).Replace("\n\n", "\n"));
    }

    [Fact]
    public void Plain_words_are_sent_as_before_and_formatted_ones_escaped_with_their_mentions()
    {
        Assert.Equal("a  &lt;b&gt;<br>c".Replace("  ", " &nbsp;"), ChatText.Formatted("a  <b>\nc", null).Html);
        var people = new[] { new ChatPerson("1", "Layla"), new ChatPerson("2", "Omar") };
        var (html, who) = ChatText.Formatted("**@Layla** `@Omar <x>`\n- @Omar", people);
        Assert.Equal("<p><strong><at id=\"0\">Layla</at></strong> <code>@Omar &lt;x&gt;</code></p><ul><li><at id=\"1\">Omar</at></li></ul>", html);
        Assert.Equal(["1", "2"], who.Select(p => p.UserId));
    }

    [Fact]
    public void Only_pictures_teams_keeps_are_pictures()
    {
        const string mine = "https://graph.microsoft.com/v1.0/chats/19:a/messages/1/hostedContents/aWQ9/$value";
        var html = $"<p>look<img src=\"{mine}\" width=\"297.5\" height=\"100px\"></p><img src=\"https://evil.example/hostedContents/x\"><img alt=\"😀\" itemtype=\"http://schema.skype.com/Emoji\" src=\"x\">";
        var p = Assert.Single(ChatText.Pictures(html));
        Assert.Equal((mine, 297, 100), (p.Url, p.Width, p.Height));
        Assert.Contains("[Picture](https://evil.example/hostedContents/x)", ChatText.Markup(html));
        Assert.False(ChatText.IsTeamsPicture("http://graph.microsoft.com/v1.0/hostedContents/x"));
        Assert.False(ChatText.IsTeamsPicture("https://graph.microsoft.com@evil.example/hostedContents/x"));
        Assert.False(ChatText.IsTeamsPicture("https://graph.microsoft.com.evil.example/hostedContents/x"));
    }

    [Theory]
    [InlineData("example.com/a", "https://example.com/a")]
    [InlineData(" http://x.org ", "http://x.org")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///c:/x", null)]
    [InlineData("two words", null)]
    [InlineData("", null)]
    public void A_typed_address_opens_or_is_none(string typed, string? address) => Assert.Equal(address, ChatText.WebAddress(typed));
}
