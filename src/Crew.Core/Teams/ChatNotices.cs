using System.Security.Cryptography;
using System.Text;

namespace Crew.Core.Teams;

/// <summary>Where a new chat message is told: nowhere, Crew's own toast in its window, or a Windows notification.</summary>
public enum ChatNoticeWay { None, InWindow, Windows }

/// <summary>
/// A chat's Windows notification as it stands: its tag (one notification per chat, replaced as more arrive), the
/// title (the sender, and the chat for a group), the newest message's words, how many came since the chat was last
/// read here ("3 new messages", null for one), and when the newest came.
/// </summary>
public record ChatNotice(string ChatId, string Tag, string Title, string Text, string? More, int Count, DateTimeOffset At);

/// <summary>
/// The words and the bookkeeping of new-message notices, apart from showing them: where a message is told
/// (<see cref="Way"/>), and each chat's Windows notification, one per chat (<see cref="Add"/> counts the messages it
/// stands for until the chat is read, <see cref="Clear"/>, or read elsewhere, <see cref="ReadNow"/>). Never a
/// message's words in the log: the tag stands for the chat.
/// </summary>
public sealed class ChatNotices
{
    /// <summary>A notification's message is cut to about this many characters.</summary>
    public const int TextMax = 200;

    /// <summary>The Windows notification group every chat's notification is in (its tag says which chat).</summary>
    public const string Group = "teams-chat";

    private readonly object _gate = new();
    private readonly Dictionary<string, (int Count, DateTimeOffset At)> _shown = [];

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

    /// <summary>A new message from someone: the chat's notification now, counting the messages since it was last read here.</summary>
    public ChatNotice Add(ChatPost post, ChatThread? chat)
    {
        int count;
        lock (_gate)
        {
            count = (_shown.TryGetValue(post.ChatId, out var was) ? was.Count : 0) + 1;
            var at = was.At > post.At ? was.At : post.At;
            _shown[post.ChatId] = (count, at);
        }
        return new ChatNotice(post.ChatId, Tag(post.ChatId), Title(post, chat), Text(post), More(count), count, post.At);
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

    /// <summary>How many messages the chat's notification stands for now (0: none).</summary>
    public int Count(string chatId)
    {
        lock (_gate) return _shown.TryGetValue(chatId, out var s) ? s.Count : 0;
    }

    /// <summary>Forgets every chat (Microsoft disconnected, notifications turned off).</summary>
    public void Reset()
    {
        lock (_gate) _shown.Clear();
    }
}
