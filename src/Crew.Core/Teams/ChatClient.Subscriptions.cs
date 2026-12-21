using System.Text.Json.Nodes;

namespace Crew.Core.Teams;

/// <summary>A Graph change-notification subscription as Graph made it: its id, what it watches, when it ends.</summary>
public sealed record GraphSubscription(string Id, string Resource, DateTimeOffset Expires);

/// <summary>
/// Graph's change notifications for the user's chat messages, delivered to the Crew chat relay
/// (https://learn.microsoft.com/graph/teams-changenotifications-chatmessage): a subscription to every message of every
/// chat the user is in, without the messages themselves (no resource data, so no encryption certificate), made,
/// renewed, reauthorized and deleted as the user (delegated Chat.Read or Chat.ReadWrite, the chat token).
/// </summary>
public partial class ChatClient
{
    /// <summary>The resource for all of a user's chat messages (Graph wants the user's id here, not /me).</summary>
    public static string AllMessages(string userId) => $"/users/{userId}/chats/getAllMessages";

    /// <summary>
    /// The body that makes the subscription: created, updated and deleted messages of all the user's chats, sent to
    /// <paramref name="notifyUrl"/>, Graph's lifecycle events to <paramref name="lifecycleUrl"/>, each carrying
    /// <paramref name="clientState"/> so the relay can tell Graph's notices from anyone else's posts.
    /// </summary>
    public static JsonObject SubscriptionBody(string userId, string notifyUrl, string lifecycleUrl, string clientState, DateTimeOffset expires) => new()
    {
        ["changeType"] = "created,updated,deleted",
        ["notificationUrl"] = notifyUrl,
        ["lifecycleNotificationUrl"] = lifecycleUrl,
        ["resource"] = AllMessages(userId),
        ["includeResourceData"] = false,
        ["expirationDateTime"] = Utc(expires),
        ["clientState"] = clientState,
    };

    /// <summary>
    /// Makes the subscription. Graph checks both addresses first (the relay answers its validation request), so this
    /// fails when the relay can't be reached from the internet. https://learn.microsoft.com/graph/api/subscription-post-subscriptions
    /// </summary>
    public async Task<ChatResult<GraphSubscription>> SubscribeAsync(string notifyUrl, string lifecycleUrl, string clientState, DateTimeOffset expires, CancellationToken ct)
    {
        var (json, problem) = await CallAsync(HttpMethod.Post, $"{Graph}/subscriptions", SubscriptionBody(myUserId, notifyUrl, lifecycleUrl, clientState, expires), ct);
        if (problem is not null) return problem.Result.As<GraphSubscription>();
        if (Str(json?["id"]) is not { } id) return new(null, ChatProblem.Failed, "Teams made no subscription id.");
        return ChatResult<GraphSubscription>.Of(new GraphSubscription(id, Str(json?["resource"]) ?? AllMessages(myUserId), Time(json?["expirationDateTime"]) ?? expires));
    }

    /// <summary>
    /// Moves the subscription's end to <paramref name="expires"/>. This also answers Graph's reauthorizationRequired
    /// (Graph asks not to send a reauthorize and an update for the same subscription within 10 minutes, so Crew only
    /// ever updates). https://learn.microsoft.com/graph/api/subscription-update
    /// </summary>
    public async Task<ChatResult<DateTimeOffset>> RenewSubscriptionAsync(string id, DateTimeOffset expires, CancellationToken ct)
    {
        var (json, problem) = await CallAsync(HttpMethod.Patch, $"{Graph}/subscriptions/{Esc(id)}", new JsonObject { ["expirationDateTime"] = Utc(expires) }, ct);
        if (problem is not null) return problem.Result.As<DateTimeOffset>();
        return ChatResult<DateTimeOffset>.Of(Time(json?["expirationDateTime"]) ?? expires);
    }

    /// <summary>
    /// The subscriptions Crew's app has for the user (on any PC): to find the one that is in the way when Graph refuses
    /// a second subscription to the same messages (409). https://learn.microsoft.com/graph/api/subscription-list
    /// </summary>
    public async Task<ChatResult<IReadOnlyList<GraphSubscription>>> SubscriptionsAsync(CancellationToken ct)
    {
        var (json, problem) = await CallAsync(HttpMethod.Get, $"{Graph}/subscriptions", null, ct);
        if (problem is not null) return problem.Result.As<IReadOnlyList<GraphSubscription>>();
        var list = (json?["value"]?.AsArray() ?? [])
            .Select(s => Str(s?["id"]) is { } id ? new GraphSubscription(id, Str(s?["resource"]) ?? "", Time(s?["expirationDateTime"]) ?? DateTimeOffset.MinValue) : null)
            .OfType<GraphSubscription>()
            .ToList();
        return ChatResult<IReadOnlyList<GraphSubscription>>.Of(list);
    }

    /// <summary>Ends the subscription. https://learn.microsoft.com/graph/api/subscription-delete</summary>
    public async Task<ChatResult<bool>> DeleteSubscriptionAsync(string id, CancellationToken ct)
    {
        var (_, problem) = await CallAsync(HttpMethod.Delete, $"{Graph}/subscriptions/{Esc(id)}", null, ct);
        return problem?.Result ?? ChatResult<bool>.Of(true);
    }
}
