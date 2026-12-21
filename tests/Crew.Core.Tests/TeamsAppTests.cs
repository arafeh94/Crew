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
}
