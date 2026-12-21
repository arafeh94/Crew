using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Teams;

namespace Crew.ChatRelay;

/// <summary>
/// One of Graph's notifications as it is posted (https://learn.microsoft.com/graph/change-notifications-delivery-webhooks):
/// a change (changeType and resource) or a lifecycle event, for a subscription, with the subscription's clientState.
/// Without resource data there is no message text in it, only ids.
/// </summary>
public sealed record GraphNotice(string SubscriptionId, string? ClientState, string? TenantId, string? ChangeType, string? Resource, string? LifecycleEvent)
{
    /// <summary>What Crew is sent: the ids, never the clientState.</summary>
    public ChatRelayWire.Notice ForCrew() => new(SubscriptionId, LifecycleEvent is null ? ChatRelayWire.ChatOf(Resource) : null, ChangeType, LifecycleEvent);
}

public static class GraphNotices
{
    /// <summary>The longest validation token taken (Graph's are far shorter).</summary>
    public const int MaxValidationToken = 8192;

    /// <summary>
    /// Graph's post body: {"value":[ … ]}. Null when it isn't that (not JSON, no value array); items without a
    /// subscription id are left out.
    /// </summary>
    public static IReadOnlyList<GraphNotice>? Parse(string body)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(body); }
        catch (JsonException) { return null; }
        if (root is not JsonObject { } o || o["value"] is not JsonArray items) return null;
        var list = new List<GraphNotice>();
        foreach (var n in items)
        {
            if (n is not JsonObject || Str(n["subscriptionId"]) is not { } sub) continue;
            list.Add(new GraphNotice(sub, Str(n["clientState"]), Str(n["tenantId"]), Str(n["changeType"]),
                Str(n["resource"]) ?? (n["resourceData"] is JsonObject data ? Str(data["@odata.id"]) : null), Str(n["lifecycleEvent"])));
        }
        return list;
    }

    /// <summary>
    /// Graph's validation request (a post with ?validationToken=…, when a subscription is made): the token to send
    /// back as it is, as text/plain, or null when the request isn't one. ASP.NET Core has already URL-decoded it, as
    /// Graph wants.
    /// </summary>
    public static string? ValidationToken(IEnumerable<string?> values)
    {
        var all = values.ToList();
        return all.Count == 1 && all[0] is { Length: > 0 and <= MaxValidationToken } token ? token : null;
    }

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
}
