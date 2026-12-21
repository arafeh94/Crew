using System.Net.WebSockets;
using System.Text;
using Crew.Core.Teams;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Crew.ChatRelay;

/// <summary>
/// The relay's endpoints:
/// <list type="bullet">
/// <item>POST /graph/notify and /graph/lifecycle: Graph's validation request answered with its token (text/plain, at
/// once); notices answered 202 at once, then handed to their owner's sockets.</item>
/// <item>/listen: each Crew's WebSocket, signed in with a Microsoft token for Crew's app registration.</item>
/// <item>GET /health: 200 with the service name and how many sockets are open.</item>
/// </list>
/// </summary>
public static class RelayApp
{
    /// <summary>Settings and services. Fails at start when TenantId or ClientId is missing.</summary>
    public static void Configure(WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection("ChatRelay").Get<RelayOptions>() ?? new RelayOptions();
        if (options.Problem() is { } problem) throw new InvalidOperationException(problem);
        builder.Services.AddSingleton(options);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<RelayHub>();
        builder.Services.TryAddSingleton<IRelayAuth>(sp => new EntraAuth(options, EntraAuth.Keys(options.TenantId)));
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = options.MaxBodyBytes);
        // ASP.NET's own request lines stay out (they'd log every notice); the relay's lines say what happened, no ids.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
    }

    public static void Map(WebApplication app)
    {
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        app.MapGet(ChatRelayWire.HealthPath, (RelayHub hub) => Results.Json(new { status = "ok", service = ChatRelayWire.Service, sockets = hub.Sockets }));
        app.MapPost(ChatRelayWire.NotifyPath, GraphAsync);
        app.MapPost(ChatRelayWire.LifecyclePath, GraphAsync);
        app.Map(ChatRelayWire.ListenPath, ListenAsync);
    }

    /// <summary>
    /// Graph's post. A validation request (?validationToken=…) gets the token back as text/plain, 200, within Graph's
    /// 10 s; a notice is queued for its owner's sockets and answered 202 at once (Graph wants an answer within 3 s):
    /// the sockets send it after, nothing waits on them.
    /// </summary>
    internal static async Task GraphAsync(HttpContext ctx, RelayHub hub, RelayOptions options, ILoggerFactory logs)
    {
        if (ctx.Request.Query.TryGetValue("validationToken", out var values))
        {
            if (GraphNotices.ValidationToken(values) is not { } token)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await ctx.Response.WriteAsync(token, Encoding.UTF8, ctx.RequestAborted);
            return;
        }
        var body = await ReadAsync(ctx.Request, options.MaxBodyBytes, ctx.RequestAborted);
        if (body is null)
        {
            ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        if (GraphNotices.Parse(body) is not { } notices)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        // Queued for the sockets (microseconds: no waiting on any of them), then 202; the sockets send after.
        var log = logs.CreateLogger("ChatRelay.Graph");
        foreach (var n in notices)
        {
            var (outcome, sockets) = hub.Deliver(n);
            // Ids of people and chats stay out of the log: what happened is enough.
            if (outcome == RelayHub.Outcome.Delivered) log.LogDebug("notice ({Kind}) to {Sockets} socket(s)", n.LifecycleEvent ?? n.ChangeType, sockets);
            else log.LogInformation("notice ({Kind}) dropped: {Outcome}", n.LifecycleEvent ?? n.ChangeType, outcome);
        }
        ctx.Response.StatusCode = StatusCodes.Status202Accepted;
    }

    /// <summary>The body as text, or null when it is longer than <paramref name="max"/> bytes.</summary>
    private static async Task<string?> ReadAsync(HttpRequest request, int max, CancellationToken ct)
    {
        if (request.ContentLength > max) return null;
        var buffer = new byte[16 * 1024];
        using var all = new MemoryStream();
        int n;
        while ((n = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            all.Write(buffer, 0, n);
            if (all.Length > max) return null;
        }
        return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
    }

    /// <summary>
    /// A Crew's socket: its Microsoft token checked first (401 without a good one, 503 when Microsoft's keys can't be
    /// read, 429 when the person has too many open), then the session.
    /// </summary>
    internal static async Task ListenAsync(HttpContext ctx, RelayHub hub, IRelayAuth auth, RelayOptions options, TimeProvider time, ILoggerFactory logs)
    {
        var log = logs.CreateLogger("ChatRelay.Listen");
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            await ctx.Response.WriteAsync("WebSocket only.");
            return;
        }
        var header = ctx.Request.Headers.Authorization.ToString();
        var bearer = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        var checkedIn = await auth.CheckAsync(bearer, ctx.RequestAborted);
        if (checkedIn.User is not { } user)
        {
            log.LogWarning("socket refused: {Why}", checkedIn.Why);
            ctx.Response.StatusCode = checkedIn.Unavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status401Unauthorized;
            return;
        }
        var (listener, refusal) = hub.Open(user.UserId, user.Expires);
        if (listener is null)
        {
            log.LogWarning("socket refused for {User}: {Refusal}", RelayHub.LogName(user.UserId), refusal);
            ctx.Response.StatusCode = refusal == RelayHub.OpenRefusal.UserFull ? StatusCodes.Status429TooManyRequests : StatusCodes.Status503ServiceUnavailable;
            return;
        }
        log.LogInformation("socket open for {User} ({Sockets} open)", listener.LogName, hub.Sockets);
        try
        {
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await SessionAsync(ws, listener, hub, auth, options, time, log, ctx.RequestAborted);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or InvalidDataException or IOException)
        {
            log.LogInformation("socket for {User} ended: {Why}", listener.LogName, ex.GetType().Name);
        }
        finally
        {
            hub.Close(listener);
            log.LogInformation("socket closed for {User} ({Sockets} open)", listener.LogName, hub.Sockets);
        }
    }

    /// <summary>
    /// One socket's life: hello registers its subscriptions (ready back), ping gets pong, token takes a fresh sign-in
    /// of the same person (else the socket closes); notices for the person go out as they come. Closed when the sign-in
    /// runs out (Crew sends a fresh one before), or after <see cref="RelayOptions.IdleSeconds"/> without a word.
    /// </summary>
    internal static async Task SessionAsync(WebSocket ws, Listener l, RelayHub hub, IRelayAuth auth, RelayOptions options, TimeProvider time, ILogger log, CancellationToken aborted)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        var ct = cts.Token;
        var send = new SemaphoreSlim(1, 1);
        async Task Send(string text)
        {
            await send.WaitAsync(ct);
            try { await ChatRelayWire.SendAsync(ws, text, ct); }
            finally { send.Release(); }
        }
        var heard = time.GetUtcNow();
        string? closing = null;

        var outbox = Task.Run(async () =>
        {
            await foreach (var frame in l.Outbox.Reader.ReadAllAsync(ct)) await Send(frame);
        }, ct);
        var watch = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), time, ct);
                var now = time.GetUtcNow();
                closing = now > l.Expires + TimeSpan.FromMinutes(2) ? "sign-in expired"
                    : now - heard > TimeSpan.FromSeconds(options.IdleSeconds) ? "idle"
                    : null;
                if (closing is null) continue;
                // Close, then give Crew a moment to answer (the read loop ends on its answer) before cutting it off.
                await CloseOutputAsync(ws, WebSocketCloseStatus.PolicyViolation, closing);
                await Task.Delay(TimeSpan.FromSeconds(5), time, ct);
                cts.Cancel();
                return;
            }
        }, ct);

        try
        {
            while (!ct.IsCancellationRequested && await ChatRelayWire.ReceiveAsync(ws, ct) is { } text)
            {
                heard = time.GetUtcNow();
                switch (ChatRelayWire.Read(text))
                {
                    case { Type: "hello", Subscriptions: { } subs }:
                        if (hub.Register(l, subs) is { } why) await Send(ChatRelayWire.Error(why));
                        else await Send(ChatRelayWire.Ready(subs.Count));
                        break;
                    case { Type: "ping" }:
                        await Send(ChatRelayWire.Pong());
                        break;
                    case { Type: "token", Token: var fresh }:
                        var again = await auth.CheckAsync(fresh, ct);
                        if (again.User?.UserId != l.UserId)
                        {
                            log.LogWarning("socket for {User}: fresh token refused ({Why})", l.LogName, again.Why ?? "another person");
                            await CloseAsync(ws, WebSocketCloseStatus.PolicyViolation, "sign-in refused", time);
                            return;
                        }
                        l.Expires = again.User.Expires;
                        break;
                    default:
                        await Send(ChatRelayWire.Error("Unknown frame."));
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (closing is not null)
        {
            log.LogInformation("socket for {User} closed: {Why}", l.LogName, closing);
        }
        finally
        {
            cts.Cancel();
            try { await Task.WhenAll(outbox, watch); } catch (OperationCanceledException) { } catch (WebSocketException) { }
        }
    }

    /// <summary>Sends the close (while a read is still waiting on the socket: the read sees Crew's answer).</summary>
    private static async Task CloseOutputAsync(WebSocket ws, WebSocketCloseStatus status, string why)
    {
        if (ws.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await ws.CloseOutputAsync(status, why, limit.Token); }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
    }

    /// <summary>Sends the close and waits up to 5 s for Crew's answer (only from the read loop: nothing else reads then).</summary>
    private static async Task CloseAsync(WebSocket ws, WebSocketCloseStatus status, string why, TimeProvider time)
    {
        if (ws.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5), time);
        try { await ws.CloseAsync(status, why, limit.Token); }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
    }
}
