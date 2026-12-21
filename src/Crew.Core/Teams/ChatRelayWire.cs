using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Teams;

/// <summary>
/// What Crew and the Crew chat relay (the small server in server/ChatRelay) say to each other over the relay's
/// WebSocket. One JSON object a frame, with a "type". The server compiles this file in too (linked, not a copy), so
/// both ends read and write the same shapes.
/// <para>
/// Crew → relay: <c>hello</c> (the Graph subscriptions that are this socket's, each with a hash of its clientState),
/// <c>token</c> (a fresh sign-in token before the one the socket opened with runs out), <c>ping</c>.
/// Relay → Crew: <c>ready</c> (hello taken), <c>notice</c> (one of Graph's change or lifecycle notifications, cut to
/// ids: there is no message text in them), <c>pong</c>, <c>error</c>. A close with <see cref="ReconnectReason"/> asks
/// Crew to connect again at once.
/// </para>
/// </summary>
public static class ChatRelayWire
{
    /// <summary>Where Graph posts change notifications (the subscription's notificationUrl).</summary>
    public const string NotifyPath = "/graph/notify";
    /// <summary>Where Graph posts lifecycle notifications (the subscription's lifecycleNotificationUrl).</summary>
    public const string LifecyclePath = "/graph/lifecycle";
    /// <summary>The WebSocket each Crew keeps open.</summary>
    public const string ListenPath = "/listen";
    /// <summary>The relay's health check: 200 with <see cref="Service"/> when it runs.</summary>
    public const string HealthPath = "/health";
    /// <summary>The name /health answers with, so Crew knows the address is a chat relay and not some other site.</summary>
    public const string Service = "crew-chat-relay";

    /// <summary>The largest frame either end takes (a hello or a token is a few KB).</summary>
    public const int MaxFrameBytes = 32 * 1024;

    /// <summary>Graph's lifecycle events (a notice's <see cref="Notice.LifecycleEvent"/>).</summary>
    public const string ReauthorizationRequired = "reauthorizationRequired", SubscriptionRemoved = "subscriptionRemoved", Missed = "missed";

    /// <summary>
    /// The close description (with <see cref="WebSocketCloseStatus.EndpointUnavailable"/>, "going away") of a socket the
    /// relay ends on purpose, such as one open for its longest: Crew connects again at once, without showing a drop.
    /// </summary>
    public const string ReconnectReason = "reconnect";

    /// <summary>Whether the other end closed <paramref name="ws"/> asking for a new connection (<see cref="ReconnectReason"/>).</summary>
    public static bool AsksToReconnect(WebSocket ws) =>
        ws.CloseStatus == WebSocketCloseStatus.EndpointUnavailable && ws.CloseStatusDescription == ReconnectReason;

    /// <summary>A subscription Crew says is its own: its id and the hash of its clientState (<see cref="Hash"/>).</summary>
    public sealed record Registration(string Id, string ClientStateHash);

    /// <summary>
    /// One of Graph's notifications as the relay hands it on: the subscription it is for, the chat it is about (from
    /// its resource, when it is a change), Graph's change type (created, updated, deleted) or its lifecycle event.
    /// </summary>
    public sealed record Notice(string SubscriptionId, string? ChatId, string? ChangeType, string? LifecycleEvent);

    /// <summary>A frame as read: its type and whichever part it carries.</summary>
    public sealed record Frame(string Type, IReadOnlyList<Registration>? Subscriptions = null, Notice? Notice = null,
        string? Token = null, string? Message = null);

    /// <summary>
    /// The clientState as the relay knows it: SHA-256, base64. The relay compares it with the hash of the clientState
    /// in each of Graph's notifications, so it never needs the secret itself before Graph sends it, and a hash isn't
    /// enough to fake a notification.
    /// </summary>
    public static string Hash(string clientState) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(clientState)));

    /// <summary>Whether <paramref name="clientState"/> is the one <paramref name="hash"/> was made from (constant time).</summary>
    public static bool Matches(string? clientState, string hash)
    {
        if (clientState is null) return false;
        Span<byte> want = stackalloc byte[32];
        if (!Convert.TryFromBase64String(hash, want, out var n) || n != 32) return false;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(clientState)), want);
    }

    public static string Hello(IEnumerable<Registration> subscriptions)
    {
        var list = new JsonArray();
        foreach (var r in subscriptions) list.Add(new JsonObject { ["id"] = r.Id, ["clientStateHash"] = r.ClientStateHash });
        return new JsonObject { ["type"] = "hello", ["subscriptions"] = list }.ToJsonString();
    }

    public static string TokenFrame(string token) => new JsonObject { ["type"] = "token", ["token"] = token }.ToJsonString();
    public static string Ping() => """{"type":"ping"}""";
    public static string Pong() => """{"type":"pong"}""";
    public static string Ready(int subscriptions) => new JsonObject { ["type"] = "ready", ["subscriptions"] = subscriptions }.ToJsonString();
    public static string Error(string message) => new JsonObject { ["type"] = "error", ["message"] = message }.ToJsonString();

    public static string NoticeFrame(Notice n)
    {
        var o = new JsonObject { ["type"] = "notice", ["subscriptionId"] = n.SubscriptionId };
        if (n.ChatId is not null) o["chatId"] = n.ChatId;
        if (n.ChangeType is not null) o["changeType"] = n.ChangeType;
        if (n.LifecycleEvent is not null) o["lifecycleEvent"] = n.LifecycleEvent;
        return o.ToJsonString();
    }

    /// <summary>A frame's JSON as a <see cref="Frame"/>, or null when it isn't one (not JSON, no type, a part missing).</summary>
    public static Frame? Read(string json)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException) { return null; }
        if (node is not JsonObject o || Str(o["type"]) is not { } type) return null;
        switch (type)
        {
            case "hello":
                if (o["subscriptions"] is not JsonArray subs) return null;
                var list = new List<Registration>();
                foreach (var s in subs)
                {
                    if (s is not JsonObject r || Str(r["id"]) is not { } id || Str(r["clientStateHash"]) is not { } hash) return null;
                    list.Add(new Registration(id, hash));
                }
                return new Frame(type, Subscriptions: list);
            case "notice":
                if (Str(o["subscriptionId"]) is not { } sub) return null;
                return new Frame(type, Notice: new Notice(sub, Str(o["chatId"]), Str(o["changeType"]), Str(o["lifecycleEvent"])));
            case "token":
                return Str(o["token"]) is { } token ? new Frame(type, Token: token) : null;
            case "error":
                return new Frame(type, Message: Str(o["message"]) ?? "");
            default:
                return new Frame(type);
        }
    }

    /// <summary>
    /// The chat a Graph chatMessage resource is about: "chats('19:…@thread.v2')/messages('…')" (Graph's form for
    /// getAllMessages) or "chats/19:…/messages/…"; null for anything else.
    /// </summary>
    public static string? ChatOf(string? resource)
    {
        if (string.IsNullOrEmpty(resource)) return null;
        const string quoted = "chats('";
        var at = resource.IndexOf(quoted, StringComparison.OrdinalIgnoreCase);
        if (at >= 0)
        {
            var start = at + quoted.Length;
            var end = resource.IndexOf("')", start, StringComparison.Ordinal);
            return end > start ? Uri.UnescapeDataString(resource[start..end]).Replace("''", "'") : null;
        }
        const string path = "chats/";
        at = resource.IndexOf(path, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var from = at + path.Length;
        var slash = resource.IndexOf('/', from);
        var id = slash < 0 ? resource[from..] : resource[from..slash];
        return id.Length > 0 && !id.StartsWith("getAllMessages", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(id) : null;
    }

    /// <summary>
    /// The next text frame from the other end, or null when it closed the socket (the close is answered). A frame
    /// over <see cref="MaxFrameBytes"/> throws <see cref="InvalidDataException"/>; binary frames are skipped.
    /// </summary>
    public static async Task<string?> ReceiveAsync(WebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var message = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close)
            {
                if (ws.State == WebSocketState.CloseReceived)
                    try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct); }
                    catch (WebSocketException) { }
                return null;
            }
            message.Write(buffer, 0, r.Count);
            if (message.Length > MaxFrameBytes) throw new InvalidDataException("A chat relay frame over the size limit.");
            if (!r.EndOfMessage) continue;
            if (r.MessageType != WebSocketMessageType.Text)
            {
                message.SetLength(0);
                continue;
            }
            return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
        }
    }

    /// <summary>Sends one text frame.</summary>
    public static Task SendAsync(WebSocket ws, string text, CancellationToken ct) =>
        ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Text, true, ct);

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
}
