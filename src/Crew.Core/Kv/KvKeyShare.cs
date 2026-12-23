using System.Text.Json;
using Crew.Core.Jira;

namespace Crew.Core.Kv;

/// <summary>What a share or a read found.</summary>
public enum KvShareOutcome
{
    /// <summary>Shared, or read: <see cref="KvShareResult.Key"/> holds the key read.</summary>
    Ok,
    /// <summary>No project of yours holds a key (or your login may no longer read it).</summary>
    None,
    /// <summary>The project can be read without signing in: a key there would be public, so it wasn't shared.</summary>
    Public,
    /// <summary>Jira refused the write: setting a project's properties needs its Administer permission.</summary>
    NotAdmin,
    /// <summary>Not a key the store makes (okv_…).</summary>
    BadKey,
    /// <summary>Jira didn't answer as expected (down, a login problem): nothing was changed.</summary>
    Failed,
}

/// <param name="Url">The store's address shared with the key; null when the share didn't name one.</param>
public sealed record KvShareResult(KvShareOutcome Outcome, string? Project = null, string? Key = null, string? Detail = null, string? Url = null);

/// <summary>
/// The store's key handed to the team through Jira, so nobody types it: one person shares it once as a hidden property
/// of a Jira project (<see cref="Property"/>), and each teammate's Crew reads it with their own Jira login and keeps it
/// in the secret store. Who can read it is who can browse the project: the team, never the public, since a project
/// that can be read without signing in is refused (<see cref="ShareAsync"/>). Losing access to the project takes the
/// key off that PC at the next read (<see cref="ReadAsync"/> answers None); a new key on the server and a new share
/// shuts out anyone who copied the old one.
/// </summary>
public static class KvKeyShare
{
    public const string Property = "crew.kv";
    /// <summary>The start of every key the store makes.</summary>
    public const string KeyPrefix = "okv_";

    /// <summary>
    /// The key and address Crew uses: what was typed in Settings first, then what the team shares through Jira
    /// (<paramref name="sharedJson"/>, as <see cref="Remember"/> keeps it), then <paramref name="builtInUrl"/>.
    /// </summary>
    public static (string? Key, string Url) InUse(string? typedKey, string? typedUrl, string? sharedJson, string builtInUrl)
    {
        var shared = Remembered(sharedJson);
        var key = !string.IsNullOrWhiteSpace(typedKey) ? typedKey.Trim() : shared?.Key;
        var url = !string.IsNullOrWhiteSpace(typedUrl) ? typedUrl.Trim().TrimEnd('/') : shared?.Url ?? builtInUrl;
        return (key, url);
    }

    /// <summary>A share read from Jira, as the secret store keeps it.</summary>
    public static string Remember(string key, string? url) => JsonSerializer.Serialize(new { key, url });

    public static (string Key, string? Url)? Remembered(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : KeyOf($"{{\"value\":{json}}}");

    public static string PropertyPath(string project) =>
        $"/rest/api/3/project/{Uri.EscapeDataString(project)}/properties/{Property}";

    /// <summary>The store's key format: okv_ and 32 bytes in base64url without padding (43 characters), as the server's
    /// <c>key create</c> makes them and <c>key import</c> takes them.</summary>
    public static bool LooksLikeKey(string? key) =>
        key is { Length: 47 } k && k.StartsWith(KeyPrefix, StringComparison.Ordinal) && k[4..].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
        && "AEIMQUYcgkosw048".Contains(k[^1]); // 32 bytes leave the last character's low 2 bits unused

    /// <summary>A new key in the store's format, for the store's admin to register (<see cref="AdminCommand"/>).</summary>
    public static string NewKey() =>
        KeyPrefix + Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>What the store's admin runs on its server to register a key made here; it then reads the key from the
    /// keyboard (so it never shows in the process list).</summary>
    public const string AdminCommand = "sudo ocikv-key import crew-team crew:rw";

    /// <summary>
    /// The key from the first of <paramref name="projects"/> that holds one. None only when Jira answered every project
    /// (404: no key, or no access); Failed when any answer was something else, so a Jira outage never drops a key.
    /// </summary>
    public static async Task<KvShareResult> ReadAsync(IJiraClient jira, IEnumerable<string> projects, CancellationToken ct)
    {
        string? failed = null;
        foreach (var project in projects.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            int status;
            string body;
            try { (status, body) = await jira.RawAsync("GET", PropertyPath(project), null, ct); }
            catch (Exception ex) when (ex is HttpRequestException or JiraException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                failed = ex.Message;
                continue;
            }
            if (status == 404) continue;
            if (status != 200) { failed = $"{project}: Jira answered {status}"; continue; }
            if (KeyOf(body) is { } held) return new(KvShareOutcome.Ok, project, held.Key, Url: held.Url);
            failed = $"{project}: the property holds no key";
        }
        return failed is null ? new(KvShareOutcome.None) : new(KvShareOutcome.Failed, Detail: failed);
    }

    /// <summary>
    /// Puts <paramref name="key"/> on <paramref name="project"/>, after checking with <paramref name="anonymous"/> (a
    /// client that sends no login) that the project can't be read without one; and afterwards that the property itself
    /// can't, taking it off again if it can.
    /// </summary>
    /// <param name="url">The store's address, shared with the key; null or empty shares none (each Crew uses its own).</param>
    public static async Task<KvShareResult> ShareAsync(IJiraClient jira, HttpClient anonymous, string jiraBaseUrl, string project, string key, string? url, CancellationToken ct)
    {
        key = key.Trim();
        url = string.IsNullOrWhiteSpace(url) ? null : url.Trim().TrimEnd('/');
        if (!LooksLikeKey(key)) return new(KvShareOutcome.BadKey, project);
        if (url is not null && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps))
            return new(KvShareOutcome.Failed, project, Detail: "the store's address must start with https://");
        var site = jiraBaseUrl.Trim().TrimEnd('/');
        switch (await ReadableWithoutLoginAsync(anonymous, site + $"/rest/api/3/project/{Uri.EscapeDataString(project)}", ct))
        {
            case true: return new(KvShareOutcome.Public, project);
            case null: return new(KvShareOutcome.Failed, project, Detail: "couldn't check whether the project is public");
        }

        var value = url is null ? JsonSerializer.Serialize(new { key }) : JsonSerializer.Serialize(new { key, url });
        var (status, body) = await jira.RawAsync("PUT", PropertyPath(project), value, ct);
        if (status is 401 or 403) return new(KvShareOutcome.NotAdmin, project, Detail: body);
        if (status is not (200 or 201)) return new(KvShareOutcome.Failed, project, Detail: $"Jira answered {status}");

        if (await ReadableWithoutLoginAsync(anonymous, site + PropertyPath(project), ct) is not false) // unsure is never safe
        {
            await jira.RawAsync("DELETE", PropertyPath(project), null, ct);
            return new(KvShareOutcome.Public, project);
        }
        return new(KvShareOutcome.Ok, project, key, Url: url);
    }

    /// <summary>Jira gives <paramref name="url"/> to a request with no login; null when it couldn't be asked.</summary>
    private static async Task<bool?> ReadableWithoutLoginAsync(HttpClient anonymous, string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.ParseAdd("application/json");
            using var res = await anonymous.SendAsync(req, ct);
            return res.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return null; }
    }

    /// <summary>The key (and address) in a property read ({"key":"crew.kv","value":{"key":"okv_…","url":"https://…"}}),
    /// if it holds a key. An address that isn't https is left out.</summary>
    internal static (string Key, string? Url)? KeyOf(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("value", out var v) || v.ValueKind != JsonValueKind.Object
                || !v.TryGetProperty("key", out var k) || k.ValueKind != JsonValueKind.String || !LooksLikeKey(k.GetString()))
                return null;
            var url = v.TryGetProperty("url", out var a) && a.ValueKind == JsonValueKind.String
                && Uri.TryCreate(a.GetString(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? a.GetString() : null;
            return (k.GetString()!, url);
        }
        catch (JsonException) { return null; }
    }
}
