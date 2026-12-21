using System.Text;
using System.Text.Json;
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

/// <summary>A post's notices, and whether it had more items than were taken (<see cref="Capped"/>: the rest were left).</summary>
public sealed record GraphPost(IReadOnlyList<GraphNotice> Notices, bool Capped);

public static class GraphNotices
{
    /// <summary>The longest validation token taken (Graph's are far shorter).</summary>
    public const int MaxValidationToken = 8192;

    /// <summary>
    /// Graph's post body: {"value":[ … ]}, read as it streams by (no document built): at most <paramref name="max"/>
    /// items are looked at, the rest are left unread. Null when it isn't that (not JSON, no value array); items without a
    /// subscription id are left out (they count towards <paramref name="max"/>).
    /// </summary>
    public static GraphPost? Parse(ReadOnlySpan<byte> body, int max = 100)
    {
        if (body.StartsWith(Encoding.UTF8.Preamble)) body = body[Encoding.UTF8.Preamble.Length..];
        var reader = new Utf8JsonReader(body, new JsonReaderOptions { MaxDepth = 16 });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isValue = reader.ValueTextEquals("value"u8);
                reader.Read();
                if (!isValue)
                {
                    reader.Skip();
                    continue;
                }
                if (reader.TokenType != JsonTokenType.StartArray) return null;
                var list = new List<GraphNotice>();
                var items = 0;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    if (items++ == max) return new GraphPost(list, Capped: true);
                    if (reader.TokenType != JsonTokenType.StartObject)
                    {
                        reader.Skip();
                        continue;
                    }
                    if (Item(ref reader) is { } n) list.Add(n);
                }
                return new GraphPost(list, Capped: false);
            }
            return null;
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; } // a string that isn't valid UTF-8
    }

    /// <summary><see cref="Parse(ReadOnlySpan{byte}, int)"/> of a body as text.</summary>
    public static GraphPost? Parse(string body, int max = 100) => Parse(Encoding.UTF8.GetBytes(body), max);

    /// <summary>One item (the reader on its {): the notice, or null without a subscription id. Leaves the reader on its }.</summary>
    private static GraphNotice? Item(ref Utf8JsonReader reader)
    {
        string? sub = null, state = null, tenant = null, change = null, resource = null, lifecycle = null, dataId = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("subscriptionId"u8)) sub = Str(ref reader);
            else if (reader.ValueTextEquals("clientState"u8)) state = Str(ref reader);
            else if (reader.ValueTextEquals("tenantId"u8)) tenant = Str(ref reader);
            else if (reader.ValueTextEquals("changeType"u8)) change = Str(ref reader);
            else if (reader.ValueTextEquals("resource"u8)) resource = Str(ref reader);
            else if (reader.ValueTextEquals("lifecycleEvent"u8)) lifecycle = Str(ref reader);
            else if (reader.ValueTextEquals("resourceData"u8))
            {
                reader.Read();
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    reader.Skip();
                    continue;
                }
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.ValueTextEquals("@odata.id"u8)) dataId = Str(ref reader);
                    else
                    {
                        reader.Read();
                        reader.Skip();
                    }
                }
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }
        return sub is null ? null : new GraphNotice(sub, state, tenant, change, resource ?? dataId, lifecycle);
    }

    /// <summary>The value after a property name: its text when it is a non-empty string, else null (and skipped).</summary>
    private static string? Str(ref Utf8JsonReader reader)
    {
        reader.Read();
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return null;
        }
        return reader.GetString() is { Length: > 0 } s ? s : null;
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
}
