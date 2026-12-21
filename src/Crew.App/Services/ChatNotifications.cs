using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>
/// Windows notifications for Teams chat messages that arrive while Crew isn't the window in front (Settings → Microsoft
/// → Teams chat → Windows notifications; the title bar's chats decide, <see cref="ChatNotices.Way"/>): one per chat
/// (its <see cref="ChatNotices.Tag"/> in <see cref="ChatNotices.Group"/>), replaced as more arrive ("3 new messages"),
/// with a Reply box and Send, and Open. They go through Crew's one notification path, <see cref="Toasts"/>:
/// <see cref="Toasts.ShowChat"/> shows one, <see cref="Toasts.Handle"/> takes its clicks (live, or as the activation
/// that started Crew) and calls <see cref="Opened"/> or <see cref="Reply"/> here, <see cref="Toasts.RemoveAsync"/> takes
/// one off. This class keeps the per-chat count and says when a chat's notification comes off: read in Crew, or read
/// elsewhere as the chat list says. While you're away none shows (Toasts' rule); the chat keeps counting, so the first
/// one after says how many came. The log says what happened to which chat's notification, never a message's words.
/// </summary>
public static class ChatNotifications
{
    private static readonly ChatNotices Notices = new();
    private static bool _started;

    /// <summary>At start: chats read in Crew, or read elsewhere as the list says, lose their notification.</summary>
    public static void Start()
    {
        if (_started) return;
        _started = true;
        var chat = TeamsChat.Instance;
        // Also one left in Action Center from before a restart (said in the log only when Crew had shown one).
        chat.ChatRead += id => Remove(id, "read in Crew", log: Notices.Clear(id));
        chat.Changed += () =>
        {
            foreach (var id in Notices.ReadNow(chat.Chats)) Remove(id, "read elsewhere");
        };
    }

    /// <summary>A message from someone, while Crew isn't in front: its chat's notification, shown or replaced.</summary>
    public static void Show(ChatPost post, ChatThread? chat)
    {
        var n = Notices.Add(post, chat);
        Log.Write(Toasts.ShowChat(n.ChatId, n.Title, n.Text, n.More, n.At, n.Tag, ChatNotices.Group)
            ? $"chat notice: shown for {n.Tag} ({n.Count} new)"
            : $"chat notice: held for {n.Tag} while you're away ({n.Count} new)");
    }

    /// <summary>A chat notification's click or Open: Windows took it away, so the chat starts counting again.</summary>
    public static void Opened(string chatId)
    {
        Log.Write($"chat notice: opened {ChatNotices.Tag(chatId)}");
        Notices.Clear(chatId);
    }

    /// <summary>A chat notification's Send: the reply goes to Teams, Crew stays where it is.</summary>
    public static void Reply(string chatId, string typed)
    {
        var text = typed.Trim();
        if (text.Length == 0) Log.Write($"chat notice: Send with nothing typed ({ChatNotices.Tag(chatId)})");
        else _ = Task.Run(() => ReplyAsync(chatId, text));
    }

    /// <summary>Sends the reply typed in a notification. When Teams refuses, a notification says so, with the box to try again.</summary>
    private static async Task ReplyAsync(string chatId, string text)
    {
        var tag = ChatNotices.Tag(chatId);
        ChatResult<ChatPost> sent;
        try { sent = await TeamsChat.Instance.SendAsync(chatId, text); }
        catch (Exception ex)
        {
            Log.Error("chat notice: reply", ex);
            sent = new(null, ChatProblem.Failed, "Couldn't reach Teams.");
        }
        if (sent.Ok)
        {
            Log.Write($"chat notice: reply sent to {tag}");
            Notices.Clear(chatId);
            Remove(chatId, "replied");
            return;
        }
        Log.Write($"chat notice: reply to {tag} not sent ({sent.Problem})");
        _ = Toasts.ShowChat(chatId, "Couldn't send", sent.Error ?? "Teams didn't take your reply.", null, DateTimeOffset.Now, tag, ChatNotices.Group);
    }

    /// <summary>Takes the chat's notification off Windows (Action Center too).</summary>
    private static void Remove(string chatId, string why, bool log = true)
    {
        var tag = ChatNotices.Tag(chatId);
        _ = RemoveAsync();
        async Task RemoveAsync()
        {
            try
            {
                await Toasts.RemoveAsync(tag, ChatNotices.Group);
                if (log) Log.Write($"chat notice: removed {tag} ({why})");
            }
            catch (Exception ex) { Log.Write($"chat notice: couldn't remove {tag}: {ex.Message}"); }
        }
    }
}
