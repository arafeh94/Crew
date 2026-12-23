using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crew.Core.Api;

/// <summary>
/// Serves <see cref="CrewApi"/> over HTTP on 127.0.0.1 only: other programs on this PC can call it
/// without credentials; other machines cannot reach it.
/// </summary>
public sealed class ApiServer : IAsyncDisposable
{
    public const int DefaultPort = 4792;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false,
        // Readable text (+, é, →) for programs and people reading the output; served as application/json only.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly HttpListener _listener = new();
    private readonly CrewApi _api;
    private readonly CrewMcp? _mcp;
    private readonly string? _mcpKey;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    private ApiServer(CrewApi api, int port, CrewMcp? mcp, string? mcpKey)
    {
        _api = api;
        _mcp = mcp;
        _mcpKey = mcpKey;
        Port = port;
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    /// <summary>Starts listening. Throws HttpListenerException if the port is taken.</summary>
    /// <param name="mcp">Crew's agent tools, served at /mcp to requests carrying "Authorization: Bearer <paramref name="mcpKey"/>".</param>
    public static ApiServer Start(CrewApi api, int port = DefaultPort, CrewMcp? mcp = null, string? mcpKey = null) => new(api, port, mcp, mcpKey);

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch (Exception) when (_cts.IsCancellationRequested || !_listener.IsListening) { return; }
            // Any other failure while still listening: keep serving (an uncaught one ended the loop and the API went quiet).
            catch (Exception) { await Task.Delay(50); continue; }
            _ = Task.Run(() => ServeAsync(ctx));
        }
    }

    private async Task ServeAsync(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath.TrimEnd('/');
        if (path?.ToLowerInvariant() is "/mcp" or "/mcp/entry" or "/mcp/entry/read")
        {
            await ServeMcpAsync(ctx, entry: path.Length > 4, readOnly: path.Length > 10);
            return;
        }
        ApiResponse r;
        try
        {
            string? body = null;
            if (ctx.Request.HasEntityBody)
            {
                using var reader = new StreamReader(ctx.Request.InputStream, ctx.Request.ContentEncoding ?? Encoding.UTF8);
                body = await reader.ReadToEndAsync(_cts.Token);
            }
            r = await _api.HandleAsync(ctx.Request.HttpMethod, ctx.Request.Url?.AbsolutePath ?? "/", ctx.Request.QueryString, _cts.Token, body);
        }
        catch (OperationCanceledException) { r = new ApiResponse(503, new { error = "Crew is shutting down" }); }
        catch (Exception ex) { r = new ApiResponse(500, new { error = ex.Message }); }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(r.Body, Json));
            ctx.Response.StatusCode = r.Status;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes, _cts.Token);
            ctx.Response.Close();
        }
        catch (Exception) { /* client went away */ }
    }

    /// <summary>
    /// /mcp: the key, or 401 and nothing runs (unlike /api/*, these tools can delete in Jira). Stateless streamable
    /// HTTP: POST answers in the response (server-sent events); GET and DELETE (sessions) aren't offered.
    /// </summary>
    /// <param name="entry">/mcp/entry: three tools that find, describe and call the rest (<see cref="CrewMcp.EntryInstructions"/>).</param>
    /// <param name="readOnly">/mcp/entry/read: the same, reaching only the tools that read.</param>
    private async Task ServeMcpAsync(HttpListenerContext ctx, bool entry, bool readOnly)
    {
        var res = ctx.Response;
        try
        {
            var auth = ctx.Request.Headers["Authorization"];
            if (_mcp is null || string.IsNullOrEmpty(_mcpKey) || !KeyMatches(auth, _mcpKey)) { res.StatusCode = 401; res.Close(); return; }
            if (ctx.Request.HttpMethod != "POST") { res.StatusCode = 405; res.Headers["Allow"] = "POST"; res.Close(); return; }
            var message = await JsonSerializer.DeserializeAsync<ModelContextProtocol.Protocol.JsonRpcMessage>(ctx.Request.InputStream,
                ModelContextProtocol.McpJsonUtilities.DefaultOptions, _cts.Token);
            if (message is null) { res.StatusCode = 400; res.Close(); return; }
            res.ContentType = "text/event-stream";
            res.Headers["Cache-Control"] = "no-cache";
            res.SendChunked = true;
            // A Crew terminal's agent says which terminal it is (its own --mcp-config), so a diff can show over it.
            if (!await _mcp.HandlePostAsync(message, res.OutputStream, _cts.Token, ctx.Request.Headers[TerminalHeader], entry, readOnly)) res.StatusCode = 202;
            res.Close();
        }
        catch (JsonException) { try { res.StatusCode = 400; res.Close(); } catch (Exception) { } }
        catch (Exception) { try { res.Abort(); } catch (Exception) { } }
    }

    /// <summary>The header a Crew terminal's agent sends with its terminal's id (see CrewMcp.HandlePostAsync).</summary>
    public const string TerminalHeader = "X-Crew-Terminal";

    private static bool KeyMatches(string? header, string key)
    {
        if (header is null || !header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        var given = Encoding.UTF8.GetBytes(header[7..].Trim());
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(key));
    }

    private int _disposed;

    /// <summary>Stops listening. Safe to call more than once, and from the UI thread (nothing waits on it).</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        try { _listener.Stop(); _listener.Close(); } catch (ObjectDisposedException) { }
        try { await _loop.ConfigureAwait(false); } catch (Exception) { }
        _cts.Dispose();
    }
}
