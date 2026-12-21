namespace Crew.ChatRelay;

/// <summary>
/// The relay's settings (section "ChatRelay"; as environment variables ChatRelay__TenantId and so on). TenantId and
/// ClientId are required: the relay takes sign-ins only from that Microsoft Entra tenant, for Crew's app registration.
/// </summary>
public sealed class RelayOptions
{
    /// <summary>The company's Microsoft Entra tenant id (a GUID). Graph notices from another tenant are dropped too.</summary>
    public string TenantId { get; set; } = "";

    /// <summary>Crew's app registration (its application/client id): the audience of the tokens Crew connects with.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>The registration's Application ID URI, when it isn't the default api://&lt;ClientId&gt;.</summary>
    public string AppIdUri { get; set; } = "";

    /// <summary>The scope Crew's token must carry (exposed on the app registration under Expose an API).</summary>
    public string Scope { get; set; } = "ChatRelay.Listen";

    /// <summary>Open sockets one person may have (one per Crew window; a second PC is a second socket).</summary>
    public int MaxSocketsPerUser { get; set; } = 5;

    /// <summary>Open sockets in all.</summary>
    public int MaxSockets { get; set; } = 2000;

    /// <summary>Subscriptions one person may register (one per PC; old ones end within three days).</summary>
    public int MaxSubscriptionsPerUser { get; set; } = 10;

    /// <summary>The largest post Graph may send (notices without resource data are a few hundred bytes each).</summary>
    public int MaxBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>Notices waiting for one socket before the oldest are let go (a socket that stopped reading).</summary>
    public int MaxQueuedPerSocket { get; set; } = 256;

    /// <summary>A socket that says nothing this long is closed (Crew pings every 30 s).</summary>
    public int IdleSeconds { get; set; } = 120;

    public string Audience1 => ClientId;
    public string Audience2 => AppIdUri.Length > 0 ? AppIdUri : $"api://{ClientId}";

    /// <summary>What's wrong with the settings, or null when the relay can start.</summary>
    public string? Problem() =>
        !Guid.TryParse(TenantId, out _) ? "Set ChatRelay__TenantId to the company's Microsoft Entra tenant id (a GUID)."
        : !Guid.TryParse(ClientId, out _) ? "Set ChatRelay__ClientId to Crew's app registration id (a GUID)."
        : Scope.Length == 0 ? "ChatRelay__Scope can't be empty."
        : MaxSocketsPerUser < 1 || MaxSockets < 1 || MaxSubscriptionsPerUser < 1 || MaxBodyBytes < 4096 || MaxQueuedPerSocket < 1 || IdleSeconds < 45
            ? "A ChatRelay limit is too small."
        : null;
}
