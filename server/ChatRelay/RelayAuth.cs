using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Crew.ChatRelay;

/// <summary>Who a socket is: the user's Entra object id (Graph's user id), their tenant, and when the token runs out.</summary>
public sealed record RelayUser(string UserId, string TenantId, DateTimeOffset Expires);

/// <summary>A sign-in check: the user, or why not (<see cref="Unavailable"/>: Microsoft's keys couldn't be read, try later).</summary>
public sealed record AuthResult(RelayUser? User, string? Why = null, bool Unavailable = false);

public interface IRelayAuth
{
    /// <summary>Checks a bearer token (the Authorization header's, or a socket's fresh one).</summary>
    Task<AuthResult> CheckAsync(string? token, CancellationToken ct);
}

/// <summary>
/// Checks the Microsoft Entra access token Crew connects with, against Microsoft's published signing keys (OpenID
/// metadata of the tenant, read and refreshed by the IdentityModel configuration manager): signed by Microsoft,
/// issued by the company's tenant (v1 or v2 token), for Crew's app registration (its client id or Application ID URI),
/// asked for by Crew itself (azp, or appid in a v1 token), not expired, with the relay's scope, and with the user's
/// object id. The relay never holds the user's Graph token: this token is good only for the relay.
/// <para>
/// The keys come through the validation's own configuration manager: a token signed with a key the relay hasn't seen
/// (Microsoft rolled its keys) has the keys read again (at most once per <see cref="BaseConfigurationManager.RefreshInterval"/>,
/// so forged key ids can't make the relay hammer Microsoft), and the last keys that worked stay in use while Microsoft
/// can't be reached.
/// </para>
/// </summary>
public sealed class EntraAuth(RelayOptions options, BaseConfigurationManager keys) : IRelayAuth
{
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };
    private readonly IReadOnlySet<string> _clients = options.ClientIds;

    /// <summary>The tenant's OpenID metadata (its jwks_uri lists the signing keys; v1 and v2 tokens use the same keys).</summary>
    public static string MetadataUrl(string tenantId) => $"https://login.microsoftonline.com/{tenantId}/v2.0/.well-known/openid-configuration";

    /// <summary>Microsoft's keys for the tenant: read again every 12 hours, and on an unknown key id at most every 5 minutes.</summary>
    public static ConfigurationManager<OpenIdConnectConfiguration> Keys(string tenantId, IDocumentRetriever? documents = null) =>
        new(MetadataUrl(tenantId), new OpenIdConnectConfigurationRetriever(), documents ?? new HttpDocumentRetriever { RequireHttps = true })
        {
            AutomaticRefreshInterval = TimeSpan.FromHours(12),
            RefreshInterval = TimeSpan.FromMinutes(5),
        };

    public async Task<AuthResult> CheckAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return new(null, "no token");
        // Read first so "Microsoft can't be reached" is told apart from a refused token (then it comes from the cache).
        try { await keys.GetBaseConfigurationAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(null, "Microsoft's signing keys couldn't be read: " + ex.GetType().Name, Unavailable: true);
        }
        var tenant = options.TenantId;
        var check = new TokenValidationParameters
        {
            ValidIssuers = [$"https://login.microsoftonline.com/{tenant}/v2.0", $"https://sts.windows.net/{tenant}/"],
            ValidAudiences = [options.Audience1, options.Audience2],
            ConfigurationManager = keys,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = TimeSpan.FromMinutes(2),
        };
        var result = await _handler.ValidateTokenAsync(token, check);
        if (!result.IsValid) return new(null, "token refused: " + (result.Exception?.GetType().Name ?? "invalid"));
        string? Claim(string name) => result.Claims.TryGetValue(name, out var v) ? v?.ToString() : null;
        var scopes = (Claim("scp") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!scopes.Contains(options.Scope, StringComparer.Ordinal)) return new(null, "token without the relay's scope");
        if (!string.Equals(Claim("tid"), tenant, StringComparison.OrdinalIgnoreCase)) return new(null, "token from another tenant");
        // The app that asked for the token: Crew (or one allowed beside it), not any app of the tenant with the scope.
        if ((Claim("azp") ?? Claim("appid")) is not { } app || !_clients.Contains(app)) return new(null, "token for another app");
        if (Claim("oid") is not { Length: > 0 } oid) return new(null, "token without a user");
        return new(new RelayUser(oid, tenant, new DateTimeOffset(result.SecurityToken.ValidTo, TimeSpan.Zero)));
    }
}
