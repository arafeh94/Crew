using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Teams;

/// <summary>What the message menu does in Teams: reply with a quote, pin for everyone, mark unread.</summary>
public partial class ChatClient
{
    /// <summary>
    /// Sends a message that quotes one of the chat's, as Teams' own Reply does (delegated ChatMessage.Send).
    /// https://learn.microsoft.com/graph/api/chatmessage-replywithquote
    /// </summary>
    public async Task<ChatResult<ChatPost>> ReplyAsync(string chatId, string messageId, string text, CancellationToken ct, IReadOnlyList<ChatPerson>? mentions = null,
        IReadOnlyList<OutgoingPicture>? pictures = null, IReadOnlyList<SharedFile>? files = null)
    {
        if (string.IsNullOrWhiteSpace(text) && pictures is not { Count: > 0 } && files is not { Count: > 0 }) return new(null, ChatProblem.Failed, "Nothing to send.");
        var body = new JsonObject { ["messageIds"] = new JsonArray(messageId), ["replyMessage"] = SendBody(text, mentions, pictures, files) };
        var (json, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/chats/{Esc(chatId)}/messages/replyWithQuote", body, ct);
        if (problem is not null) return problem.Result.As<ChatPost>();
        return ParseMessage(json, chatId, myUserId) is { } sent
            ? ChatResult<ChatPost>.Of(sent with { Mine = true })
            : new(null, ChatProblem.Failed, "Teams took the message but sent nothing back.");
    }

    /// <summary>
    /// Pins a message at the top of the chat for everyone in it (delegated Chat.ReadWrite).
    /// https://learn.microsoft.com/graph/api/chat-post-pinnedmessages
    /// </summary>
    public async Task<ChatResult<bool>> PinMessageAsync(string chatId, string messageId, CancellationToken ct)
    {
        var body = new JsonObject { ["message@odata.bind"] = $"{Graph}/chats/{chatId}/messages/{messageId}" };
        var (_, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/chats/{Esc(chatId)}/pinnedMessages", body, ct);
        return problem?.Result ?? ChatResult<bool>.Of(true);
    }

    /// <summary>
    /// Marks the chat unread for the user from <paramref name="from"/> on (delegated Chat.ReadWrite).
    /// https://learn.microsoft.com/graph/api/chat-markchatunreadforuser
    /// </summary>
    public async Task<ChatResult<bool>> MarkUnreadAsync(string chatId, string tenantId, DateTimeOffset from, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["user"] = new JsonObject { ["id"] = myUserId, ["tenantId"] = tenantId },
            ["lastMessageReadDateTime"] = ReadBefore(from).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        };
        var (_, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/chats/{Esc(chatId)}/markChatUnreadForUser", body, ct);
        return problem?.Result ?? ChatResult<bool>.Of(true);
    }

    /// <summary>The last read time that leaves a message sent at <paramref name="at"/> unread.</summary>
    public static DateTimeOffset ReadBefore(DateTimeOffset at) => at.AddMilliseconds(-1);

    /// <summary>The message a reply quotes, as a Markup quote over the reply's own words; null when it quotes none.</summary>
    private static string? Quoted(JsonArray attachments)
    {
        foreach (var a in attachments)
        {
            if (Str(a?["contentType"]) != "messageReference" || Str(a?["content"]) is not { } content) continue;
            try
            {
                var quote = JsonNode.Parse(content);
                var words = ChatText.Plain(Str(quote?["messagePreview"]), html: true);
                return ChatMessages.Quote(Str(quote?["messageSender"]?["user"]?["displayName"]) ?? "", words.Length > 0 ? words : "[file]");
            }
            catch (JsonException) { return null; }
        }
        return null;
    }
}
