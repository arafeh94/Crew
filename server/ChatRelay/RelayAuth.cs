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
/// not expired, with the relay's scope, and with the user's object id. The relay never holds the user's Graph token:
/// this token is good only for the relay.
/// </summary>
public sealed class EntraAuth(RelayOptions options, IConfigurationManager<OpenIdConnectConfiguration> keys) : IRelayAuth
{
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    /// <summary>The tenant's OpenID metadata (its jwks_uri lists the signing keys; v1 and v2 tokens use the same keys).</summary>
    public static string MetadataUrl(string tenantId) => $"https://login.microsoftonline.com/{tenantId}/v2.0/.well-known/openid-configuration";

    public static IConfigurationManager<OpenIdConnectConfiguration> Keys(string tenantId) =>
        new ConfigurationManager<OpenIdConnectConfiguration>(MetadataUrl(tenantId), new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever { RequireHttps = true });

    public async Task<AuthResult> CheckAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return new(null, "no token");
        OpenIdConnectConfiguration config;
        try { config = await keys.GetConfigurationAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(null, "Microsoft's signing keys couldn't be read: " + ex.GetType().Name, Unavailable: true);
        }
        var tenant = options.TenantId;
        var check = new TokenValidationParameters
        {
            ValidIssuers = [$"https://login.microsoftonline.com/{tenant}/v2.0", $"https://sts.windows.net/{tenant}/"],
            ValidAudiences = [options.Audience1, options.Audience2],
            IssuerSigningKeys = config.SigningKeys,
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
        if (Claim("oid") is not { Length: > 0 } oid) return new(null, "token without a user");
        return new(new RelayUser(oid, tenant, new DateTimeOffset(result.SecurityToken.ValidTo, TimeSpan.Zero)));
    }
}
