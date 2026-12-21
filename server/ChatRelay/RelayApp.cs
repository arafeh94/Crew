using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading.RateLimiting;
using Crew.Core.Teams;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Crew.ChatRelay;

/// <summary>
/// The relay's endpoints:
/// <list type="bullet">
/// <item>POST /graph/notify and /graph/lifecycle: Graph's validation request answered with its token (text/plain, at
/// once); notices answered 202 at once, then handed to their owner's sockets. Limited per client address.</item>
/// <item>/listen: each Crew's WebSocket, signed in with a Microsoft token for Crew's app registration. Connects are
/// limited per client address, and refused ones from all addresses together (<see cref="ConnectGate"/>).</item>
/// <item>GET /health: 200 with the service name and version (the counts only with <see cref="RelayOptions.HealthDetails"/>).</item>
/// </list>
/// The client address is the connection's, or the X-Forwarded-For of a proxy in <see cref="RelayOptions.TrustedProxies"/>
/// (Caddy or cloudflared on the same machine), never the X-Forwarded-For of anyone else.
/// </summary>
public static class RelayApp
{
    /// <summary>The rate limiter policies: Graph's posts, and socket connects.</summary>
    public const string GraphLimit = "graph", ConnectLimit = "connect";

    /// <summary>The relay's version, as /health says it (the build's informational version).</summary>
    public static readonly string Version =
        typeof(RelayApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(RelayApp).Assembly.GetName().Version?.ToString() ?? "unknown";

    /// <summary>Settings and services. Fails at start when TenantId or ClientId is missing or a setting is wrong.</summary>
    public static void Configure(WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection("ChatRelay").Get<RelayOptions>() ?? new RelayOptions();
        if (options.Problem() is { } problem) throw new InvalidOperationException(problem);
        builder.Services.AddSingleton(options);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<RelayHub>();
        builder.Services.TryAddSingleton<IRelayAuth>(sp => new EntraAuth(options, EntraAuth.Keys(options.TenantId)));
        builder.Services.TryAddSingleton<RelayTally>();
        builder.Services.TryAddSingleton<ConnectGate>();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Limits.MaxRequestBodySize = options.MaxBodyBytes;
            k.Limits.MaxConcurrentConnections = options.MaxConnections;
            k.AddServerHeader = false; // no "Server: Kestrel" (/health's version says which build, on purpose)
        });
        builder.Services.Configure<ForwardedHeadersOptions>(f =>
        {
            // Only the proxy on this machine says who the client is: from anyone else X-Forwarded-For is ignored.
            f.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
            f.ForwardLimit = 1;
            f.KnownNetworks.Clear();
            f.KnownProxies.Clear();
            foreach (var proxy in options.Proxies()!) f.KnownProxies.Add(proxy);
        });
        builder.Services.AddRateLimiter(r =>
        {
            r.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            r.OnRejected = (context, _) =>
            {
                // No log line per refusal (that would be the flood again): counted for the minute's line, by limit.
                // Retry-After tells Crew this is a busy relay.
                var ctx = context.HttpContext;
                ctx.RequestServices.GetRequiredService<RelayTally>().Count(
                    ctx.Items.ContainsKey(ConnectGate.Turned) ? Refusal.RefusedCap
                    : ctx.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == GraphLimit ? Refusal.GraphPosts
                    : Refusal.Connects);
                var after = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)) : 60;
                ctx.Response.Headers.RetryAfter = after.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };
            r.AddPolicy(GraphLimit, ctx => PerMinute(ctx, options.GraphPostsPerMinute));
            r.AddPolicy(ConnectLimit, ctx => PerMinute(ctx, options.ConnectsPerMinute));
        });
        // The cap on refused connects from all addresses goes first, before a per-address partition is made.
        builder.Services.AddOptions<RateLimiterOptions>().Configure<ConnectGate>((r, gate) => r.GlobalLimiter = gate);
        // ASP.NET's own request lines stay out (they'd log every notice); the relay's lines say what happened, no ids.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
    }

    public static void Map(WebApplication app)
    {
        app.Services.GetRequiredService<RelayTally>(); // the minute's line runs from the start
        app.UseForwardedHeaders();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        app.UseRateLimiter();
        app.MapGet(ChatRelayWire.HealthPath, Health);
        app.MapPost(ChatRelayWire.NotifyPath, GraphAsync).RequireRateLimiting(GraphLimit);
        app.MapPost(ChatRelayWire.LifecyclePath, GraphAsync).RequireRateLimiting(GraphLimit);
        app.Map(ChatRelayWire.ListenPath, ListenAsync).RequireRateLimiting(ConnectLimit);
    }

    /// <summary>That it runs, and which build: no counts unless <see cref="RelayOptions.HealthDetails"/> is on.</summary>
    internal static IResult Health(RelayHub hub, RelayOptions options) => options.HealthDetails
        ? Results.Json(new { status = "ok", service = ChatRelayWire.Service, version = Version, sockets = hub.Sockets, users = hub.Users, subscriptions = hub.Subscriptions })
        : Results.Json(new { status = "ok", service = ChatRelayWire.Service, version = Version });

    /// <summary>A fixed window of a minute per client address.</summary>
    private static RateLimitPartition<string> PerMinute(HttpContext ctx, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(ClientKey(ctx.Connection.RemoteIpAddress), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });

    /// <summary>
    /// Whose limit a request counts towards: its IPv4 address, or the /64 of an IPv6 address (one machine usually holds a
    /// whole /64, so its other addresses don't get a limit each).
    /// </summary>
    internal static string ClientKey(IPAddress? ip)
    {
        if (ip is null) return "unknown";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return ip.ToString();
        Span<byte> bytes = stackalloc byte[16];
        ip.TryWriteBytes(bytes, out _);
        return Convert.ToHexString(bytes[..8]) + "::/64";
    }

    /// <summary>
    /// Graph's post. A validation request (?validationToken=…) gets the token back as text/plain, 200, within Graph's
    /// 10 s; a notice is queued for its owner's sockets and answered 202 at once (Graph wants an answer within 3 s):
    /// the sockets send it after, nothing waits on them. At most <see cref="RelayOptions.MaxNoticesPerPost"/> notices
    /// of a post are looked at, and the post is one log line, whatever it holds.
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
        if (await ReadAsync(ctx.Request, options.MaxBodyBytes, ctx.RequestAborted) is not { } body)
        {
            ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        if (GraphNotices.Parse(body, options.MaxNoticesPerPost) is not { } post)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        // Queued for the sockets (microseconds: no waiting on any of them), then 202; the sockets send after.
        var counts = new int[Enum.GetValues<RelayHub.Outcome>().Length];
        int sockets = 0, lifecycle = 0;
        foreach (var n in post.Notices)
        {
            var (outcome, to) = hub.Deliver(n);
            counts[(int)outcome]++;
            sockets += to;
            // A lifecycle event whose clientState matched (from Graph, then): rare and worth seeing.
            if (n.LifecycleEvent is not null && outcome is RelayHub.Outcome.Delivered or RelayHub.Outcome.Offline) lifecycle++;
        }
        // One line a post, ids of people and chats left out. Debug unless something went to someone (or Graph said
        // something about a subscription), so a flood of made-up notices doesn't fill the log.
        var level = counts[(int)RelayHub.Outcome.Delivered] > 0 || lifecycle > 0 ? LogLevel.Information : LogLevel.Debug;
        var log = logs.CreateLogger("ChatRelay.Graph");
        if (log.IsEnabled(level))
            log.Log(level, "graph post: {Notices} notice(s){More}: {Delivered} delivered to {Sockets} socket(s) ({Lifecycle} lifecycle), {Offline} offline, {Unknown} unknown, {WrongClientState} wrong clientState, {OtherTenant} other tenant",
                post.Notices.Count, post.Capped ? " (more left unread)" : "", counts[(int)RelayHub.Outcome.Delivered], sockets, lifecycle,
                counts[(int)RelayHub.Outcome.Offline], counts[(int)RelayHub.Outcome.Unknown], counts[(int)RelayHub.Outcome.WrongClientState], counts[(int)RelayHub.Outcome.OtherTenant]);
        ctx.Response.StatusCode = StatusCodes.Status202Accepted;
    }

    /// <summary>The body's bytes, or null when it is longer than <paramref name="max"/> bytes.</summary>
    private static async Task<ArraySegment<byte>?> ReadAsync(HttpRequest request, int max, CancellationToken ct)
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
        return new ArraySegment<byte>(all.GetBuffer(), 0, (int)all.Length);
    }

    /// <summary>
    /// A Crew's socket: its Microsoft token checked first (401 without a good one, 503 when Microsoft's keys can't be
    /// read, 429 when the person has too many open), then the session. A refused sign-in is a Debug line, counted for the
    /// minute's line (<see cref="RelayTally"/>), and takes one of the minute's refused connects (<see cref="ConnectGate"/>).
    /// </summary>
    internal static async Task ListenAsync(HttpContext ctx, RelayHub hub, IRelayAuth auth, RelayOptions options, TimeProvider time, ILoggerFactory logs,
        RelayTally tally, ConnectGate gate)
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
            // Anyone can try (from every /64 of a routed /48): one line each would be a flood, so Debug, and the count.
            log.LogDebug("socket refused: {Why}", checkedIn.Why);
            if (checkedIn.Unavailable) tally.Count(Refusal.KeysUnreadable); // Microsoft's side, not the caller's: not against the cap
            else
            {
                tally.Count(Refusal.SignIn);
                gate.Refused();
            }
            ctx.Response.StatusCode = checkedIn.Unavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status401Unauthorized;
            return;
        }
        var (listener, refusal) = hub.Open(user.UserId, user.Expires);
        if (listener is null)
        {
            log.LogWarning("socket refused for {User}: {Refusal}", hub.LogName(user.UserId), refusal);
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
    /// One socket's life: hello registers its subscriptions (ready back; at most <see cref="RelayOptions.HellosPerMinute"/>),
    /// ping gets pong, token takes a fresh sign-in of the same person (else the socket closes); notices for the person go
    /// out as they come. Closed with <see cref="ChatRelayWire.ReconnectReason"/> after <see cref="RelayOptions.MaxSocketMinutes"/>
    /// (less up to a tenth, at random) whatever its sign-in says, so Crew connects again at once; closed when the sign-in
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
        var ends = heard + TimeSpan.FromMinutes(options.MaxSocketMinutes) * (1 - Random.Shared.NextDouble() / 10);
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
                // The lifetime first: whatever else holds then, Crew is told to come straight back.
                (closing, var status, var reason) =
                    now >= ends ? ("lifetime", WebSocketCloseStatus.EndpointUnavailable, ChatRelayWire.ReconnectReason)
                    : now > l.Expires + TimeSpan.FromMinutes(2) ? ("sign-in expired", WebSocketCloseStatus.PolicyViolation, "sign-in expired")
                    : now - heard > TimeSpan.FromSeconds(options.IdleSeconds) ? ("idle", WebSocketCloseStatus.PolicyViolation, "idle")
                    : ((string?)null, default(WebSocketCloseStatus), "");
                if (closing is null) continue;
                log.LogInformation("socket for {User} closing: {Why}", l.LogName, closing);
                // Close, then give Crew a moment to answer (the read loop ends on its answer) before cutting it off.
                await CloseOutputAsync(ws, status, reason);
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
                        if (!l.TakeHello(heard, options.HellosPerMinute)) await Send(ChatRelayWire.Error("Too many hellos: wait a minute."));
                        else if (hub.Register(l, subs) is { } why) await Send(ChatRelayWire.Error(why));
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
            // Closed by the watch (logged there) and Crew didn't answer in time.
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
