using Crew.Core.Settings;
using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class ChatViewTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 15, 0, 0, TimeSpan.Zero); // a Monday

    private static readonly ChatPerson Layla = new("id-layla", "Layla Hammoud", "layla@corp.com");
    private static readonly ChatPerson Omar = new("id-omar", "Omar Khalil", "omar@corp.com");
    private static readonly ChatPerson Sara = new("id-sara", "Sara Nassar");

    private static ChatPost Post(string from, string text, DateTimeOffset at, bool mine = false, string? fromName = null,
        IReadOnlyList<ChatMention>? mentions = null, ChatMeeting? meeting = null, IReadOnlyList<ChatFile>? files = null) =>
        new(Guid.NewGuid().ToString("N"), "chat-1", from, fromName ?? from, at, text, mine, at, files ?? [], mentions ?? [], Meeting: meeting);

    private static ChatThread Chat(ChatKind kind, IReadOnlyList<ChatPerson> members, ChatPost? last = null, string? topic = null) =>
        new("chat-1", kind, topic, members, last, false, null, last?.At ?? Now);

    [Fact]
    public void List_times_go_from_now_to_minutes_clock_yesterday_weekday_and_date()
    {
        Assert.Equal("now", ChatView.ListTime(Now.AddSeconds(-20), Now, Utc));
        Assert.Equal("5m", ChatView.ListTime(Now.AddMinutes(-5), Now, Utc));
        Assert.Equal("9:41", ChatView.ListTime(new DateTimeOffset(2026, 12, 21, 9, 41, 0, TimeSpan.Zero), Now, Utc));
        Assert.Equal("Yesterday", ChatView.ListTime(Now.AddDays(-1), Now, Utc));
        Assert.Equal("Thu", ChatView.ListTime(Now.AddDays(-4), Now, Utc));
        Assert.Equal("1 Dec", ChatView.ListTime(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), Now, Utc));
        Assert.Equal("30 Nov 2025", ChatView.ListTime(new DateTimeOffset(2025, 11, 30, 8, 0, 0, TimeSpan.Zero), Now, Utc));
    }

    [Fact]
    public void Times_follow_the_given_zone()
    {
        var beirut = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");
        Assert.Equal("17:00", ChatView.Clock(Now, beirut));
        // 23:30 UTC on the 20th is the 21st at 1:30 two hours east: today there, yesterday in UTC.
        var late = new DateTimeOffset(2026, 12, 20, 23, 30, 0, TimeSpan.Zero);
        Assert.Equal("Today", ChatView.Day(late, Now, beirut));
        Assert.Equal("Yesterday", ChatView.Day(late, Now, Utc));
    }

    [Fact]
    public void Day_lines_say_today_yesterday_the_weekday_then_the_date()
    {
        Assert.Equal("Today", ChatView.Day(Now.AddHours(-3), Now, Utc));
        Assert.Equal("Yesterday", ChatView.Day(Now.AddDays(-1), Now, Utc));
        Assert.Equal("Wednesday", ChatView.Day(Now.AddDays(-5), Now, Utc));
        Assert.Equal("Monday 7 December", ChatView.Day(Now.AddDays(-14), Now, Utc));
        Assert.Equal("2 March 2025", ChatView.Day(new DateTimeOffset(2025, 3, 2, 10, 0, 0, TimeSpan.Zero), Now, Utc));
        Assert.True(ChatView.NewDay(null, Now, Utc));
        Assert.False(ChatView.NewDay(Now.AddHours(-1), Now, Utc));
        Assert.True(ChatView.NewDay(Now.AddDays(-1), Now, Utc));
    }

    [Fact]
    public void Messages_run_together_by_sender_within_five_minutes_on_one_day()
    {
        var a = Post("id-layla", "one", Now.AddMinutes(-10));
        var b = Post("id-layla", "two", Now.AddMinutes(-8));
        var c = Post("id-omar", "three", Now.AddMinutes(-7));
        var d = Post("id-omar", "four", Now);
        Assert.True(ChatView.StartsRun(null, a, Utc));
        Assert.False(ChatView.StartsRun(a, b, Utc));
        Assert.True(ChatView.StartsRun(b, c, Utc));
        Assert.True(ChatView.StartsRun(c, d, Utc)); // 7 minutes later
        var meeting = Post("id-omar", "Sync\nJoin the meeting (https://teams.microsoft.com/l/meetup-join/x)", Now.AddMinutes(1),
            meeting: new ChatMeeting("https://teams.microsoft.com/l/meetup-join/x", "id-omar", "Omar Khalil", Now));
        Assert.True(ChatView.StartsRun(d, meeting, Utc)); // a meeting card stands on its own
    }

    [Fact]
    public void Meta_names_the_sender_in_a_group_only_for_others()
    {
        var theirs = Post("id-layla", "hi", new DateTimeOffset(2026, 12, 21, 9, 41, 0, TimeSpan.Zero), fromName: "Layla Hammoud");
        Assert.Equal("Layla · 9:41", ChatView.Meta(theirs, group: true, Utc));
        Assert.Equal("9:41", ChatView.Meta(theirs, group: false, Utc));
        Assert.Equal("9:41", ChatView.Meta(theirs with { Mine = true }, group: true, Utc));
        Assert.Equal("9:41 · edited", ChatView.Meta(theirs with { Edited = true }, group: false, Utc));
        Assert.Equal("Layla", ChatView.FirstName("Hammoud, Layla"));
    }

    [Fact]
    public void Previews_say_you_the_sender_in_a_group_files_meetings_and_empty_chats()
    {
        Assert.Equal("No messages yet", ChatView.Preview(Chat(ChatKind.OneOnOne, [Layla])));
        Assert.Equal("You: on it", ChatView.Preview(Chat(ChatKind.OneOnOne, [Layla], Post("me", "on it", Now, mine: true))));
        Assert.Equal("Can you look\nat it?".Replace("\n", " "), ChatView.Preview(Chat(ChatKind.OneOnOne, [Layla], Post("id-layla", "Can you look\nat it?", Now, fromName: "Layla Hammoud"))));
        Assert.Equal("Omar: Waiting on the PR review", ChatView.Preview(Chat(ChatKind.Group, [Layla, Omar], Post("id-omar", "Waiting on the PR review", Now, fromName: "Omar Khalil"))));
        Assert.Equal("report.pdf and 1 more", ChatView.Summary(Post("x", "", Now, files: [new("report.pdf", "u1"), new("b.png", "u2")])));
        Assert.Equal("Message deleted", ChatView.Summary(Post("x", "", Now) with { Deleted = true }));
        var meeting = Post("id-omar", "Release crew\nJoin the meeting (https://teams.microsoft.com/l/meetup-join/x)", Now,
            meeting: new ChatMeeting("https://teams.microsoft.com/l/meetup-join/x", "id-omar", "Omar Khalil", Now));
        Assert.Equal("Meeting: Release crew", ChatView.Summary(meeting));
        Assert.Equal("Release crew", ChatView.MeetingTitle(meeting));
        Assert.Equal("Teams meeting", ChatView.MeetingTitle(meeting with { Text = "Join the meeting (https://teams.microsoft.com/l/meetup-join/x)" }));
        Assert.Equal("Omar started it · 15:00", ChatView.StartedBy(meeting with { FromName = "Omar Khalil" }, Utc));
        Assert.Equal("You started it · 15:00", ChatView.StartedBy(meeting with { Mine = true }, Utc));
        Assert.Equal(new string('a', 9) + "…", ChatView.OneLine(new string('a', 20), 10));
    }

    [Fact]
    public void A_call_going_on_lights_the_meeting_posted_for_it()
    {
        ChatMeeting Meet(string url) => new(url, "id-omar", "Omar Khalil", Now);
        var yesterday = Post("id-omar", "Standup", Now.AddHours(-20), meeting: Meet("https://teams.microsoft.com/l/meetup-join/y"));
        var older = Post("id-omar", "Sync", Now.AddMinutes(-40), meeting: Meet("https://teams.microsoft.com/l/meetup-join/a"));
        var text = Post("id-layla", "joining", Now.AddMinutes(-1));
        var newer = Post("id-omar", "Release crew", Now.AddMinutes(1), meeting: Meet("https://teams.microsoft.com/l/meetup-join/b"));
        var later = Post("id-omar", "Tomorrow", Now.AddHours(3), meeting: Meet("https://teams.microsoft.com/l/meetup-join/c"));
        var live = new ChatCall("call-1", "meeting", "id-omar", "Omar Khalil", Now);
        Assert.Equal(newer, ChatView.LiveMeetingPost([older, text, newer, later], live)); // posted a minute after the call started
        Assert.Equal(older, ChatView.LiveMeetingPost([yesterday, older, text], live));
        Assert.Null(ChatView.LiveMeetingPost([yesterday, text], live)); // yesterday's meeting isn't this call
        Assert.Null(ChatView.LiveMeetingPost([older, newer], null));

        var chat = new ChatThread("chat-1", ChatKind.Group, "Release crew", [Omar], text, false, null, Now, WebUrl: "https://teams.microsoft.com/l/chat/1");
        Assert.Equal("https://teams.microsoft.com/l/meetup-join/b", ChatView.JoinTarget([older, newer], chat, live));
        Assert.Equal("https://teams.microsoft.com/l/chat/1", ChatView.JoinTarget([yesterday, text], chat, live)); // none posted for it: the chat in Teams
        Assert.Equal("Omar started it · 15:00", ChatView.LiveLine(live, "id-me", Utc));
        Assert.Equal("You started it · 15:00", ChatView.LiveLine(live with { ById = "id-me" }, "id-me", Utc));
    }

    [Fact]
    public void Presence_comes_from_the_clock_by_user_id()
    {
        var team = new List<TeamClock>
        {
            new("ID-LAYLA", "Layla Hammoud", ClockState.In, new DateTimeOffset(2026, 12, 21, 9, 12, 0, TimeSpan.Zero), "Office"),
            new("id-omar", "Omar Khalil", ClockState.Break, new DateTimeOffset(2026, 12, 21, 10, 40, 0, TimeSpan.Zero)),
            new("id-sara", "Sara Nassar", ClockState.Out, DateTimeOffset.MinValue),
        };
        Assert.Equal("Online · Office since 9:12", ChatView.PresenceLine(ChatView.ClockOf("id-layla", team), Utc));
        Assert.Equal("On break since 10:40", ChatView.PresenceLine(ChatView.ClockOf("id-omar", team), Utc));
        Assert.Equal("Offline", ChatView.PresenceLine(ChatView.ClockOf("id-sara", team), Utc));
        Assert.Equal("Online since 9:12", ChatView.PresenceLine(team[0] with { Place = null }, Utc));
        Assert.Equal("", ChatView.PresenceLine(ChatView.ClockOf("id-nobody", team), Utc));

        var group = Chat(ChatKind.Group, [Layla, Omar, Sara], topic: "Release crew");
        Assert.Equal(1, ChatView.Online(group.Members, team));
        Assert.Equal("Layla, Omar, Sara · 1 online", ChatView.Subtitle(group, team, Utc));
        Assert.Equal("Layla, Omar, Sara", ChatView.Subtitle(group, [], Utc)); // no clock: nothing about who's online
        Assert.Equal("Online · Office since 9:12", ChatView.Subtitle(Chat(ChatKind.OneOnOne, [Layla]), team, Utc));
        Assert.Equal("4 people · 2 online", ChatView.HeadCount(group, team, meOnline: true));
        Assert.Equal("4 people", ChatView.HeadCount(group, [], meOnline: true));
        var five = Chat(ChatKind.Group, [Layla, Omar, Sara, new("a", "Aya Shahal"), new("b", "Tarek Ali")]);
        Assert.Equal("Layla, Omar, Sara +2", ChatView.Subtitle(five, [], Utc));
    }

    [Fact]
    public void Members_go_in_then_on_a_break_then_out_then_unknown()
    {
        var team = new List<TeamClock>
        {
            new("id-sara", "Sara Nassar", ClockState.In, Now),
            new("id-omar", "Omar Khalil", ClockState.Out, Now),
            new("id-layla", "Layla Hammoud", ClockState.Break, Now),
        };
        var aya = new ChatPerson("id-aya", "Aya Shahal");
        var adam = new ChatPerson("id-adam", "Adam Ali");
        Assert.Equal(["Sara Nassar", "Layla Hammoud", "Omar Khalil", "Adam Ali", "Aya Shahal"],
            ChatView.MembersOrder([aya, Omar, Layla, adam, Sara], team).Select(m => m.Name));
    }

    [Fact]
    public void New_chat_says_who_it_will_be_with()
    {
        Assert.Equal("Pick people", ChatView.NewChatLine([]));
        Assert.Equal("One to one with Layla", ChatView.NewChatLine(["Layla Hammoud"]));
        Assert.Equal("2 people with you", ChatView.NewChatLine(["Layla Hammoud", "Omar Khalil"]));
    }

    [Fact]
    public void Mentions_use_first_names_unless_two_members_share_one()
    {
        var omar2 = new ChatPerson("id-omar2", "Omar Haddad");
        var words = ChatView.MentionNames([Layla, Omar, omar2]);
        Assert.Equal("Layla", words["id-layla"]);
        Assert.Equal("Omar Khalil", words["id-omar"]);
        Assert.Equal("Omar Haddad", words["id-omar2"]);

        var said = ChatView.Mentioned("@Omar can you and @layla look? mail layla@corp.com", [Layla, Omar]);
        Assert.Equal(["id-omar", "id-layla"], said.Select(p => p.UserId));
        Assert.Equal(["Omar", "Layla"], said.Select(p => p.Name)); // the word Teams shows for the mention
        Assert.Empty(ChatView.Mentioned("mail layla@corp.com or @Laylaa", [Layla]));
    }

    [Fact]
    public void A_hash_starting_a_word_offers_issues_and_the_pick_takes_its_place()
    {
        Assert.True(ChatView.HashTyped("#", 1));
        Assert.True(ChatView.HashTyped("see #", 5));
        Assert.True(ChatView.HashTyped("(#", 2));
        Assert.False(ChatView.HashTyped("C#", 2));
        Assert.False(ChatView.HashTyped("see", 3));

        Assert.Equal(("see #PROJ-12 ", 13), ChatView.PutKey("see #", 5, "PROJ-12", hash: 4));
        Assert.Equal(("#PROJ-12 is done", 9), ChatView.PutKey("# is done", 1, "PROJ-12", hash: 0));
        Assert.Equal(("about #PROJ-3 ", 14), ChatView.PutKey("about", 5, "PROJ-3")); // the # button: at the caret, a space before
        Assert.Equal(("#PROJ-3 ", 8), ChatView.PutKey("", 0, "PROJ-3"));
    }

    [Fact]
    public void A_message_splits_into_mentions_issue_keys_and_links()
    {
        var text = "@Layla Hammoud INSTRUCT-1189 is ready, notes at https://example.com/notes.";
        var spans = ChatView.Spans(text, [new ChatMention("id-layla", "Layla Hammoud")], ["INSTRUCT"]);
        Assert.Equal(
            [
                new ChatSpan(ChatSpanKind.Mention, "@Layla Hammoud", "id-layla"),
                new ChatSpan(ChatSpanKind.Text, " "),
                new ChatSpan(ChatSpanKind.Issue, "INSTRUCT-1189", "INSTRUCT-1189"),
                new ChatSpan(ChatSpanKind.Text, " is ready, notes at "),
                new ChatSpan(ChatSpanKind.Link, "https://example.com/notes", "https://example.com/notes"),
                new ChatSpan(ChatSpanKind.Text, "."),
            ], spans);
        Assert.Equal([new ChatSpan(ChatSpanKind.Text, "use UTF-8")], ChatView.Spans("use UTF-8", null, ["INSTRUCT"]));
        Assert.Empty(ChatView.Spans(""));
    }

    [Fact]
    public void A_jira_link_is_its_issue_and_a_linked_key_shows_once()
    {
        Assert.Equal("PROJ-12", ChatView.JiraKey("https://corp.atlassian.net/browse/PROJ-12"));
        Assert.Equal("PROJ-7", ChatView.JiraKey("https://corp.atlassian.net/jira/software/projects/PROJ/boards/1?selectedIssue=PROJ-7"));
        Assert.Null(ChatView.JiraKey("https://corp.atlassian.net/browse/OTHER-1", ["PROJ"]));
        Assert.Null(ChatView.JiraKey("https://example.com/"));

        Assert.Equal(
            [new ChatSpan(ChatSpanKind.Text, "see "), new ChatSpan(ChatSpanKind.Issue, "PROJ-1", "PROJ-1"), new ChatSpan(ChatSpanKind.Text, " now")],
            ChatView.Spans("see PROJ-1 (https://corp.atlassian.net/browse/PROJ-1) now", null, ["PROJ"]));
        Assert.Equal(
            [new ChatSpan(ChatSpanKind.Issue, "PROJ-2", "PROJ-2")],
            ChatView.Spans("https://corp.atlassian.net/browse/PROJ-2"));
    }

    [Fact]
    public void Only_a_hashed_key_is_shared_as_a_card()
    {
        Assert.Equal([new ChatSpan(ChatSpanKind.Text, "see "), new ChatSpan(ChatSpanKind.Issue, "#PROJ-1", "PROJ-1")], ChatView.Spans("see #PROJ-1", null, ["PROJ"]));
        IReadOnlyList<string> Keys(string text) => ChatView.KeysOf(Post("a", text, Now), ["PROJ"]);
        Assert.Equal(["PROJ-1", "PROJ-2"], Keys("#PROJ-1, (#PROJ-2) and #PROJ-1 again, not PROJ-3 or #OTHER-4"));
        Assert.Empty(Keys("{\"key\": \"PROJ-1\"}"));
        Assert.Empty(Keys("https://corp.atlassian.net/browse/PROJ-1 and https://example.com/page#PROJ-2"));
    }

    [Fact]
    public void A_chat_names_its_issues_newest_message_first()
    {
        var posts = new[]
        {
            Post("a", "#PROJ-1 and #PROJ-2", Now.AddMinutes(-10)),
            Post("b", "#PROJ-3, also #PROJ-1", Now),
            Post("c", "#OTHER-9", Now.AddMinutes(-5)),
        };
        Assert.Equal(["PROJ-3", "PROJ-1", "PROJ-2"], ChatView.KeysIn(posts, ["PROJ"]));
        Assert.Equal(["PROJ-1", "PROJ-2"], ChatView.KeysOf(posts[0], ["PROJ"]));
    }

    [Fact]
    public void A_chat_member_is_found_in_the_jira_team_by_email_then_name()
    {
        var team = new List<TeamMember> { new("j-1", "Layla Hammoud"), new("j-2", "omar.khalil"), new("j-3", "Someone Else") };
        string? EmailOf(string id) => id == "j-3" ? "layla@corp.com" : null;
        Assert.Equal("j-3", ChatView.JiraOf(Layla, team, EmailOf)?.AccountId); // the email wins over the name
        Assert.Equal("j-1", ChatView.JiraOf(Layla, team, _ => null)?.AccountId);
        Assert.Equal("j-2", ChatView.JiraOf(Omar, team, _ => null)?.AccountId); // the email's name part
        Assert.Null(ChatView.JiraOf(Sara, team, _ => null));
    }

    [Fact]
    public void The_list_is_newest_first_and_searches_names_members_and_the_last_message()
    {
        var old = new ChatThread("a", ChatKind.OneOnOne, null, [Layla], Post("id-layla", "lunch?", Now.AddHours(-3)), false, null, Now.AddHours(-3));
        var fresh = new ChatThread("b", ChatKind.Group, "Release crew", [Omar, Sara], Post("id-omar", "build is green", Now.AddMinutes(-2)), true, null, Now.AddHours(-4));
        var ordered = ChatView.Ordered([old, fresh]);
        Assert.Equal(["b", "a"], ordered.Select(c => c.Id)); // its newest message is newer than Teams' own time
        Assert.Equal(["b"], ChatView.Search(ordered, "sara").Select(c => c.Id));
        Assert.Equal(["a"], ChatView.Search(ordered, "LUNCH").Select(c => c.Id));
        Assert.Equal(["b"], ChatView.Search(ordered, "release").Select(c => c.Id));
        Assert.Equal(2, ChatView.Search(ordered, " ").Count);
    }

    [Fact]
    public void First_names_come_from_login_like_names_too()
    {
        Assert.Equal("Lamia", ChatView.FirstName("Lamia.Eid"));
        Assert.Equal("Lamia", ChatView.FirstName("lamia_eid"));
        Assert.Equal("Lamia", ChatView.FirstName("lamia.eid@corp.com"));
        Assert.Equal("Lamia Eid", ChatView.Readable("Lamia.Eid"));
        Assert.Equal("Layla Hammoud", ChatView.Readable("Layla Hammoud"));
        Assert.Equal("Mohammad", ChatView.Readable("Mohammad"));
        Assert.Equal("Abdelhamid", ChatView.FirstName("Abdelhamid"));
        Assert.Equal("", ChatView.FirstName(null));
    }

    [Fact]
    public void The_box_names_who_a_message_goes_to()
    {
        Assert.Equal("Message", ChatView.ComposeHint([]));
        Assert.Equal("Message Layla", ChatView.ComposeHint(["Layla Hammoud"]));
        Assert.Equal("Message Lamia", ChatView.ComposeHint(["Lamia.Eid"]));
        Assert.Equal("Message group", ChatView.ComposeHint(["Layla Hammoud", "Omar Khalil"]));
        Assert.Equal("Message Release crew", ChatView.ComposeHint(["Layla Hammoud", "Omar Khalil"], " Release crew "));
        Assert.Equal("Message Layla", ChatView.ComposeHint(Chat(ChatKind.OneOnOne, [Layla])));
        Assert.Equal("Message Release crew", ChatView.ComposeHint(Chat(ChatKind.Group, [Layla, Omar], topic: "Release crew")));
        Assert.Equal("Message group", ChatView.ComposeHint(Chat(ChatKind.Group, [Layla, Omar])));
    }

    [Fact]
    public void New_chat_finds_the_one_to_one_chat_a_Jira_person_already_has()
    {
        var team = new List<TeamMember> { new("j-1", "Layla Hammoud"), new("j-2", "omar.khalil"), new("j-3", "Sara Nassar") };
        var withLayla = new ChatThread("a", ChatKind.OneOnOne, null, [Layla], null, false, null, Now.AddDays(-2));
        var group = new ChatThread("b", ChatKind.Group, "Release crew", [Layla, Sara], null, false, null, Now);
        var withOmar = new ChatThread("c", ChatKind.OneOnOne, null, [Omar], null, false, null, Now.AddHours(-1));
        Assert.Equal("a", ChatView.OneOnOneWith([group, withLayla, withOmar], "j-1", team, _ => null)?.Id);
        Assert.Equal("c", ChatView.OneOnOneWith([group, withLayla, withOmar], "j-2", team, _ => null)?.Id);
        Assert.Null(ChatView.OneOnOneWith([group, withLayla, withOmar], "j-3", team, _ => null)); // only a group with Sara
    }

    [Fact]
    public void A_persons_issues_are_grouped_by_status_latest_first()
    {
        Crew.Core.Jira.JiraIssue Issue(string key, string who, string status, string category, int hoursAgo) =>
            new(key, key + " summary", status, new Crew.Core.Jira.JiraUser(who, who), null, Now.AddHours(-hoursAgo), null, 0, 0, StatusCategory: category);
        var open = new[]
        {
            Issue("P-1", "j-1", "In Progress", "indeterminate", 5),
            Issue("P-2", "j-2", "In Progress", "indeterminate", 1),
            Issue("P-3", "j-1", "To Do", "new", 2),
            Issue("P-4", "j-1", "In Progress", "indeterminate", 1),
        };
        var groups = ChatView.IssuesOf(open, "j-1");
        Assert.Equal(["To Do", "In Progress"], groups.Select(g => g.Title));
        Assert.Equal(["P-4", "P-1"], groups[1].Issues.Select(i => i.Key));
        Assert.Empty(ChatView.IssuesOf(open, "j-9"));
    }
}
