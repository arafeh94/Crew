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
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    private ApiServer(CrewApi api, int port)
    {
        _api = api;
        Port = port;
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    /// <summary>Starts listening. Throws HttpListenerException if the port is taken.</summary>
    public static ApiServer Start(CrewApi api, int port = DefaultPort) => new(api, port);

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
