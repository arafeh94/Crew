using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class ChatTextTests
{
    [Fact]
    public void Html_becomes_plain_text_with_lines_lists_links_and_entities()
    {
        var html = "<div><p>Hi&nbsp;team,</p><p>Steps:</p><ul><li>build</li><li>ship   it</li></ul>" +
                   "<p>See <a href=\"https://corp.atlassian.net/browse/PROJ-1\">PROJ-1</a> and <a href=\"https://example.com/\">example.com</a></p>" +
                   "<p>a &lt; b &amp;&amp; c &gt; d &quot;q&quot;</p><br><br><br><p>end</p></div>";

        Assert.Equal("Hi team,\nSteps:\n• build\n• ship it\nSee PROJ-1 (https://corp.atlassian.net/browse/PROJ-1) and example.com\na < b && c > d \"q\"\n\nend",
            ChatText.Plain(html));
    }

    [Fact]
    public void Mentions_emoji_images_files_and_code_read_as_text()
    {
        Assert.Equal("@Layla Hammoud thanks 👍", ChatText.Plain("<at id=\"0\">Layla Hammoud</at> thanks <emoji id=\"yes\" alt=\"👍\" title=\"Like\"></emoji>"));
        Assert.Equal("look [image]", ChatText.Plain("<p>look <img src=\"https://graph.microsoft.com/v1.0/chats/x/messages/1/hostedContents/a/$value\" alt=\"image\"></p>"));
        Assert.Equal("😀", ChatText.Plain("<img alt=\"😀\" itemtype=\"http://schema.skype.com/Emoji\" src=\"x\">"));
        Assert.Equal("here", ChatText.Plain("<attachment id=\"1\"></attachment>here"));
        Assert.Equal("if (a)\n    b();", ChatText.Plain("<pre>if (a)\n    b();</pre>"));
        Assert.Equal("", ChatText.Plain("<systemEventMessage/>"));
        Assert.Equal("plain <b>kept</b>", ChatText.Plain("  plain <b>kept</b>\r\n", html: false));
    }

    [Fact]
    public void Text_becomes_escaped_html_with_breaks_and_links()
    {
        Assert.Equal("a &lt;b&gt; &amp; &quot;c&quot; &#39;d&#39;<br>line 2", ChatText.Html("a <b> & \"c\" 'd'\nline 2"));
        Assert.Equal("see <a href=\"https://example.com/x?a=1&amp;b=2\">https://example.com/x?a=1&amp;b=2</a>.", ChatText.Html("see https://example.com/x?a=1&b=2."));
        Assert.Equal("a &nbsp;b", ChatText.Html("a  b"));
    }

    [Fact]
    public void Mentions_are_found_by_at_name_longest_first_and_only_once_each()
    {
        var layla = new ChatPerson("1", "Layla Hammoud");
        var laylaShort = new ChatPerson("2", "Layla");
        var (html, mentioned) = ChatText.Html("@Layla Hammoud and @layla, not me@layla.com nor @Laylax", [laylaShort, layla]);

        Assert.Equal("<at id=\"0\">Layla Hammoud</at> and <at id=\"1\">Layla</at>, not me@layla.com nor @Laylax", html);
        Assert.Equal([layla, laylaShort], mentioned);

        var (none, nobody) = ChatText.Html("no mention", [layla]);
        Assert.Equal("no mention", none);
        Assert.Empty(nobody);
    }

    [Fact]
    public void Issue_keys_are_found_once_in_order_and_kept_to_the_projects_given()
    {
        var text = "PROJ-12 and CREW-3, again PROJ-12; not proj-4, not X-1 (one letter), not ABC-12a, url /browse/OPS-7";
        Assert.Equal(["PROJ-12", "CREW-3", "OPS-7"], ChatText.IssueKeys(text));
        Assert.Equal(["CREW-3"], ChatText.IssueKeys(text, ["CREW"]));
        Assert.Empty(ChatText.IssueKeys(null));
    }

    [Fact]
    public void Meeting_links_are_found_in_html_text_and_card_json()
    {
        var html = "<a href=\"https://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0?context=%7b%22Tid%22%7d&amp;x=1\">Join</a>";
        Assert.Equal(["https://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0?context=%7b%22Tid%22%7d&x=1"], ChatText.MeetingLinks(html));
        Assert.Equal(["https://teams.microsoft.com/meet/2915684371920?p=Zr8ckDHp1sdUYvKjM9"],
            ChatText.MeetingLinks("Join: https://teams.microsoft.com/meet/2915684371920?p=Zr8ckDHp1sdUYvKjM9."));
        var card = """{"actions":[{"type":"Action.OpenUrl","url":"https:\/\/teams.microsoft.com\/l\/meetup-join\/19%3ameeting_cd%40thread.v2\/0"}]}""";
        Assert.Equal(["https://teams.microsoft.com/l/meetup-join/19%3ameeting_cd%40thread.v2/0"], ChatText.MeetingLinks(card));
        Assert.Empty(ChatText.MeetingLinks("https://teams.microsoft.com/l/chat/19:abc/0 is a chat, not a meeting"));
    }

    [Fact]
    public void The_app_link_swaps_the_scheme_of_a_classic_join_link_only()
    {
        Assert.Equal("msteams://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0?context=x",
            ChatText.AppLink("https://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0?context=x"));
        Assert.Null(ChatText.AppLink("https://teams.microsoft.com/meet/2915684371920?p=Zr8"));
    }

    [Theory]
    [InlineData("https://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0?context=x")]
    [InlineData("https://teams.microsoft.com/meet/2915684371920?p=Zr8")]
    [InlineData("https://zoom.us/j/123")]
    [InlineData("https://acme.webex.com/acme/j.php?MTID=m0123456789abcdef")]
    [InlineData("https://meet.google.com/abc-defg-hij")]
    [InlineData("msteams://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0?context=x")]
    public void A_web_or_teams_app_join_link_is_opened(string link) =>
        Assert.Equal(link, ChatText.SafeJoinLink(link));

    [Fact]
    public void The_app_link_of_a_join_link_is_safe_to_open()
    {
        var app = ChatText.AppLink("https://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0")!;
        Assert.Equal(app, ChatText.SafeJoinLink(app));
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0")]
    [InlineData("msteams://evil.example.com/l/x")]
    [InlineData("https://teams.microsoft.com@evil.example/x")] // looks like Teams, goes to evil.example
    [InlineData("https://teams.microsoft.com:x@evil.example/l/meetup-join/19%3ameeting_ab%40thread.v2/0")]
    [InlineData("https://user:pass@zoom.us/j/123")]
    [InlineData("msteams://teams.microsoft.com@evil.example/l/x")]
    [InlineData("search-ms:query=x")]
    [InlineData("\\\\server\\share\\x.exe")]
    [InlineData("/l/meetup-join/relative")]
    [InlineData("")]
    [InlineData(null)]
    public void Any_other_link_is_never_opened(string? link) =>
        Assert.Equal("", ChatText.SafeJoinLink(link));

    [Fact]
    public void A_code_block_is_the_copiable_text_exactly_as_written()
    {
        var html = "<p><b>Self-evaluation</b> · Aya</p><codeblock class=\"Json\"><code>{\n  \"name\": \"A &amp; B &lt;x&gt;\",\n\n  \"n\": 1\n}</code></codeblock>";
        Assert.Equal("{\n  \"name\": \"A & B <x>\",\n\n  \"n\": 1\n}", ChatText.CodeBlocks(html));
        Assert.Equal("a\nb\n\nc", ChatText.CodeBlocks("<pre>a<br>b</pre><p>x</p><PRE class=\"y\">c</PRE>"));
        Assert.Null(ChatText.CodeBlocks("<p>Just words</p>"));
        Assert.Null(ChatText.CodeBlocks("<pre>  </pre>"));
        Assert.Null(ChatText.CodeBlocks(null));
    }
}
