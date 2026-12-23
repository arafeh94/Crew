using System.Text.Json;

namespace Crew.Core.Kv;

/// <summary>What happened in the store.</summary>
public enum KvEventKind
{
    /// <summary>Listening has started (or started again): load the current values now.</summary>
    Ready,
    /// <summary>A key was saved: read it for its new value.</summary>
    Put,
    /// <summary>A key was deleted.</summary>
    Delete,
    /// <summary>A key expired (up to about a minute late).</summary>
    Expire,
    /// <summary>Changes may have been missed: load the current values again.</summary>
    Reset,
}

/// <summary>A change. <see cref="Key"/> is "" for Ready and Reset; Size, ContentType and the times come with Put.</summary>
public sealed record KvEvent(KvEventKind Kind, string Key, long Size = 0, string? ContentType = null,
    DateTimeOffset? UpdatedAt = null, DateTimeOffset? ExpiresAt = null, string? Id = null);

/// <summary>
/// Reads the store's Server-Sent Events: "id:", "event:" and "data:" lines, a blank line ending each event, ":" a
/// comment. A bare "id:" every 20 seconds is the keep-alive. Fed line by line; a whole event comes out at its blank line.
/// </summary>
public sealed class KvEventReader
{
    private string? _event;
    private readonly List<string> _data = [];

    /// <summary>The last id seen: sent back as Last-Event-ID on a reconnect, for what was missed.</summary>
    public string? LastId { get; private set; }

    /// <summary>Takes one line (without its line break); returns the event it ends, or null.</summary>
    public KvEvent? Line(string line)
    {
        if (line.Length == 0) return Dispatch();
        if (line[0] == ':') return null;
        var colon = line.IndexOf(':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? "" : line[(colon + 1)..];
        if (value.StartsWith(' ')) value = value[1..];
        switch (field)
        {
            case "event": _event = value; break;
            case "data": _data.Add(value); break;
            case "id": if (!value.Contains('\0')) LastId = value; break; // a bare "id:" (keep-alive) keeps it ""
        }
        return null;
    }

    private KvEvent? Dispatch()
    {
        var name = _event;
        var data = string.Join("\n", _data);
        _event = null;
        _data.Clear();
        if (name is null) return null;
        var kind = name switch
        {
            "ready" => KvEventKind.Ready,
            "put" => KvEventKind.Put,
            "delete" => KvEventKind.Delete,
            "expire" => KvEventKind.Expire,
            "reset" => KvEventKind.Reset,
            _ => (KvEventKind?)null,
        };
        if (kind is null) return null; // a kind added later: left alone
        string key = "", type = "";
        long size = 0;
        DateTimeOffset? updated = null, expires = null;
        if (data.Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(data);
                var r = doc.RootElement;
                if (r.ValueKind == JsonValueKind.Object)
                {
                    if (r.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String) key = k.GetString() ?? "";
                    if (r.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number) size = s.GetInt64();
                    if (r.TryGetProperty("content_type", out var c) && c.ValueKind == JsonValueKind.String) type = c.GetString() ?? "";
                    updated = Time(r, "updated_at");
                    expires = Time(r, "expires_at");
                }
            }
            catch (JsonException) { }
        }
        return new KvEvent(kind.Value, key, size, type.Length > 0 ? type : null, updated, expires, string.IsNullOrEmpty(LastId) ? null : LastId);
    }

    private static DateTimeOffset? Time(JsonElement r, string name) =>
        r.TryGetProperty(name, out var t) && t.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeMilliseconds(t.GetInt64()) : null;
}

/// <summary>
/// Listens to changes in the store as they happen (<see cref="KvClient.Watch"/>) until cancelled: connects, raises
/// <see cref="Changed"/> for each event, and when the connection drops or goes quiet for <see cref="Silence"/> (the
/// server's keep-alive comes every 20 s) connects again with the last id, so nothing in between is missed. A wrong or
/// revoked key (401/403) stops it: retrying won't help.
/// </summary>
public sealed class KvWatch(HttpClient http, string url, KvCredential credential, string what)
{
    /// <summary>No line for this long: the connection is dead.</summary>
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);

    /// <summary>The first wait before connecting again; it doubles up to <see cref="MaxWait"/> while it keeps failing.</summary>
    public TimeSpan FirstWait { get; init; } = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    /// <summary>What it listens to: the key, or the prefix ("" for the whole namespace).</summary>
    public string What => what;

    /// <summary>Each change, on the listener's thread (not the UI's).</summary>
    public event Action<KvEvent>? Changed;

    /// <summary>Connected (true) or lost, with why (false).</summary>
    public event Action<bool, string?>? Connection;

    private readonly KvEventReader _reader = new();

    /// <summary>The last event id: where a reconnect picks up.</summary>
    public string? LastId => _reader.LastId;

    /// <summary>Listens until <paramref name="ct"/> is cancelled, or the key is refused (<see cref="KvException"/>).</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (!credential.Available) throw new KvException(401, KvClient.NotConfigured);
        var wait = FirstWait;
        while (!ct.IsCancellationRequested)
        {
            string? why = null;
            try
            {
                if (await ListenAsync(ct)) wait = FirstWait; // it was connected: the next try comes soon
            }
            catch (KvException ex) when (ex.Denied)
            {
                Connection?.Invoke(false, ex.Message);
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or KvException)
            {
                why = ex is OperationCanceledException ? "no keep-alive for a minute" : ex.Message;
            }
            Connection?.Invoke(false, why ?? "the server closed the connection");
            try { await Task.Delay(wait, ct); }
            catch (OperationCanceledException) { return; }
            wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, MaxWait.Ticks));
        }
    }

    /// <summary>One connection, read to its end. True when it got connected.</summary>
    private async Task<bool> ListenAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", await credential.TokenAsync(ct));
        req.Headers.Accept.ParseAdd("text/event-stream");
        if (!string.IsNullOrEmpty(_reader.LastId)) req.Headers.TryAddWithoutValidation("Last-Event-ID", _reader.LastId);
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quiet.CancelAfter(Silence);
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, quiet.Token);
        if (!res.IsSuccessStatusCode) throw new KvException((int)res.StatusCode, await KvClient.ErrorOf(res, ct));
        Connection?.Invoke(true, null);
        await using var stream = await res.Content.ReadAsStreamAsync(quiet.Token);
        using var lines = new StreamReader(stream);
        while (true)
        {
            quiet.CancelAfter(Silence); // each line (the keep-alive too) gives it another minute
            var line = await lines.ReadLineAsync(quiet.Token);
            if (line is null) return true;
            if (_reader.Line(line) is { } e) Changed?.Invoke(e);
        }
    }
}
