using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>What a message's menu does in Teams (<see cref="Views.ChatMessageMenu"/>), and the messages saved in Crew.</summary>
public sealed partial class TeamsChat
{
    /// <summary>The messages the user saved (this PC's: Graph can't reach Teams' own Saved).</summary>
    public SavedMessages Saved { get; } = new(Path.Combine(Paths.LocalState, "chat-saved.json"));

    /// <summary>A chat's last messages, read without opening it (the chat on screen stays the one followed).</summary>
    public Task<ChatResult<MessagePage>> PeekAsync(string chatId, CancellationToken ct = default) =>
        RunAsync("read chat", (c, t) => c.MessagesAsync(chatId, 30, t), ct);

    /// <summary>Sends a message quoting <paramref name="to"/>; the open chat and the list take it at once, as any other.</summary>
    public async Task<ChatResult<ChatPost>> ReplyAsync(ChatPost to, string text, IReadOnlyList<ChatPerson>? mentions = null, CancellationToken ct = default,
        IReadOnlyList<OutgoingPicture>? pictures = null, IReadOnlyList<SharedFile>? files = null)
    {
        var sent = await RunAsync("reply", (c, t) => (pictures is { Count: > 0 } ? _uploader ?? c : c).ReplyAsync(to.ChatId, to.Id, text, t, mentions, pictures, files), ct);
        if (sent.Ok) Posted(to.ChatId, sent.Value!);
        return sent;
    }

    public Task<ChatResult<bool>> PinMessageAsync(ChatPost post, CancellationToken ct = default) =>
        RunAsync("pin", (c, t) => c.PinMessageAsync(post.ChatId, post.Id, t), ct);

    /// <summary>Marks the chat unread from the message on, in Teams too.</summary>
    public async Task<ChatResult<bool>> MarkUnreadAsync(ChatPost post, CancellationToken ct = default)
    {
        var tenant = _inbox.Chats.FirstOrDefault(c => c.Id == post.ChatId)?.TenantId ?? TeamsClock.TenantId;
        var done = await RunAsync("mark unread", (c, t) => c.MarkUnreadAsync(post.ChatId, tenant, post.At, t), ct);
        if (done.Ok)
        {
            _inbox.MarkUnread(post.ChatId, ChatClient.ReadBefore(post.At));
            Raise();
        }
        return done;
    }
}
