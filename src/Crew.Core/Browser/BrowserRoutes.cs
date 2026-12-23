using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Crew.Core.Browser;

/// <summary>
/// One rule of a page's network routes (the browser's route action): the requests whose address matches
/// <see cref="Pattern"/> (* any run of characters, ? one) are blocked, answered by Crew (a mock), or sent on with
/// headers added.
/// </summary>
public sealed class BrowserRoute
{
    public required string Id { get; init; }
    public required string Pattern { get; init; }
    public bool Block { get; init; }
    public int? Status { get; init; }
    public string? Body { get; init; }
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
    /// <summary>It answers the request itself (a status or a body was given).</summary>
    public bool Mocks => !Block && (Status is not null || Body is not null);
    public int Hits { get; set; }

    public string Describe()
    {
        var what = Block ? "blocked"
            : Mocks ? $"answered {Status ?? 200}{(Body is { } b ? $" with {b.Length} characters" : "")}{(Headers.Count > 0 ? $" and {Headers.Count} header{(Headers.Count == 1 ? "" : "s")}" : "")}"
            : $"sent on with {string.Join(", ", Headers.Keys)}";
        return $"{Id}: {Pattern} → {what} ({Hits} hit{(Hits == 1 ? "" : "s")})";
    }
}

/// <summary>
/// A page's routes, carried out with DevTools' Fetch domain: while there is one, Fetch.enable pauses the requests its
/// patterns match, and <see cref="Answer"/> says what to do with each (Fetch.continueRequest, fulfillRequest or
/// failRequest). The newest route that matches wins, as in Playwright.
/// </summary>
public sealed class BrowserRoutes
{
    private readonly List<BrowserRoute> _routes = [];
    private int _next;
    private readonly object _gate = new();

    public int Count { get { lock (_gate) return _routes.Count; } }
    public IReadOnlyList<BrowserRoute> All { get { lock (_gate) return [.. _routes]; } }

    /// <summary>A pattern as Fetch takes it: with no * or ?, the address only has to contain it.</summary>
    public static string Normal(string pattern)
    {
        var p = pattern.Trim();
        return p.Contains('*') || p.Contains('?') ? p : "*" + p + "*";
    }

    public static bool Matches(string pattern, string url) =>
        Regex.IsMatch(url, "^" + Regex.Escape(Normal(pattern)).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.Singleline);

    /// <summary>Adds a route; null and why when it says nothing to do.</summary>
    public (BrowserRoute? Route, string? Error) Add(string pattern, bool block, int? status, string? body, JsonElement? headers)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return (null, "Give url: the addresses to route (* matches anything: */api/*).");
        var h = HeaderMap(headers);
        if (!block && status is null && body is null && h.Count == 0)
            return (null, "Say what to do: block: true, or status and/or body to answer it yourself, or headers to add to the request.");
        if (status is < 100 or > 599) return (null, "status is an HTTP status, 100 to 599.");
        lock (_gate)
        {
            var route = new BrowserRoute { Id = "r" + ++_next, Pattern = Normal(pattern), Block = block, Status = status, Body = body, Headers = h };
            _routes.Add(route);
            return (route, null);
        }
    }

    /// <summary>Removes one route by id, or every one when <paramref name="id"/> is empty. How many went.</summary>
    public int Remove(string? id)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(id)) { var n = _routes.Count; _routes.Clear(); return n; }
            return _routes.RemoveAll(r => r.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    public string Text()
    {
        var all = All;
        return all.Count == 0 ? "No routes: every request goes as the page sends it." : string.Join("\n", all.Select(r => r.Describe()));
    }

    /// <summary>Fetch.enable's params for the routes there are (one pattern each, paused before they're sent).</summary>
    public string EnableParams()
    {
        var patterns = new JsonArray();
        foreach (var p in All.Select(r => r.Pattern).Distinct()) patterns.Add(new JsonObject { ["urlPattern"] = p, ["requestStage"] = "Request" });
        return new JsonObject { ["patterns"] = patterns }.ToJsonString();
    }

    /// <summary>
    /// What to do with a request Fetch paused (Fetch.requestPaused's params): the DevTools method and its params, and
    /// the route that took it (null: none matched, it goes on as it was).
    /// </summary>
    public (string Method, string Params, BrowserRoute? Route) Answer(string pausedJson)
    {
        var p = JsonNode.Parse(pausedJson)!;
        var id = p["requestId"]?.GetValue<string>() ?? "";
        var url = p["request"]?["url"]?.GetValue<string>() ?? "";
        BrowserRoute? route;
        lock (_gate)
        {
            route = _routes.LastOrDefault(r => Matches(r.Pattern, url));
            if (route is not null) route.Hits++;
        }
        if (route is null) return ("Fetch.continueRequest", new JsonObject { ["requestId"] = id }.ToJsonString(), null);
        if (route.Block)
            return ("Fetch.failRequest", new JsonObject { ["requestId"] = id, ["errorReason"] = "BlockedByClient" }.ToJsonString(), route);
        if (route.Mocks)
        {
            var headers = new Dictionary<string, string>(route.Headers, StringComparer.OrdinalIgnoreCase);
            var body = route.Body ?? "";
            if (!headers.ContainsKey("content-type") && body.Length > 0)
                headers["content-type"] = body.TrimStart() is ['{', ..] or ['[', ..] ? "application/json" : body.TrimStart().StartsWith('<') ? "text/html" : "text/plain";
            // A mock answers the page's own origin: without this a fetch from another one is refused by CORS.
            if (!headers.ContainsKey("access-control-allow-origin")) headers["access-control-allow-origin"] = "*";
            return ("Fetch.fulfillRequest", new JsonObject
            {
                ["requestId"] = id,
                ["responseCode"] = route.Status ?? 200,
                ["responseHeaders"] = Pairs(headers),
                ["body"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(body)),
            }.ToJsonString(), route);
        }
        // Headers added to (or replacing) the request's own.
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (p["request"]?["headers"] is JsonObject own)
            foreach (var (k, v) in own) merged[k] = v?.GetValue<string>() ?? "";
        foreach (var (k, v) in route.Headers) merged[k] = v;
        return ("Fetch.continueRequest", new JsonObject { ["requestId"] = id, ["headers"] = Pairs(merged) }.ToJsonString(), route);
    }

    private static JsonArray Pairs(IReadOnlyDictionary<string, string> headers)
    {
        var a = new JsonArray();
        foreach (var (k, v) in headers) a.Add(new JsonObject { ["name"] = k, ["value"] = v });
        return a;
    }

    /// <summary>A headers argument ({"name": "value"}) as a map; anything else is none.</summary>
    public static Dictionary<string, string> HeaderMap(JsonElement? headers)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (headers is { ValueKind: JsonValueKind.Object } h)
            foreach (var x in h.EnumerateObject()) d[x.Name] = x.Value.ValueKind == JsonValueKind.String ? x.Value.GetString()! : x.Value.GetRawText();
        return d;
    }
}
