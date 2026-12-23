using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace Crew.Core.Handlers;

/// <summary>One request a viewer asks Crew to send (the Postman viewer's Send and Run).</summary>
public sealed record HttpCall(string Method, string Url, IReadOnlyList<KeyValuePair<string, string>> Headers, byte[]? Body,
    int TimeoutMs = ViewerHttp.DefaultTimeoutMs, bool FollowRedirects = true, bool VerifySsl = true);

/// <summary>
/// What came back: the status, headers and body (base64, at most <see cref="ViewerHttp.MaxBody"/> of it), its whole
/// size, how long it took and the address it ended at (after redirects). <see cref="Error"/> when nothing came back.
/// </summary>
public sealed record HttpOutcome(int Status, string Reason, IReadOnlyList<KeyValuePair<string, string>> Headers, string Body64, long Size,
    long Ms, string Url, bool Truncated, string? Error = null);

/// <summary>
/// Sends a text viewer's HTTP requests (meta.json "http": true) as Postman's app does: from Crew, not the page, so CORS
/// doesn't apply; redirects followed (up to 10) with the cookies they set kept, in one jar for every viewer while Crew
/// runs; SSL checked unless the request turns it off. Also finds the Postman environments a collection can use.
/// </summary>
public static class ViewerHttp
{
    public const int DefaultTimeoutMs = 30_000, MaxTimeoutMs = 300_000, MaxRedirects = 10;

    /// <summary>The most of a response's body sent back to the page.</summary>
    public const int MaxBody = 20 * 1024 * 1024;

    /// <summary>The cookies responses set, sent again to their sites (Postman's cookie jar).</summary>
    public static CookieContainer Jar { get; } = new();

    private static readonly Lazy<HttpClient> Checked = new(() => Client(true)), Unchecked = new(() => Client(false));

    private static HttpClient Client(bool verify) => new(new SocketsHttpHandler
    {
        UseCookies = false, // the jar is applied by hand, so a Cookie header the request sets stays as written
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        SslOptions = verify ? new() : new() { RemoteCertificateValidationCallback = (_, _, _, _) => true },
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// The request a page asked for (crew:http's args): {method, url, headers: [{key, value}], body (text) or body64,
    /// timeout (ms), redirects, ssl}. Null with why when it isn't one Crew sends: an address that isn't http(s), a method
    /// that isn't a word.
    /// </summary>
    public static HttpCall? Parse(JsonElement a, out string? error)
    {
        error = null;
        string S(string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        bool B(string n, bool or) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : or;
        var method = S("method").Trim().ToUpperInvariant();
        if (method.Length == 0) method = "GET";
        if (method.Length > 20 || !method.All(c => c is >= 'A' and <= 'Z' or '-' or '_'))
        {
            error = $"\"{method}\" isn't a method.";
            return null;
        }
        var url = S("url").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            error = url.Length == 0 ? "The request has no address." : $"\"{url}\" isn't an http or https address.";
            return null;
        }
        var headers = new List<KeyValuePair<string, string>>();
        if (a.TryGetProperty("headers", out var hs) && hs.ValueKind == JsonValueKind.Array)
            foreach (var h in hs.EnumerateArray())
            {
                if (h.ValueKind != JsonValueKind.Object) continue;
                var key = h.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString()!.Trim() : "";
                var value = h.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                if (key.Length > 0 && key.All(c => c > ' ' && c < 127 && c != ':')) headers.Add(new(key, value.Replace("\r", "").Replace("\n", " ")));
            }
        byte[]? body = null;
        if (S("body64") is { Length: > 0 } b64)
        {
            try { body = Convert.FromBase64String(b64); }
            catch (FormatException) { error = "The request's body couldn't be read."; return null; }
        }
        else if (a.TryGetProperty("body", out var bt) && bt.ValueKind == JsonValueKind.String) body = System.Text.Encoding.UTF8.GetBytes(bt.GetString()!);
        var timeout = a.TryGetProperty("timeout", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var ms) && ms > 0
            ? Math.Min(ms, MaxTimeoutMs) : DefaultTimeoutMs;
        return new HttpCall(method, uri.AbsoluteUri, headers, body, timeout, B("redirects", true), B("ssl", true));
    }

    /// <summary>The message for one hop: content headers on the body, the rest on the request, the jar's cookies unless it sets its own.</summary>
    public static HttpRequestMessage Build(HttpCall c, Uri url, bool withBody = true)
    {
        var m = new HttpRequestMessage(new HttpMethod(c.Method), url);
        if (withBody && c.Body is { } body && (body.Length > 0 || c.Method is not ("GET" or "HEAD")))
            m.Content = new ByteArrayContent(body);
        foreach (var (key, value) in c.Headers)
        {
            if (m.Headers.TryAddWithoutValidation(key, value)) continue;
            if (m.Content is null && key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)) m.Content = new ByteArrayContent([]);
            m.Content?.Headers.TryAddWithoutValidation(key, value);
        }
        if (!c.Headers.Any(h => h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)) && Jar.GetCookieHeader(url) is { Length: > 0 } cookies)
            m.Headers.TryAddWithoutValidation("Cookie", cookies);
        if (!c.Headers.Any(h => h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)))
            m.Headers.TryAddWithoutValidation("User-Agent", "Crew");
        return m;
    }

    /// <summary>Sends it, following redirects; never throws for the network: an outcome with <see cref="HttpOutcome.Error"/>.</summary>
    public static async Task<HttpOutcome> SendAsync(HttpCall c, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(c.TimeoutMs);
        var client = (c.VerifySsl ? Checked : Unchecked).Value;
        var url = new Uri(c.Url);
        var call = c;
        try
        {
            for (var hop = 0; ; hop++)
            {
                using var request = Build(call, url);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                if (response.Headers.TryGetValues("Set-Cookie", out var set))
                    foreach (var cookie in set)
                        try { Jar.SetCookies(url, cookie); } catch (CookieException) { }
                var status = (int)response.StatusCode;
                if (c.FollowRedirects && hop < MaxRedirects && status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } to)
                {
                    url = to.IsAbsoluteUri ? to : new Uri(url, to);
                    // 303, and 301/302 after a POST, go on as a GET without the body, as browsers and Postman do.
                    if (status == 303 || (status is 301 or 302 && call.Method == "POST"))
                        call = call with { Method = "GET", Body = null, Headers = [.. call.Headers.Where(h => !h.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))] };
                    continue;
                }
                var (bytes, size) = await ReadAsync(response.Content, limit.Token);
                var headers = response.Headers.Concat(response.Content.Headers)
                    .SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList();
                return new HttpOutcome(status, response.ReasonPhrase ?? "", headers, Convert.ToBase64String(bytes), size, clock.ElapsedMilliseconds,
                    url.AbsoluteUri, size > bytes.Length);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failed(c, clock, $"No answer in {c.TimeoutMs / 1000.0:0.#} s.");
        }
        catch (HttpRequestException ex)
        {
            return Failed(c, clock, ex.InnerException is { } inner ? $"{ex.Message} {inner.Message}" : ex.Message);
        }
    }

    private static HttpOutcome Failed(HttpCall c, Stopwatch clock, string error) => new(0, "", [], "", 0, clock.ElapsedMilliseconds, c.Url, false, error);

    /// <summary>The body, at most <see cref="MaxBody"/> of it, and how big it was in all.</summary>
    private static async Task<(byte[] Bytes, long Size)> ReadAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var kept = new MemoryStream();
        var buffer = new byte[81920];
        long size = 0;
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (kept.Length < MaxBody) kept.Write(buffer, 0, (int)Math.Min(n, MaxBody - kept.Length));
            size += n;
        }
        return (kept.ToArray(), size);
    }

    /// <summary>The file names a Postman environment has.</summary>
    public const string EnvironmentEnding = ".postman_environment.json", GlobalsEnding = ".postman_globals.json";

    /// <summary>
    /// The Postman environments (and globals) a collection can use: those in its folder and the folders above it, up to
    /// the repository's top, at most 30, nearest first, each (its repo-relative path, its text) when under 2 MB.
    /// </summary>
    public static List<(string Path, string Text)> Environments(string repo, string relFile)
    {
        var found = new List<(string, string)>();
        var top = Path.GetFullPath(repo);
        var dir = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(top, relFile)));
        while (dir is not null && dir.StartsWith(top, StringComparison.OrdinalIgnoreCase) && found.Count < 30)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(f);
                    if (!name.EndsWith(EnvironmentEnding, StringComparison.OrdinalIgnoreCase) && !name.EndsWith(GlobalsEnding, StringComparison.OrdinalIgnoreCase)) continue;
                    if (new FileInfo(f).Length > 2 * 1024 * 1024) continue;
                    found.Add((Path.GetRelativePath(top, f).Replace('\\', '/'), File.ReadAllText(f)));
                    if (found.Count == 30) break;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (string.Equals(dir.TrimEnd(Path.DirectorySeparatorChar), top.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) break;
            dir = Path.GetDirectoryName(dir);
        }
        return found;
    }
}
