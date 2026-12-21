using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>
/// Windows notifications for Teams chat messages that arrive while Crew isn't the window in front (Settings → Microsoft
/// → Teams chat → Windows notifications; the title bar's chats decide, <see cref="ChatNotices.Way"/>): one per chat
/// (its <see cref="ChatNotices.Tag"/> in <see cref="ChatNotices.Group"/>), replaced as more arrive ("3 new messages"),
/// with a Reply box and Send, and Open. They go through Crew's one notification path, <see cref="Toasts"/>:
/// <see cref="Toasts.ShowChat"/> shows one, <see cref="Toasts.Handle"/> takes its clicks (live, or as the activation
/// that started Crew) and calls <see cref="Opened"/> or <see cref="Reply"/> here, <see cref="Toasts.RemoveAsync"/> takes
/// one off and <see cref="Toasts.RemoveGroupAsync"/> all of them. This class keeps the per-chat count and says when a
/// chat's notification comes off: read in Crew, read elsewhere as the chat list says (one left from before a restart
/// too), and all of them when Microsoft is disconnected or the notifications are turned off (<see cref="Reset"/>). A
/// new message soon after a pop-up replaces it quietly, and a reply Teams didn't take is back in the box, so a reply
/// isn't lost. While you're away none shows (Toasts' rule); the chat keeps counting, so the first one after says how
/// many came. The log says what happened to which chat's notification, never a message's words or a reply's.
/// </summary>
public static class ChatNotifications
{
    private static readonly ChatNotices Notices = new();
    private static bool _started;
    private static bool _on; // Settings → Microsoft → Chat notifications, as last read

    /// <summary>
    /// At start: chats read in Crew, or read elsewhere as the list says, lose their notification; all of them go when
    /// the notifications are turned off.
    /// </summary>
    public static void Start()
    {
        if (_started) return;
        _started = true;
        var chat = TeamsChat.Instance;
        // Also one left in Action Center from before a restart (said in the log only when Crew had shown one).
        chat.ChatRead += id => Remove(id, "read in Crew", log: Notices.Clear(id));
        chat.Changed += () =>
        {
            var chats = chat.Chats;
            foreach (var id in Notices.ReadNow(chats)) Remove(id, "read elsewhere");
            // Ones left from before a restart: nothing counts them, so a chat read since (in Teams) takes its tag off.
            var left = Notices.Leftovers(chats);
            foreach (var id in left) Remove(id, "", log: false);
            if (left.Count > 0) Log.Write($"chat notice: took off any left from before for {left.Count} read chat(s)");
        };
        var host = AppHost.Instance;
        _on = host.Settings.TeamsChatNotify;
        host.SettingsReloaded += () =>
        {
            var on = AppHost.Instance.Settings.TeamsChatNotify;
            if (_on && !on) Reset("notifications turned off");
            _on = on;
        };
    }

    /// <summary>
    /// Every chat's notification comes off Windows (Action Center too) and the counts and kept replies start over:
    /// Microsoft disconnected (or another account), or the notifications turned off.
    /// </summary>
    public static void Reset(string why)
    {
        Notices.Reset();
        _ = RemoveAllAsync();
        async Task RemoveAllAsync()
        {
            try
            {
                await Toasts.RemoveGroupAsync(ChatNotices.Group);
                Log.Write($"chat notice: all removed ({why})");
            }
            catch (Exception ex) { Log.Write($"chat notice: couldn't remove them all: {ex.Message}"); }
        }
    }

    /// <summary>
    /// A message from someone, while Crew isn't in front: its chat's notification, shown or replaced (quietly when it
    /// popped up a moment ago, <see cref="ChatNotices.QuietFor"/>), a reply Teams didn't take still in its box.
    /// </summary>
    public static void Show(ChatPost post, ChatThread? chat)
    {
        var now = DateTimeOffset.Now;
        var n = Notices.Add(post, chat, now);
        var shown = Toasts.ShowChat(n.ChatId, n.Title, n.Text, n.More, n.At, n.Tag, ChatNotices.Group, n.Reply, n.Quiet);
        if (shown && !n.Quiet) Notices.Popped(n.ChatId, now);
        Log.Write(!shown ? $"chat notice: held for {n.Tag} while you're away ({n.Count} new)"
            : $"chat notice: {(n.Quiet ? "replaced quietly" : "shown")} for {n.Tag} ({n.Count} new{(n.Reply is null ? "" : ", unsent reply kept")})");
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
        // The reply stays in the box, of this notification and of the chat's next one, to send again without retyping.
        var now = DateTimeOffset.Now;
        Notices.Failed(chatId, text, now);
        if (Toasts.ShowChat(chatId, "Couldn't send", sent.Error ?? "Teams didn't take your reply.", null, now, tag, ChatNotices.Group, reply: text))
            Notices.Popped(chatId, now);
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
