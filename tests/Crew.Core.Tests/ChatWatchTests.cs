using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class ChatWatchTests
{
    private const string Me = "me";
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private static ChatPost Post(string id, string from, int minute, string text = "hi", string chat = "c1", int? modified = null, bool edited = false, bool deleted = false) =>
        new(id, chat, from, from == Me ? "Me" : "Layla", T0.AddMinutes(minute), text, from == Me, T0.AddMinutes(modified ?? minute), [], [],
            Edited: edited, Deleted: deleted);

    private static ChatThread Chat(string id, ChatPost? last, bool unread, DateTimeOffset? readUntil = null) =>
        new(id, ChatKind.OneOnOne, null, [new ChatPerson("layla", "Layla")], last, unread, readUntil ?? T0.AddMinutes(-60), last?.At ?? T0);

    [Fact]
    public void The_first_read_is_not_news_then_each_new_message_from_someone_else_is_told_once()
    {
        var inbox = new ChatInbox();
        Assert.Empty(inbox.Update([Chat("c1", Post("1", "layla", 0), true)]));
        Assert.Equal(1, inbox.Unread);

        var news = inbox.Update([Chat("c1", Post("2", "layla", 1), true), Chat("c2", Post("3", Me, 2), false)]);
        Assert.Equal(["c1"], news.Select(c => c.Id)); // my own message isn't news
        Assert.Empty(inbox.Update([Chat("c1", Post("2", "layla", 1), true)])); // the same message again

        Assert.False(inbox.Tell("2")); // already told by the list: the open chat doesn't tell it again
        Assert.True(inbox.Tell("4"));
        Assert.Empty(inbox.Update([Chat("c1", Post("4", "layla", 3), true)])); // told by the open chat first
    }

    [Fact]
    public void A_message_read_elsewhere_or_older_than_the_known_one_is_not_news()
    {
        var inbox = new ChatInbox();
        inbox.Update([Chat("c1", Post("1", "layla", 5), true)]);
        Assert.Empty(inbox.Update([Chat("c1", Post("2", "layla", 6), false, T0.AddMinutes(7))])); // read in Teams already
        Assert.Empty(inbox.Update([Chat("c1", Post("0", "layla", 1), true)])); // older than what was known
        Assert.Equal(["c2"], inbox.Update([Chat("c2", Post("9", "layla", 8), true)]).Select(c => c.Id)); // a chat not seen before
    }

    [Fact]
    public void Marking_read_and_putting_a_chat_change_the_list_without_news_and_reset_starts_over()
    {
        var inbox = new ChatInbox();
        inbox.Update([Chat("c1", Post("1", "layla", 0), true)]);
        inbox.MarkRead("c1", T0.AddMinutes(1));
        Assert.Equal(0, inbox.Unread);
        Assert.Equal(T0.AddMinutes(1), inbox.Chats[0].ReadUntil);

        inbox.Put(Chat("g1", null, false) with { Kind = ChatKind.Group, Updated = T0.AddMinutes(2) });
        Assert.Equal(["g1", "c1"], inbox.Chats.Select(c => c.Id));

        inbox.Reset();
        Assert.False(inbox.Read);
        Assert.Empty(inbox.Update([Chat("c1", Post("5", "layla", 9), true)]));
    }

    [Fact]
    public void The_open_chat_asks_from_its_latest_change_and_sorts_changes_into_added_edited_and_removed()
    {
        var chat = new ChatConversation("c1");
        chat.Load(new MessagePage([Post("2", "layla", 2, modified: 4), Post("1", Me, 1)], null, []), T0);
        Assert.Equal(T0.AddMinutes(4), chat.Since);

        chat.Sent(Post("3", Me, 5, "mine"));
        var change = chat.Apply(new ChatChanges(
        [
            Post("1", Me, 1, "hi", deleted: true, modified: 6),
            Post("2", "layla", 2, "fixed", edited: true, modified: 6),
            Post("3", Me, 5, "mine", modified: 5),
            Post("4", "layla", 6),
        ], T0.AddMinutes(6), []), T0.AddMinutes(6));

        Assert.Equal(["4"], change.Added.Select(m => m.Id)); // what I sent is known already
        Assert.Equal(["2"], change.Edited.Select(m => m.Id));
        Assert.Equal(["1"], change.Removed);
        Assert.True(change.Any);
        Assert.False(change.LiveChanged);
        Assert.Equal(T0.AddMinutes(6), chat.Since);

        var empty = new ChatConversation("c2");
        empty.Load(new MessagePage([], null, []), T0);
        Assert.Equal(T0.AddMinutes(-1), empty.Since);
    }

    [Fact]
    public void The_call_going_on_follows_teams_started_and_ended_events()
    {
        var started = new ChatCallEvent("call-1", "meeting", true, "layla", "Layla", T0);
        var chat = new ChatConversation("c1");
        chat.Load(new MessagePage([], null, [started]), T0.AddMinutes(1));
        Assert.Equal(new ChatCall("call-1", "meeting", "layla", "Layla", T0), chat.Live);
        Assert.Equal(T0, chat.Since); // asks from the event at least

        var nothing = chat.Apply(new ChatChanges([], T0.AddMinutes(2), [started]), T0.AddMinutes(2));
        Assert.False(nothing.Any); // the same event again changes nothing

        var ended = chat.Apply(new ChatChanges([], T0.AddMinutes(30), [new ChatCallEvent("call-1", "meeting", false, "layla", "Layla", T0.AddMinutes(30))]), T0.AddMinutes(30));
        Assert.True(ended.LiveChanged);
        Assert.Null(ended.Live);
        Assert.Null(chat.Live);
    }

    [Fact]
    public void A_call_is_live_until_its_own_end_and_stale_after_eight_hours()
    {
        var a = new ChatCallEvent("a", "call", true, "x", "X", T0);
        var b = new ChatCallEvent("b", "meeting", true, "y", "Y", T0.AddMinutes(5));
        var endA = new ChatCallEvent("a", "call", false, "x", "X", T0.AddMinutes(10));
        Assert.Equal("b", ChatCalls.Live([a, b, endA], T0.AddMinutes(11))?.CallId); // a's end doesn't end b
        Assert.Null(ChatCalls.Live([a, endA], T0.AddMinutes(11)));
        Assert.Null(ChatCalls.Live([b], T0.AddHours(9)));
        Assert.Null(ChatCalls.Live([], T0));
    }
}
