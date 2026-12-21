using System.Net;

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

    /// <summary>
    /// Other apps (client ids, comma separated) whose tokens for the relay are taken besides Crew's own. Empty: only a
    /// token Crew itself asked for (its azp, or appid in a v1 token, is <see cref="ClientId"/>).
    /// </summary>
    public string AllowedClientIds { get; set; } = "";

    /// <summary>Open sockets one person may have (one per Crew window; a second PC is a second socket).</summary>
    public int MaxSocketsPerUser { get; set; } = 5;

    /// <summary>Open sockets in all.</summary>
    public int MaxSockets { get; set; } = 2000;

    /// <summary>Subscriptions one person may register (one per PC; old ones end within three days).</summary>
    public int MaxSubscriptionsPerUser { get; set; } = 10;

    /// <summary>The largest post Graph may send (notices without resource data are a few hundred bytes each).</summary>
    public int MaxBodyBytes { get; set; } = 256 * 1024;

    /// <summary>Notices taken from one post; the rest are left (Graph's batches are far smaller).</summary>
    public int MaxNoticesPerPost { get; set; } = 100;

    /// <summary>Posts to /graph/* one client address may make in a minute (Graph posts from a few addresses).</summary>
    public int GraphPostsPerMinute { get; set; } = 1200;

    /// <summary>Socket connects (WebSocket upgrades) one client address may try in a minute (an office behind one NAT counts once).</summary>
    public int ConnectsPerMinute { get; set; } = 120;

    /// <summary>
    /// Socket connects refused for their sign-in, from all addresses together, the relay takes in a minute; past it every
    /// connect gets 429 until the minute ends, before its token is read (a flood from many addresses, such as the /64s
    /// of a routed IPv6 /48, makes no per-address entry, token check or log line each). Signed-in connects don't count,
    /// so a restart that brings every Crew back at once doesn't touch it. At least <see cref="ConnectsPerMinute"/>: one
    /// address alone can't spend it.
    /// </summary>
    public int RefusedConnectsPerMinute { get; set; } = 1200;

    /// <summary>
    /// The proxies (comma separated addresses) whose X-Forwarded-For names the client: Caddy or cloudflared on the same
    /// machine. Anyone else's X-Forwarded-For is ignored, so a client can't pick its own address for the limits.
    /// </summary>
    public string TrustedProxies { get; set; } = "127.0.0.1,::1";

    /// <summary>Open HTTP connections Kestrel takes at once (a socket stops counting once it is upgraded).</summary>
    public int MaxConnections { get; set; } = 1000;

    /// <summary>Notices waiting for one socket before the oldest are let go (a socket that stopped reading).</summary>
    public int MaxQueuedPerSocket { get; set; } = 256;

    /// <summary>A socket that says nothing this long is closed (Crew pings every 30 s).</summary>
    public int IdleSeconds { get; set; } = 120;

    /// <summary>
    /// The longest a socket stays open, whatever its sign-in says: then it is closed with "reconnect" and Crew connects
    /// again at once. Each socket ends at a random point of the last tenth, so Crews connected together don't all come back
    /// together.
    /// </summary>
    public int MaxSocketMinutes { get; set; } = 8 * 60;

    /// <summary>Hellos one socket may send in a minute (Crew sends one when it connects and one when its subscription changes).</summary>
    public int HellosPerMinute { get; set; } = 10;

    /// <summary>Whether /health also says how many sockets, people and subscriptions the relay has (off: only that it runs).</summary>
    public bool HealthDetails { get; set; }

    public string Audience1 => ClientId;
    public string Audience2 => AppIdUri.Length > 0 ? AppIdUri : $"api://{ClientId}";

    /// <summary>The apps whose tokens are taken: Crew's registration and <see cref="AllowedClientIds"/>.</summary>
    public IReadOnlySet<string> ClientIds =>
        new HashSet<string>(Split(AllowedClientIds).Append(ClientId), StringComparer.OrdinalIgnoreCase);

    /// <summary>The addresses of <see cref="TrustedProxies"/> (null when one isn't an IP address).</summary>
    public IReadOnlyList<IPAddress>? Proxies()
    {
        var list = new List<IPAddress>();
        foreach (var p in Split(TrustedProxies))
        {
            if (!IPAddress.TryParse(p, out var ip)) return null;
            list.Add(ip);
        }
        return list;
    }

    /// <summary>What's wrong with the settings, or null when the relay can start.</summary>
    public string? Problem() =>
        !Guid.TryParse(TenantId, out _) ? "Set ChatRelay__TenantId to the company's Microsoft Entra tenant id (a GUID)."
        : !Guid.TryParse(ClientId, out _) ? "Set ChatRelay__ClientId to Crew's app registration id (a GUID)."
        : Scope.Length == 0 ? "ChatRelay__Scope can't be empty."
        : Split(AllowedClientIds).Any(id => !Guid.TryParse(id, out _)) ? "ChatRelay__AllowedClientIds takes application ids (GUIDs), comma separated."
        : Proxies() is null ? "ChatRelay__TrustedProxies takes IP addresses, comma separated."
        : MaxSocketsPerUser < 1 || MaxSockets < 1 || MaxSubscriptionsPerUser < 1 || MaxBodyBytes < 4096 || MaxNoticesPerPost < 1
          || GraphPostsPerMinute < 1 || ConnectsPerMinute < 1 || MaxConnections < 10 || MaxQueuedPerSocket < 1 || IdleSeconds < 45
          || MaxSocketMinutes < 5 || HellosPerMinute < 1
            ? "A ChatRelay limit is too small."
        : RefusedConnectsPerMinute < ConnectsPerMinute
            ? "ChatRelay__RefusedConnectsPerMinute can't be below ChatRelay__ConnectsPerMinute: one address alone could then shut every new connect out."
        : null;

    private static IEnumerable<string> Split(string list) =>
        list.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
