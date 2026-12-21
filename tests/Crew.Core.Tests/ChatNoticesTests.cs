using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class ChatNoticesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private static ChatPost Post(string id, string chat = "19:abc@thread.v2", int minute = 0, string text = "hi", bool mine = false, string from = "Layla Hammoud") =>
        new(id, chat, mine ? "me" : "layla", from, T0.AddMinutes(minute), text, mine, T0.AddMinutes(minute), [], []);

    private static ChatThread Chat(string id, ChatKind kind = ChatKind.OneOnOne, string? topic = null, bool unread = true, DateTimeOffset? readUntil = null) =>
        new(id, kind, topic, [new ChatPerson("layla", "Layla Hammoud"), new ChatPerson("omar", "Omar Saad")], null, unread, readUntil, T0);

    [Fact]
    public void A_message_goes_nowhere_when_mine_or_on_screen_to_the_window_when_crew_is_in_front_else_to_windows()
    {
        var other = Post("1");
        Assert.Equal(ChatNoticeWay.None, ChatNotices.Way(Post("2", mine: true), false, false, false, true));
        Assert.Equal(ChatNoticeWay.None, ChatNotices.Way(other, chatOnScreen: true, false, true, true));
        Assert.Equal(ChatNoticeWay.InWindow, ChatNotices.Way(other, false, crewInFront: true, true, true));
        Assert.Equal(ChatNoticeWay.Windows, ChatNotices.Way(other, false, false, windowOnScreen: true, windowsNotifications: true));
        Assert.Equal(ChatNoticeWay.Windows, ChatNotices.Way(other, false, false, windowOnScreen: false, windowsNotifications: true));
        // Windows notifications off: Crew's own toast while its window is on screen, as before; nothing when it isn't.
        Assert.Equal(ChatNoticeWay.InWindow, ChatNotices.Way(other, false, false, windowOnScreen: true, windowsNotifications: false));
        Assert.Equal(ChatNoticeWay.None, ChatNotices.Way(other, false, false, windowOnScreen: false, windowsNotifications: false));
    }

    [Fact]
    public void The_title_is_the_sender_and_in_a_group_their_first_name_and_the_chat()
    {
        Assert.Equal("Layla Hammoud", ChatNotices.Title(Post("1"), Chat("c")));
        Assert.Equal("Layla · Release crew", ChatNotices.Title(Post("1"), Chat("g", ChatKind.Group, "Release crew")));
        Assert.Equal("Layla · Layla, Omar", ChatNotices.Title(Post("1"), Chat("g", ChatKind.Group)));
        Assert.Equal("Someone", ChatNotices.Title(Post("1", from: " "), null));
    }

    [Fact]
    public void The_text_is_one_line_cut_near_200_characters_and_a_file_when_there_are_no_words()
    {
        Assert.Equal("@Omar can you look at this", ChatNotices.Text(Post("1", text: "@Omar can you look at\nthis")));
        var cut = ChatNotices.Text(Post("1", text: new string('a', 500)));
        Assert.Equal(ChatNotices.TextMax, cut.Length);
        Assert.EndsWith("…", cut);
        var file = Post("1", text: "") with { Files = [new ChatFile("report.pdf", "https://x")] };
        Assert.Equal("report.pdf", ChatNotices.Text(file));
    }

    [Fact]
    public void One_notification_per_chat_counts_its_messages_until_the_chat_is_read()
    {
        var notices = new ChatNotices();
        var first = notices.Add(Post("1"), Chat("19:abc@thread.v2"), T0);
        Assert.Equal(1, first.Count);
        Assert.Null(first.More);
        var third = notices.Add(Post("2", minute: 1), null, T0);
        third = notices.Add(Post("3", minute: 2), null, T0);
        Assert.Equal(3, third.Count);
        Assert.Equal("3 new messages", third.More);
        Assert.Equal(first.Tag, third.Tag); // the same chat: the same notification, replaced
        Assert.NotEqual(first.Tag, notices.Add(Post("4", chat: "19:other@thread.v2"), null, T0).Tag);

        Assert.True(notices.Clear("19:abc@thread.v2"));
        Assert.False(notices.Clear("19:abc@thread.v2"));
        Assert.Equal(1, notices.Add(Post("5", minute: 3), null, T0).Count); // counts again from one
    }

    [Fact]
    public void A_chat_read_elsewhere_after_its_newest_notice_comes_off_one_read_before_it_stays()
    {
        var notices = new ChatNotices();
        notices.Add(Post("1", chat: "a", minute: 5), null, T0);
        notices.Add(Post("2", chat: "b", minute: 5), null, T0);
        var read = notices.ReadNow([
            Chat("a", unread: false, readUntil: T0.AddMinutes(6)), // read in Teams after the message
            Chat("b", unread: false, readUntil: T0.AddMinutes(4)), // read before it: the list hasn't caught up
            Chat("c", unread: false, readUntil: T0.AddMinutes(9)), // no notification
        ]);
        Assert.Equal(["a"], read);
        Assert.Equal(0, notices.Count("a"));
        Assert.Equal(1, notices.Count("b"));
    }

    [Fact]
    public void A_new_message_soon_after_a_pop_up_replaces_it_quietly_so_a_reply_being_typed_is_not_popped_over()
    {
        var notices = new ChatNotices();
        var first = notices.Add(Post("1"), null, T0);
        Assert.False(first.Quiet);
        notices.Popped(first.ChatId, T0);
        Assert.True(notices.Add(Post("2"), null, T0.AddSeconds(40)).Quiet); // the latest words and count, no pop-up
        var later = notices.Add(Post("3"), null, T0 + ChatNotices.QuietFor);
        Assert.False(later.Quiet); // a while after: it pops up again
        Assert.Equal(("3 new messages", 3), (later.More, later.Count));

        // Held while you were away (never popped): the next one pops up.
        notices.Add(Post("4", chat: "b"), null, T0);
        Assert.False(notices.Add(Post("5", chat: "b"), null, T0.AddSeconds(10)).Quiet);
        // Read: the chat starts over, and its next notification pops up.
        notices.Popped("b", T0.AddSeconds(10));
        notices.Clear("b");
        Assert.False(notices.Add(Post("6", chat: "b"), null, T0.AddSeconds(20)).Quiet);
    }

    [Fact]
    public void A_reply_teams_did_not_take_is_back_in_the_box_of_the_chats_next_notifications_until_the_chat_is_read()
    {
        var notices = new ChatNotices();
        notices.Failed("a", "on it, give me 5", T0); // from a notification left from before a restart: none counted
        var next = notices.Add(Post("1", chat: "a"), null, T0.AddMinutes(1));
        Assert.Equal(("on it, give me 5", 1), (next.Reply, next.Count));
        Assert.Equal("on it, give me 5", notices.Add(Post("2", chat: "a"), null, T0.AddMinutes(2)).Reply);
        notices.Clear("a"); // read, or the reply went
        Assert.Null(notices.Add(Post("3", chat: "a"), null, T0.AddMinutes(3)).Reply);
        Assert.Null(notices.Add(Post("4", chat: "b"), null, T0).Reply);
    }

    [Fact]
    public void The_reply_box_starts_with_the_kept_reply_and_content_without_the_box_is_left_as_it_was()
    {
        const string payload = "<toast launch='chat=19%3Aabc'><visual><binding template='ToastGeneric'><text>Couldn't send</text></binding></visual>"
            + "<actions><input id='reply' type='text' placeHolderContent='Reply' title=''/><action content='Send' arguments='chat=1' hint-inputId='reply'/></actions></toast>";
        var reply = "it's <done> & \"shipped\"";
        var with = System.Xml.Linq.XDocument.Parse(ChatNotices.WithReply(payload, "reply", reply));
        var box = with.Descendants("input").Single();
        Assert.Equal(reply, (string?)box.Attribute("defaultInput"));
        Assert.Equal("Reply", (string?)box.Attribute("placeHolderContent"));
        Assert.Equal("Send", (string?)with.Descendants("action").Single().Attribute("content"));

        Assert.Equal(payload, ChatNotices.WithReply(payload, "other", reply)); // no such box
        Assert.Equal("not xml <", ChatNotices.WithReply("not xml <", "reply", reply));
    }

    [Fact]
    public void Notifications_left_from_before_a_restart_come_off_once_the_list_says_their_chat_is_read()
    {
        var notices = new ChatNotices();
        notices.Add(Post("1", chat: "c", minute: 5), null, T0); // notified since the start: ReadNow's, not a leftover
        var list = new List<ChatThread> { Chat("a", unread: false), Chat("b", unread: true), Chat("c", unread: false) };
        Assert.Equal(["a"], notices.Leftovers(list)); // after a restart nothing counts a's: its tag comes off
        Assert.Empty(notices.Leftovers(list)); // once
        list[1] = Chat("b", unread: false); // b read in Teams later
        Assert.Equal(["b"], notices.Leftovers(list));

        notices.Reset(); // Microsoft disconnected, notifications off: everything forgotten
        Assert.Equal(0, notices.Count("c"));
        Assert.Equal(["a", "b", "c"], notices.Leftovers(list));
        Assert.Equal(1, notices.Add(Post("2", chat: "c"), null, T0).Count); // a new account doesn't inherit the counts
    }

    [Fact]
    public void The_tag_is_short_and_the_same_for_a_chat_every_time()
    {
        var id = "19:8f3b2c1a-1111-2222-3333-444455556666_aaaabbbb-cccc-dddd-eeee-ffff00001111@unq.gbl.spaces";
        Assert.Equal(ChatNotices.Tag(id), ChatNotices.Tag(id));
        Assert.True(ChatNotices.Tag(id).Length <= 64);
        Assert.NotEqual(ChatNotices.Tag(id), ChatNotices.Tag(id + "x"));
    }
}
