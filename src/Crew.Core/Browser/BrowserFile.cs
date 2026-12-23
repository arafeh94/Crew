using System.Text.Encodings.Web;
using System.Text.Json;

namespace Crew.Core.Browser;

/// <summary>
/// Links to an app running on this PC (localhost, 127.x, [::1], a ▶ of plain pages at name.test): Crew opens them in
/// its own browser, beside the code and reachable by Ask Claude, never in the system browser.
/// </summary>
public static class LocalLinks
{
    public static bool IsLocal(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
        && (u.IsLoopback || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || u.Host.EndsWith(".test", StringComparison.OrdinalIgnoreCase) || u.Host == "0.0.0.0");

    /// <summary>Whether two addresses are the same app (scheme, host and port; localhost and 127.0.0.1 count as one).</summary>
    public static bool SameApp(string? a, string? b)
    {
        static string? Key(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
            ? $"{u.Scheme}://{(u.IsLoopback || u.Host is "localhost" or "0.0.0.0" ? "localhost" : u.Host.ToLowerInvariant())}:{u.Port}" : null;
        return Key(a) is { } ka && ka == Key(b);
    }
}

/// <summary>A cookie a .browser file sets before its page opens. Domain null: the page's own host.</summary>
public sealed record BrowserFileCookie(string Name, string Value, string? Domain, string Path, bool HttpOnly, bool Secure, double? Expires);

/// <summary>
/// A .browser file: a link that opens in Crew's browser, with what the page needs to open as someone would see it
/// (headers on its requests, cookies, local and session storage). JSON, comments and trailing commas allowed, so
/// anyone can write one by hand and keep it in the repository:
/// <code>
/// {
///   "url": "http://localhost:5173/admin",
///   "title": "Admin",
///   "headers": { "X-Tenant": "acme", "Authorization": "Bearer …" },
///   "headerOrigins": ["http://localhost:8000"],
///   "cookies": [ { "name": "session", "value": "…", "httpOnly": true } ],
///   "localStorage": { "theme": "dark" },
///   "sessionStorage": {}
/// }
/// </code>
/// Headers go only to the page's own origin and the origins named in headerOrigins (an API beside the front end),
/// never to the other sites a page loads from.
/// </summary>
public sealed record BrowserFile(
    string Url, string? Title,
    IReadOnlyDictionary<string, string> Headers, IReadOnlyList<string> HeaderOrigins,
    IReadOnlyList<BrowserFileCookie> Cookies,
    IReadOnlyDictionary<string, string> LocalStorage, IReadOnlyDictionary<string, string> SessionStorage)
{
    public const string Extension = ".browser";

    /// <summary>Whether a path is a .browser file.</summary>
    public static bool Is(string? path) => path is not null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The page's origin ("http://localhost:5173"): where its headers and storage go.</summary>
    public string Origin => OriginOf(Url) ?? "";

    /// <summary>Every origin the headers go to: the page's, then headerOrigins.</summary>
    public IReadOnlyList<string> HeaderTargets => new[] { Origin }.Concat(HeaderOrigins).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Whether a request to <paramref name="url"/> gets the file's headers (its origin is one of <see cref="HeaderTargets"/>).</summary>
    public bool SendsHeadersTo(string url) =>
        Headers.Count > 0 && OriginOf(url) is { } o && HeaderTargets.Contains(o, StringComparer.OrdinalIgnoreCase);

    /// <summary>"scheme://host[:port]" of an http(s) address, null for anything else.</summary>
    public static string? OriginOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.GetLeftPart(UriPartial.Authority).ToLowerInvariant() : null;

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>A .browser file's text → the file, or null and what's wrong with it (said to the person in a toast).</summary>
    public static (BrowserFile? File, string? Error) Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, "This .browser file is empty: give it a \"url\".");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text, Lenient); }
        catch (JsonException ex) { return (null, $"This .browser file isn't valid JSON (line {ex.LineNumber + 1}): {First(ex.Message)}"); }
        using (doc)
        {
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return (null, "A .browser file is a JSON object with a \"url\".");
            var url = Str(r, "url")?.Trim();
            if (string.IsNullOrEmpty(url)) return (null, "This .browser file has no \"url\".");
            if (!url.Contains("://")) url = (IsLocal(url) ? "http://" : "https://") + url;
            if (OriginOf(url) is null) return (null, $"\"{url}\" isn't an http or https address.");

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Obj(r, "headers") is { } h)
                foreach (var p in h.EnumerateObject())
                {
                    if (!IsHeaderName(p.Name)) return (null, $"\"{p.Name}\" isn't a header name.");
                    var v = Text(p.Value);
                    if (v.Contains('\r') || v.Contains('\n')) return (null, $"The \"{p.Name}\" header's value has a line break.");
                    headers[p.Name] = v;
                }

            var origins = new List<string>();
            if (r.TryGetProperty("headerOrigins", out var ho) && ho.ValueKind == JsonValueKind.Array)
                foreach (var o in ho.EnumerateArray())
                {
                    var raw = o.ValueKind == JsonValueKind.String ? o.GetString()!.Trim() : "";
                    if (OriginOf(raw.Contains("://") ? raw : (IsLocal(raw) ? "http://" : "https://") + raw) is not { } origin)
                        return (null, $"\"{raw}\" in headerOrigins isn't an http or https address.");
                    origins.Add(origin);
                }

            var cookies = new List<BrowserFileCookie>();
            if (r.TryGetProperty("cookies", out var cs))
            {
                if (cs.ValueKind == JsonValueKind.Object) // the short form: { "name": "value" }
                    foreach (var p in cs.EnumerateObject()) cookies.Add(new(p.Name, Text(p.Value), null, "/", false, false, null));
                else if (cs.ValueKind == JsonValueKind.Array)
                    foreach (var c in cs.EnumerateArray())
                    {
                        if (c.ValueKind != JsonValueKind.Object || Str(c, "name") is not { Length: > 0 } name) return (null, "Each cookie needs a \"name\".");
                        var expires = c.TryGetProperty("expires", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : (double?)null;
                        cookies.Add(new(name, c.TryGetProperty("value", out var v) ? Text(v) : "", Str(c, "domain") is { Length: > 0 } d ? d : null,
                            Str(c, "path") is { Length: > 0 } path ? path : "/", Flag(c, "httpOnly"), Flag(c, "secure"), expires));
                    }
            }

            return (new BrowserFile(url, Str(r, "title") is { Length: > 0 } t ? t.Trim() : null, headers, origins, cookies,
                Pairs(r, "localStorage"), Pairs(r, "sessionStorage")), null);
        }
    }

    /// <summary>
    /// The script run as each document is created, until the first page has loaded: it puts the file's local and session
    /// storage in, on the page's origin only. Null when the file has none.
    /// </summary>
    public string? StorageScript()
    {
        if (LocalStorage.Count == 0 && SessionStorage.Count == 0) return null;
        var opts = new JsonSerializerOptions { Encoder = JavaScriptEncoder.Default };
        return "(() => { try { if (location.origin !== " + JsonSerializer.Serialize(Origin, opts) + ") return;\n"
            + "  const put = (s, o) => { for (const [k, v] of Object.entries(o)) s.setItem(k, v); };\n"
            + "  put(localStorage, " + JsonSerializer.Serialize(LocalStorage, opts) + ");\n"
            + "  put(sessionStorage, " + JsonSerializer.Serialize(SessionStorage, opts) + ");\n"
            + "} catch (e) { } })();";
    }

    /// <summary>What the file sets, for the log and the toast ("2 headers, 1 cookie"): counts only, never a value.</summary>
    public string Summary()
    {
        var parts = new List<string>();
        void Add(int n, string one) { if (n > 0) parts.Add($"{n} {one}{(n == 1 ? "" : "s")}"); }
        Add(Headers.Count, "header");
        Add(Cookies.Count, "cookie");
        Add(LocalStorage.Count + SessionStorage.Count, "storage value");
        return string.Join(", ", parts);
    }

    private static bool IsLocal(string s) =>
        System.Text.RegularExpressions.Regex.IsMatch(s, @"^(localhost|127\.|\d+\.\d+\.\d+\.\d+|\[::1\])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static bool IsHeaderName(string n) => n.Length > 0 && n.All(c => c > 32 && c < 127 && "()<>@,;:\\\"/[]?={}".IndexOf(c) < 0);

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonElement? Obj(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static bool Flag(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>A value as text: a string as it is, a number or true/false as written, null as empty.</summary>
    private static string Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => v.GetRawText(),
    };

    private static Dictionary<string, string> Pairs(JsonElement o, string name)
    {
        var d = new Dictionary<string, string>();
        if (Obj(o, name) is { } obj) foreach (var p in obj.EnumerateObject()) d[p.Name] = Text(p.Value);
        return d;
    }

    private static string First(string s) => s.Split('\n')[0].Split(" Path:")[0].Trim();
}
