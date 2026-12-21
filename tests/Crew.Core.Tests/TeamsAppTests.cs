using Crew.Core.Settings;
using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class TeamsAppTests
{
    private const string Meeting = "https://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0?context=x";
    private const string Chat = "https://teams.microsoft.com/l/chat/19:abc/0";

    private static readonly MissingTools.Tool Claude = new("Claude Code", "claude", "Crew's coding agent runs on it");
    private static readonly MissingTools.Tool Gh = new("GitHub CLI", "gh", "pull requests, merging and reviews need it");

    [Fact]
    public void Teams_is_said_missing_only_when_windows_said_no_app_takes_its_links()
    {
        Assert.True(TeamsApp.Missing(false));
        Assert.False(TeamsApp.Missing(true));
        Assert.False(TeamsApp.Missing(null)); // couldn't ask: nothing said, Join uses the web link anyway
        Assert.Equal("Teams app not found: meetings and chats open in the browser.", TeamsApp.Note(false));
        Assert.Null(TeamsApp.Note(true));
        Assert.Null(TeamsApp.Note(null));
    }

    [Fact]
    public void Retry_says_what_windows_answered()
    {
        Assert.Equal("Teams found", TeamsApp.Checked(true));
        Assert.Equal("Teams still not found", TeamsApp.Checked(false));
        Assert.Equal("Couldn't check for Teams", TeamsApp.Checked(null));
    }

    [Fact]
    public void Get_teams_opens_microsofts_download_page()
    {
        var page = new Uri(TeamsApp.Download);
        Assert.Equal(Uri.UriSchemeHttps, page.Scheme);
        Assert.Equal("www.microsoft.com", page.Host);
        Assert.Equal(TeamsApp.Download, ChatText.SafeJoinLink(TeamsApp.Download));
    }

    [Theory]
    [InlineData(Meeting)]
    [InlineData(Chat)]
    public void With_the_app_a_teams_link_opens_in_it(string link) =>
        Assert.Equal("msteams://" + link["https://".Length..], TeamsApp.Link(link, true));

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void Without_the_app_join_and_open_in_teams_use_the_same_meeting_or_chat_on_the_web(bool? found)
    {
        Assert.Equal(Meeting, TeamsApp.Link(Meeting, found));
        Assert.Equal(Chat, TeamsApp.Link(Chat, found));
        // An app link given to Crew (a notification's argument) goes back to the web: msteams:// would open nothing.
        Assert.Equal(Meeting, TeamsApp.Link("msteams://" + Meeting["https://".Length..], found));
        Assert.Equal(Chat, TeamsApp.Link("MSTEAMS://" + Chat["https://".Length..], found));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void Links_without_an_app_form_open_as_they_are(bool? found)
    {
        Assert.Equal("https://teams.microsoft.com/meet/2915684371920?p=Zr8", TeamsApp.Link("https://teams.microsoft.com/meet/2915684371920?p=Zr8", found));
        Assert.Equal("https://zoom.us/j/123", TeamsApp.Link(" https://zoom.us/j/123 ", found));
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    [InlineData("http://teams.microsoft.com/l/meetup-join/19%3ameeting_ab%40thread.v2/0")]
    [InlineData("msteams://evil.example.com/l/x")]
    [InlineData("msteams://teams.microsoft.com@evil.example/l/x")]
    [InlineData("https://teams.microsoft.com@evil.example/l/chat/x")]
    [InlineData("msteams://teams.microsoft.com/meet/123")] // not an AppLink form
    [InlineData("")]
    [InlineData(null)]
    public void Safe_join_links_rules_still_hold_with_or_without_the_app(string? link)
    {
        Assert.Equal("", TeamsApp.Link(link, true));
        Assert.Equal("", TeamsApp.Link(link, false));
        Assert.Equal("", TeamsApp.Link(link, null));
    }

    [Fact]
    public void The_web_link_undoes_the_app_link_only()
    {
        Assert.Equal(Meeting, ChatText.WebLink(ChatText.AppLink(Meeting)!));
        Assert.Equal("https://zoom.us/j/123", ChatText.WebLink("https://zoom.us/j/123"));
        Assert.Equal("msteams://evil.example.com/l/x", ChatText.WebLink("msteams://evil.example.com/l/x"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void Nothing_missing_no_notification(bool? teams) =>
        Assert.Null(MissingTools.AtStart([], teams));

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void Missing_tools_with_teams_here_read_as_before(bool? teams)
    {
        var one = MissingTools.AtStart([Claude], teams)!;
        Assert.Equal("Claude Code isn't installed", one.Title);
        Assert.Equal("Claude Code (claude): Crew's coding agent runs on it. Install it now? Crew restarts when it's done.", one.Body);
        Assert.False(one.GetTeams);

        var two = MissingTools.AtStart([Claude, Gh], teams)!;
        Assert.Equal("Claude Code and GitHub CLI aren't installed", two.Title);
        Assert.Equal("Claude Code (claude): Crew's coding agent runs on it; GitHub CLI (gh): pull requests, merging and reviews need it. "
                     + "Install them now? Crew restarts when it's done.", two.Body);
        Assert.False(two.GetTeams);
    }

    [Fact]
    public void Teams_missing_too_is_said_with_get_teams()
    {
        var one = MissingTools.AtStart([Gh], false)!;
        Assert.Equal("GitHub CLI and Microsoft Teams aren't installed", one.Title);
        Assert.Equal("GitHub CLI (gh): pull requests, merging and reviews need it; Microsoft Teams: without it, meetings and chats open in the browser. "
                     + "Install GitHub CLI now? Crew restarts when it's done.", one.Body);
        Assert.True(one.GetTeams);

        var all = MissingTools.AtStart([Claude, Gh], false)!;
        Assert.Equal("Claude Code, GitHub CLI and Microsoft Teams aren't installed", all.Title);
        Assert.EndsWith("Install Claude Code and GitHub CLI now? Crew restarts when it's done.", all.Body);
        Assert.True(all.GetTeams);
    }

    [Fact]
    public void Join_asks_windows_again_unless_the_last_answer_was_yes()
    {
        Assert.True(TeamsApp.AskAgain(null));  // never asked, or Windows couldn't say
        Assert.True(TeamsApp.AskAgain(false)); // Teams may have been installed since
        Assert.False(TeamsApp.AskAgain(true)); // kept: a failed app link falls back to the web instead
    }

    [Fact]
    public void An_app_link_windows_couldnt_open_opens_on_the_web()
    {
        Assert.Equal(Meeting, TeamsApp.AfterFailedLaunch(TeamsApp.Link(Meeting, true)));
        Assert.Equal(Chat, TeamsApp.AfterFailedLaunch(TeamsApp.Link(Chat, true)));
    }

    [Theory]
    [InlineData(Meeting)] // the web link itself failed: nothing more to try
    [InlineData("https://zoom.us/j/123")]
    [InlineData("msteams://evil.example.com/l/x")]
    [InlineData("msteams://teams.microsoft.com@evil.example/l/x")]
    [InlineData("ms-settings:privacy")]
    [InlineData("")]
    [InlineData(null)]
    public void Nothing_else_is_tried_after_another_failed_link(string? link) =>
        Assert.Equal("", TeamsApp.AfterFailedLaunch(link));

    [Theory]
    [InlineData("https://zoom.us/j/123", "Join on zoom.us")]
    [InlineData("https://acme.webex.com/acme/j.php?MTID=m0123", "Join on acme.webex.com")]
    [InlineData("HTTPS://Meet.Google.com/abc-defg-hij", "Join on meet.google.com")]
    [InlineData(Meeting, "")]
    [InlineData("https://teams.microsoft.com/meet/2915684371920?p=Zr8", "")]
    [InlineData("msteams://teams.microsoft.com/l/meetup-join/x", "")]
    [InlineData("https://teams.microsoft.com@evil.example/l/x", "")] // never opened, so no hint either
    [InlineData("ms-settings:privacy", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Join_says_the_host_of_a_meeting_that_isnt_on_teams(string? url, string hint) =>
        Assert.Equal(hint, TeamsApp.JoinHint(url));

    [Theory]
    [InlineData("https://zoom.us/j/123", "zoom.us")]
    [InlineData("https://Acme.Webex.com/j.php?MTID=m1", "acme.webex.com")]
    [InlineData(Meeting, "")]
    [InlineData("ms-settings:privacy", "")]
    [InlineData(null, "")]
    public void The_host_is_said_only_off_Teams(string? url, string host) =>
        Assert.Equal(host, TeamsApp.JoinHost(url));

    [Theory]
    [InlineData(Meeting, true)]
    [InlineData("https://teams.microsoft.com/meet/2915684371920?p=Zr8", true)]
    [InlineData("msteams://teams.microsoft.com/l/meetup-join/x", true)]
    [InlineData("https://zoom.us/j/123", false)]
    [InlineData("https://teams.microsoft.com@evil.example/l/x", false)]
    [InlineData("ms-settings:privacy", false)]
    [InlineData(null, false)]
    public void Only_a_link_join_opens_on_teams_is_a_teams_link(string? url, bool teams) =>
        Assert.Equal(teams, TeamsApp.IsTeamsLink(url));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void A_capital_L_teams_link_opens_on_the_web_with_or_without_the_app(bool? found)
    {
        const string upper = "https://teams.microsoft.com/L/meetup-join/19%3ameeting_ab%40thread.v2/0?context=x";
        Assert.Null(ChatText.AppLink(upper)); // its app form would be refused: no app form at all
        Assert.Equal(upper, TeamsApp.Link(upper, found));
    }

    [Fact]
    public void A_lookalike_host_is_named_in_its_ascii_form()
    {
        var hint = TeamsApp.JoinHint("https://z\u043E\u043Em.us/j/123"); // Cyrillic o's
        Assert.StartsWith("Join on xn--", hint);
        Assert.DoesNotContain("\u043E", hint);
    }

    [Fact]
    public void What_is_checked_is_what_is_launched()
    {
        Assert.Equal("https://zoom.us/j/123", ChatText.SafeJoinLink("HTTPS://Zoom.US/j/123"));
        Assert.Equal("msteams://teams.microsoft.com/l/chat/19:abc/0", ChatText.SafeJoinLink("MSTEAMS://Teams.Microsoft.com/l/chat/19:abc/0"));
        var bidi = ChatText.SafeJoinLink("https://zoom.us/j/123\u202Egpj.exe");
        Assert.Equal("https://zoom.us/j/123%E2%80%AEgpj.exe", bidi);
        foreach (var raw in new[] { "https://zoom.us/j/1\n23", "https://zoom.us/j/1\r\n23", "https://zoom.us/j/1\t23", "https://zoom.us/j/1 23?x=a b" })
        {
            var link = ChatText.SafeJoinLink(raw);
            Assert.DoesNotContain(link, c => char.IsControl(c) || char.IsWhiteSpace(c));
            Assert.Equal(link, ChatText.SafeJoinLink(link)); // canonical: checked again, the same
        }
        Assert.Equal("https://teams.microsoft.com/l/chat/19:abc/0", ChatText.WebLink("MSTEAMS://Teams.Microsoft.com/l/chat/19:abc/0"));
        Assert.DoesNotContain('\u202E', TeamsApp.Link("https://teams.microsoft.com/l/chat/19:abc\u202E/0", true));
    }
}
