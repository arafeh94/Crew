using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Crew.Core.Teams;

/// <summary>Where a new chat message is told: nowhere, Crew's own toast in its window, or a Windows notification.</summary>
public enum ChatNoticeWay { None, InWindow, Windows }

/// <summary>
/// A chat's Windows notification as it stands: its tag (one notification per chat, replaced as more arrive), the
/// title (the sender, and the chat for a group), the newest message's words, how many came since the chat was last
/// read here ("3 new messages", null for one), and when the newest came. <paramref name="Quiet"/>: it replaces the
/// chat's notification without popping up (one popped a moment ago, and a reply may be being typed in it).
/// <paramref name="Reply"/>: a reply Teams didn't take, put back in the Reply box.
/// </summary>
public record ChatNotice(string ChatId, string Tag, string Title, string Text, string? More, int Count, DateTimeOffset At,
    bool Quiet = false, string? Reply = null);

/// <summary>
/// The words and the bookkeeping of new-message notices, apart from showing them: where a message is told
/// (<see cref="Way"/>), and each chat's Windows notification, one per chat (<see cref="Add"/> counts the messages it
/// stands for until the chat is read, <see cref="Clear"/>, or read elsewhere, <see cref="ReadNow"/>; one left from
/// before Crew started comes off when the list says its chat is read, <see cref="Leftovers"/>). Never a message's
/// words, nor a reply's, in the log: the tag stands for the chat.
/// </summary>
public sealed class ChatNotices
{
    /// <summary>A notification's message is cut to about this many characters.</summary>
    public const int TextMax = 200;

    /// <summary>The Windows notification group every chat's notification is in (its tag says which chat).</summary>
    public const string Group = "teams-chat";

    /// <summary>
    /// After a chat's notification popped up, the next ones for the chat replace it this long without popping (they
    /// go to the notification center): a pop-up would come back with an empty Reply box over one being typed in.
    /// </summary>
    public static readonly TimeSpan QuietFor = TimeSpan.FromMinutes(2);

    private sealed class Shown
    {
        public int Count;
        public DateTimeOffset At; // the newest message it told
        public DateTimeOffset? Popped; // when it last popped up
        public string? Reply; // a reply Teams didn't take: back in the box of the chat's next notification
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Shown> _shown = [];
    private readonly HashSet<string> _accounted = []; // chats whose notification this session knows about (Leftovers)

    /// <summary>
    /// Where a new message goes: nowhere when it's the user's own or its chat is on screen; Crew's toast when Crew is
    /// the window in front; else a Windows notification when they're on (Settings), else Crew's toast while its
    /// window is on screen (as before Windows notifications), else nowhere.
    /// </summary>
    public static ChatNoticeWay Way(ChatPost post, bool chatOnScreen, bool crewInFront, bool windowOnScreen, bool windowsNotifications) =>
        post.Mine || chatOnScreen ? ChatNoticeWay.None
        : crewInFront ? ChatNoticeWay.InWindow
        : windowsNotifications ? ChatNoticeWay.Windows
        : windowOnScreen ? ChatNoticeWay.InWindow
        : ChatNoticeWay.None;

    /// <summary>A message's title: the sender ("Someone" when Teams gives no name), and "· the chat" in a group.</summary>
    public static string Title(ChatPost post, ChatThread? chat)
    {
        var from = post.FromName.Trim().Length > 0 ? post.FromName.Trim() : "Someone";
        return chat is { Kind: ChatKind.Group } ? $"{ChatView.FirstName(from)} · {chat.Title}" : from;
    }

    /// <summary>The message on one line, mentions as "@Name", cut to <see cref="TextMax"/>; its file or meeting when it has no words.</summary>
    public static string Text(ChatPost post)
    {
        var line = ChatView.OneLine(post.Text, TextMax);
        return line.Length > 0 && !post.Deleted && post.Meeting is null ? line : ChatView.Summary(post);
    }

    /// <summary>"3 new messages" for more than one; null for one.</summary>
    public static string? More(int count) => count > 1 ? $"{count} new messages" : null;

    /// <summary>
    /// A chat's notification tag: short and the same for the chat every time (Windows takes 64 characters at most, and
    /// Teams' chat ids are longer), so a new one replaces the last and a read removes it.
    /// </summary>
    public static string Tag(string chatId) =>
        "c" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(chatId)))[..31].ToLowerInvariant();

    /// <summary>
    /// A notification's content (Windows' toast XML) with its text box <paramref name="box"/> starting with
    /// <paramref name="reply"/> (<c>defaultInput</c>: Windows' notification builder has no way to give a box its text).
    /// The content as it was when it has no such box or doesn't read as XML.
    /// </summary>
    public static string WithReply(string payload, string box, string reply)
    {
        try
        {
            var doc = XDocument.Parse(payload);
            var input = doc.Descendants("input").FirstOrDefault(i => (string?)i.Attribute("id") == box && (string?)i.Attribute("type") == "text");
            if (input is null) return payload;
            input.SetAttributeValue("defaultInput", reply);
            return doc.Root!.ToString(SaveOptions.DisableFormatting);
        }
        catch (System.Xml.XmlException) { return payload; }
    }

    /// <summary>
    /// A new message from someone, at <paramref name="now"/>: the chat's notification now, counting the messages since it
    /// was last read here, quiet while one popped up less than <see cref="QuietFor"/> ago (<see cref="Popped"/>), with
    /// a reply Teams didn't take back in its box (<see cref="Failed"/>).
    /// </summary>
    public ChatNotice Add(ChatPost post, ChatThread? chat, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_shown.TryGetValue(post.ChatId, out var s)) _shown[post.ChatId] = s = new Shown { At = post.At };
            s.Count++;
            if (post.At > s.At) s.At = post.At;
            _accounted.Add(post.ChatId);
            var quiet = s.Popped is { } popped && now - popped < QuietFor;
            return new ChatNotice(post.ChatId, Tag(post.ChatId), Title(post, chat), Text(post), More(s.Count), s.Count, post.At, quiet, s.Reply);
        }
    }

    /// <summary>The chat's notification popped up at <paramref name="now"/> (it was shown, not <see cref="ChatNotice.Quiet"/>).</summary>
    public void Popped(string chatId, DateTimeOffset now)
    {
        lock (_gate)
            if (_shown.TryGetValue(chatId, out var s)) s.Popped = now;
    }

    /// <summary>
    /// A reply typed in the chat's notification that Teams didn't take, at <paramref name="now"/>: kept (in memory only)
    /// for the box of the chat's next notification, the one that says so and a new message's after it, until the chat
    /// is read or a reply goes.
    /// </summary>
    public void Failed(string chatId, string reply, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_shown.TryGetValue(chatId, out var s)) _shown[chatId] = s = new Shown { At = now };
            s.Reply = reply;
            _accounted.Add(chatId);
        }
    }

    /// <summary>The chat was read (or replied to) here: its count starts over. True when it had a notification.</summary>
    public bool Clear(string chatId)
    {
        lock (_gate) return _shown.Remove(chatId);
    }

    /// <summary>
    /// The chats with a notification that the list now says were read (in Teams or anywhere) after the newest message
    /// it told: those come off. A chat read before that message keeps it.
    /// </summary>
    public IReadOnlyList<string> ReadNow(IReadOnlyList<ChatThread> chats)
    {
        lock (_gate)
        {
            if (_shown.Count == 0) return [];
            var read = chats.Where(c => _shown.TryGetValue(c.Id, out var s) && !c.Unread && c.ReadUntil is { } until && until >= s.At)
                .Select(c => c.Id).ToList();
            foreach (var id in read) _shown.Remove(id);
            return read;
        }
    }

    /// <summary>
    /// The chats in the list that are read and whose notification, if one is still in Windows, was left from before
    /// Crew started (nothing here knows it: the counts live in memory): each once, for its tag to come off (taking off a
    /// tag Windows doesn't have does nothing). A chat still unread is looked at again in a later list, and comes off
    /// once it's read; one notified since Crew started is <see cref="ReadNow"/>'s.
    /// </summary>
    public IReadOnlyList<string> Leftovers(IReadOnlyList<ChatThread> chats)
    {
        lock (_gate) return chats.Where(c => !c.Unread && _accounted.Add(c.Id)).Select(c => c.Id).ToList();
    }

    /// <summary>How many messages the chat's notification stands for now (0: none).</summary>
    public int Count(string chatId)
    {
        lock (_gate) return _shown.TryGetValue(chatId, out var s) ? s.Count : 0;
    }

    /// <summary>Forgets every chat, counts and kept replies too (Microsoft disconnected, notifications turned off).</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _shown.Clear();
            _accounted.Clear();
        }
    }
}
