using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Crew.Core.Kv;

/// <summary>A value as the store keeps it: its exact bytes and the Content-Type it was saved with.</summary>
public sealed record KvValue(byte[] Bytes, string ContentType)
{
    public string Text => Encoding.UTF8.GetString(Bytes);

    public T? Json<T>(JsonSerializerOptions? options = null) => JsonSerializer.Deserialize<T>(Bytes, options ?? KvClient.JsonOptions);
}

/// <summary>One page of key names; <see cref="Next"/> (null on the last page) is where the next page starts.</summary>
public sealed record KvPage(IReadOnlyList<string> Keys, string? Next);

/// <summary>The store refused or failed a request: its HTTP status and its {"error"} message.</summary>
public sealed class KvException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;

    /// <summary>The key is wrong or has no access to the namespace: retrying won't help.</summary>
    public bool Denied => Status is 401 or 403;
}

/// <summary>
/// The team's key-value store (ocikv, on the relay server): values of any type up to 16 MB under keys up to 512 bytes,
/// in one namespace (Crew's: "crew"), shared by everyone whose Crew has the key. A value can expire (a TTL). Changes can
/// be listened to as they happen (<see cref="Watch"/>). Each request carries <paramref name="credential"/>'s token (the
/// store's key today, kept in the secret store as <see cref="Crew.Core.Settings.SecretNames.Kv"/>, never in code or files).
/// </summary>
/// <param name="baseUrl">The server: Crew's is <c>TeamsClock.DefaultKvUrl</c>, on the chat relay's server.</param>
public sealed class KvClient(HttpClient http, KvCredential credential, string baseUrl, string space = KvClient.DefaultSpace)
{
    public const string DefaultSpace = "crew";
    /// <summary>The longest key the store takes, in UTF-8 bytes.</summary>
    public const int MaxKeyBytes = 512;
    /// <summary>The largest value the store takes.</summary>
    public const int MaxValueBytes = 16 * 1024 * 1024;

    public const string NotConfigured = "The key-value store isn't set up: add its key in Settings.";

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _base = baseUrl.TrimEnd('/');

    /// <summary>It has something to prove who's asking (a key stored).</summary>
    public bool Configured => credential.Available;

    public string Space => space;

    /// <summary>The client listeners use (<see cref="Watch"/>): one without a whole-request timeout, since a listener
    /// holds its request open and keeps its own (<see cref="KvWatch.Silence"/>). Null: the client given.</summary>
    public HttpClient? Listening { get; init; }

    /// <summary>The value under <paramref name="name"/>, or null when there's none (or it expired).</summary>
    public async Task<KvValue?> GetAsync(string name, CancellationToken ct = default)
    {
        using var res = await SendAsync(HttpMethod.Get, KeyUrl(name), null, ct, notFoundIsNull: true);
        if (res is null) return null;
        var bytes = await res.Content.ReadAsByteArrayAsync(ct);
        return new KvValue(bytes, res.Content.Headers.ContentType?.ToString() ?? "application/octet-stream");
    }

    public async Task<string?> GetTextAsync(string name, CancellationToken ct = default) => (await GetAsync(name, ct))?.Text;

    public async Task<T?> GetJsonAsync<T>(string name, CancellationToken ct = default) =>
        await GetAsync(name, ct) is { } v ? v.Json<T>() : default;

    /// <summary>Saves <paramref name="bytes"/> as <paramref name="contentType"/>; with <paramref name="ttl"/> it expires
    /// then (without, it never does, and an old expiry is cleared).</summary>
    public async Task PutAsync(string name, byte[] bytes, string contentType = "application/octet-stream", TimeSpan? ttl = null, CancellationToken ct = default)
    {
        if (bytes.Length > MaxValueBytes) throw new KvException(413, $"a value is at most {MaxValueBytes / 1024 / 1024} MB");
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        var url = KeyUrl(name) + (ttl is { } t ? $"?ttl={Math.Max(1, (long)Math.Ceiling(t.TotalSeconds))}" : "");
        using var _ = await SendAsync(HttpMethod.Put, url, content, ct);
    }

    public Task PutTextAsync(string name, string text, TimeSpan? ttl = null, CancellationToken ct = default) =>
        PutAsync(name, Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8", ttl, ct);

    public Task PutJsonAsync<T>(string name, T value, TimeSpan? ttl = null, CancellationToken ct = default) =>
        PutAsync(name, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions), "application/json", ttl, ct);

    /// <summary>Deletes the key: true when it was there.</summary>
    public async Task<bool> DeleteAsync(string name, CancellationToken ct = default)
    {
        using var res = await SendAsync(HttpMethod.Delete, KeyUrl(name), null, ct, notFoundIsNull: true);
        return res is not null;
    }

    /// <summary>One page of the keys starting with <paramref name="prefix"/>, after <paramref name="after"/> (a page's Next).</summary>
    public async Task<KvPage> ListAsync(string prefix = "", int limit = 100, string? after = null, CancellationToken ct = default)
    {
        var url = $"{SpaceUrl}?prefix={Uri.EscapeDataString(prefix)}&limit={limit}" + (after is null ? "" : "&after=" + Uri.EscapeDataString(after));
        using var res = await SendAsync(HttpMethod.Get, url, null, ct);
        using var doc = JsonDocument.Parse(await res!.Content.ReadAsStreamAsync(ct));
        var keys = doc.RootElement.TryGetProperty("keys", out var k) && k.ValueKind == JsonValueKind.Array
            // Each is {"key", "size", "content_type", …}; a bare name is taken too.
            ? k.EnumerateArray().Select(e => (e.ValueKind == JsonValueKind.Object ? e.GetProperty("key") : e).GetString() ?? "").ToList()
            : [];
        var next = doc.RootElement.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        return new KvPage(keys, string.IsNullOrEmpty(next) ? null : next);
    }

    /// <summary>Every key starting with <paramref name="prefix"/>, page by page.</summary>
    public async IAsyncEnumerable<string> ListAllAsync(string prefix = "", [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? after = null;
        do
        {
            var page = await ListAsync(prefix, 1000, after, ct);
            foreach (var k in page.Keys) yield return k;
            after = page.Next;
        } while (after is not null);
    }

    /// <summary>The server answers and its database is reachable (needs no key).</summary>
    public async Task<bool> HealthyAsync(CancellationToken ct = default)
    {
        try
        {
            using var res = await http.GetAsync(_base + "/healthz", ct);
            return res.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
    }

    /// <summary>
    /// A listener for changes: to keys starting with <paramref name="prefix"/> (empty: the whole namespace), or with
    /// <paramref name="key"/> to that one key. Nothing is sent until <see cref="KvWatch.RunAsync"/>.
    /// </summary>
    public KvWatch Watch(string prefix = "", string? key = null)
    {
        var url = key is null ? $"{SpaceUrl}?watch=true" + (prefix.Length > 0 ? "&prefix=" + Uri.EscapeDataString(prefix) : "") : KeyUrl(key) + "?watch=true";
        return new KvWatch(Listening ?? http, url, credential, key ?? prefix);
    }

    private string SpaceUrl => $"{_base}/v1/{Uri.EscapeDataString(space)}";

    internal string KeyUrl(string name)
    {
        if (string.IsNullOrEmpty(name)) throw new KvException(400, "a key can't be empty");
        if (Encoding.UTF8.GetByteCount(name) > MaxKeyBytes) throw new KvException(400, $"a key is at most {MaxKeyBytes} bytes");
        return $"{SpaceUrl}/{Uri.EscapeDataString(name)}";
    }

    /// <summary>Sends with the key. A 404 is null when <paramref name="notFoundIsNull"/>; any other failure throws <see cref="KvException"/>.</summary>
    private async Task<HttpResponseMessage?> SendAsync(HttpMethod method, string url, HttpContent? content, CancellationToken ct, bool notFoundIsNull = false)
    {
        if (!Configured) throw new KvException(401, NotConfigured);
        using var req = new HttpRequestMessage(method, url) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await credential.TokenAsync(ct));
        var res = await http.SendAsync(req, ct);
        if (res.IsSuccessStatusCode) return res;
        using (res)
        {
            if (notFoundIsNull && res.StatusCode == HttpStatusCode.NotFound) return null;
            throw new KvException((int)res.StatusCode, await ErrorOf(res, ct));
        }
    }

    internal static async Task<string> ErrorOf(HttpResponseMessage res, CancellationToken ct)
    {
        var body = "";
        try { body = await res.Content.ReadAsStringAsync(ct); } catch (HttpRequestException) { }
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.GetString() is { Length: > 0 } m) return m;
        }
        catch (JsonException) { }
        return $"{(int)res.StatusCode} {res.ReasonPhrase}".Trim();
    }
}
