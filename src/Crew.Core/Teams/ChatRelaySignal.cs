using System.Net;
using System.Net.WebSockets;

namespace Crew.Core.Teams;

/// <summary>
/// A chat relay problem in words for the user (the relay refused the sign-in, Graph refused the subscription…).
/// <paramref name="notReady"/>: only the user or their organisation can fix it (Microsoft won't sign Crew in to the relay
/// yet, chat isn't allowed yet), so the relay waits quietly (<see cref="ChatSignalState.NotReady"/>) instead of trying
/// again and again. <paramref name="detail"/>: what Microsoft said, for the log.
/// </summary>
public sealed class ChatRelayException(string message, bool notReady = false, string? detail = null) : Exception(message)
{
    public bool NotReady { get; } = notReady;
    public string? Detail { get; } = detail;

    /// <summary>
    /// A refused sign-in, for the log: the error's kind, its code and Entra's AADSTS codes in <paramref name="message"/>
    /// (AADSTS65001 consent required, AADSTS650053 / AADSTS70011 no such scope…), none of the message's own text, which
    /// can name the account.
    /// </summary>
    public static string SignInDetail(string kind, string? code, string message)
    {
        var aadsts = System.Text.RegularExpressions.Regex.Matches(message, @"\bAADSTS\d{4,7}\b").Select(m => m.Value).Distinct();
        return string.Join(" ", new[] { kind, code ?? "" }.Concat(aadsts).Where(x => x.Length > 0));
    }
}

/// <summary>
/// Hears Teams chat changes through the Crew chat relay (server/ChatRelay): a WebSocket to the relay, signed in with
/// the user's Microsoft token for the relay; a Graph subscription to the user's chat messages that posts to the relay
/// (<see cref="ChatSubscription"/>); and the relay handing on each of Graph's notifications for that subscription
/// (ids only: Graph sends no message text without resource data). Each one is a <see cref="ChatChanged"/>; connecting,
/// and connecting again after a drop, is a catch-up (null), since notices for someone offline are dropped.
/// <para>
/// Keeps itself up: a ping every <see cref="PingEvery"/> (the relay answers; nothing heard for <see cref="Silence"/>
/// and it connects again), a fresh sign-in token every <see cref="TokenEvery"/>, the subscription checked at its renewal
/// time and at least every <see cref="CheckEvery"/> (<see cref="NextCheck"/>: renewed two-thirds into whatever life
/// Graph granted; a check Graph refused comes again later and later, <see cref="RetryCheck"/>, with no new hello while
/// the subscription is the same), and on a drop it tries again after 1 s, 2 s, 4 s … up to
/// <see cref="BackoffMax"/>. When the relay closes asking for a new connection (<see cref="ChatRelayWire.ReconnectReason"/>:
/// a socket open for its longest) it connects again at once, staying Up. Graph's lifecycle notices are answered:
/// reauthorizationRequired renews, subscriptionRemoved subscribes again, missed catches up.
/// </para>
/// <para>
/// Not ready (a <see cref="ChatRelayException"/> marked so: Microsoft won't sign Crew in to the relay until the
/// organisation has set it up, chat isn't allowed yet): <see cref="ChatSignalState.NotReady"/>, never Down; one line in
/// the log, and it tries again only every <see cref="NotReadyEvery"/> or when asked (<see cref="Retry"/>).
/// </para>
/// </summary>
public sealed class ChatRelaySignal : IChatSignal
{
    /// <summary>Opens the WebSocket to <paramref name="uri"/> with the sign-in token (<see cref="ConnectAsync"/> outside tests).</summary>
    public delegate Task<WebSocket> Connector(Uri uri, string token, CancellationToken ct);

    public static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(75);
    public static readonly TimeSpan ReadyWithin = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan TokenEvery = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MinCheck = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan BackoffMax = TimeSpan.FromMinutes(5);
    /// <summary>A second "reconnect" close sooner than this after the last one is treated as a drop (with the usual wait).</summary>
    public static readonly TimeSpan AskedAgainAfter = TimeSpan.FromMinutes(1);
    /// <summary>The wait between two tries while not ready: something only the user or IT can fix doesn't come quickly.</summary>
    public static readonly TimeSpan NotReadyEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);

    private readonly string _url;
    private readonly Func<CancellationToken, Task<string>> _token;
    private readonly ChatSubscription _subscription;
    private readonly Connector _connect;
    private readonly TimeProvider _time;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _wake;
    private bool _again;
    private ChatSubscriptionState? _current;

    /// <param name="relayUrl">The relay's public address (https://…), as Crew users are given it.</param>
    /// <param name="token">The user's sign-in token for the relay (a Microsoft token for Crew's own app registration).</param>
    public ChatRelaySignal(string relayUrl, Func<CancellationToken, Task<string>> token, ChatSubscription subscription,
        Connector? connect = null, TimeProvider? time = null, Action<string>? log = null)
    {
        _url = relayUrl.Trim().TrimEnd('/');
        _token = token;
        _subscription = subscription;
        _connect = connect ?? ConnectAsync;
        _time = time ?? TimeProvider.System;
        _log = log;
    }

    public event Action<string?>? ChatChanged;
    public event Action? StateChanged;
    public ChatSignalState State { get; private set; }
    public string? Problem { get; private set; }

    /// <summary>The background loop while started (tests wait on it).</summary>
    public Task? Running { get; private set; }

    /// <summary>The address Crew connects to: the relay's /listen, over wss (ws only for this PC, for trying it out).</summary>
    public static Uri ListenUri(string relayUrl)
    {
        var b = new UriBuilder(relayUrl.Trim().TrimEnd('/'));
        b.Scheme = b.Scheme == Uri.UriSchemeHttp ? "ws" : "wss";
        if (b.Port == 80 && b.Scheme == "ws" || b.Port == 443 && b.Scheme == "wss") b.Port = -1;
        b.Path = b.Path.TrimEnd('/') + ChatRelayWire.ListenPath;
        return b.Uri;
    }

    /// <summary>
    /// Why a relay address won't do, or null when it will: an https address (Graph posts only to https), http only for
    /// this PC (to try the relay out), no query or fragment.
    /// </summary>
    public static string? UrlError(string relayUrl)
    {
        if (!Uri.TryCreate(relayUrl.Trim(), UriKind.Absolute, out var u) || u.Host.Length == 0) return "Give the relay's address, like https://chat-relay.example.com";
        if (u.Scheme != Uri.UriSchemeHttps && !(u.Scheme == Uri.UriSchemeHttp && u.IsLoopback)) return "The relay's address must start with https://";
        if (u.Query.Length > 0 || u.Fragment.Length > 0) return "The relay's address has no ? or # part.";
        return null;
    }

    /// <summary>
    /// When to check the subscription next, from <paramref name="now"/>: at its renewal time
    /// (<see cref="ChatSubscriptionState.RenewAt"/>, which follows the life Graph actually granted), or in
    /// <see cref="CheckEvery"/> when that is sooner; never sooner than <see cref="MinCheck"/>.
    /// </summary>
    public static DateTimeOffset NextCheck(DateTimeOffset now, ChatSubscriptionState? subscription)
    {
        var at = now + CheckEvery;
        if (subscription is not null && subscription.RenewAt < at) at = subscription.RenewAt;
        return at < now + MinCheck ? now + MinCheck : at;
    }

    /// <summary>
    /// When to check again after Graph refused (<paramref name="refused"/>, the <paramref name="refusals"/>th check in a
    /// row): a renewal of the running subscription when the subscription says it may be tried again (its RetryAfter: it
    /// backs off by itself, <see cref="ChatSubscription.RetryAt"/>); no subscription at all, after
    /// <see cref="ChatSubscription.RetryWait"/> (2, 4, 8 … 30 minutes) or Graph's Retry-After when longer. Never sooner
    /// than <see cref="MinCheck"/>.
    /// </summary>
    public static DateTimeOffset RetryCheck(DateTimeOffset now, ChatResult<ChatSubscriptionState> refused, int refusals)
    {
        var wait = refused.Value is not null && refused.RetryAfter is { } kept ? kept : ChatSubscription.RetryWait(refusals);
        if (refused.Value is null && refused.RetryAfter > wait) wait = refused.RetryAfter.Value;
        return now + (wait < MinCheck ? MinCheck : wait);
    }

    /// <summary>The wait before connecting again after a drop: 1 s, 2 s, 4 s … <see cref="BackoffMax"/> at most, give or take a fifth (<paramref name="jitter"/> 0–1).</summary>
    public static TimeSpan Backoff(int attempt, double jitter)
    {
        var seconds = Math.Min(Math.Pow(2, Math.Clamp(attempt, 0, 20)), BackoffMax.TotalSeconds);
        return TimeSpan.FromSeconds(Math.Min(seconds * (0.8 + 0.4 * Math.Clamp(jitter, 0, 1)), BackoffMax.TotalSeconds));
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_cts is not null) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            Set(ChatSignalState.Connecting, null);
            Running = Task.Run(() => LoopAsync(ct));
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _cts;
            _cts = null;
            _again = false;
        }
        if (cts is null) return;
        cts.Cancel();
        Set(ChatSignalState.Off, null);
    }

    /// <summary>
    /// Tries again now when it waits (Down, NotReady): the user may have fixed what was missing (Settings saved, Test,
    /// chat allowed). During a try, the wait after it is skipped; while up, nothing.
    /// </summary>
    public void Retry()
    {
        CancellationTokenSource? wake;
        lock (_gate)
        {
            if (_cts is null) return;
            wake = _wake;
            if (wake is null)
            {
                if (State != ChatSignalState.Up) _again = true;
                return;
            }
        }
        _log?.Invoke("chat relay: asked to try again now");
        // Off the caller's thread (the UI's): the loop carries on from the cancelled wait.
        _ = Task.Run(() =>
        {
            try { wake.Cancel(); }
            catch (ObjectDisposedException) { } // the wait just ended on its own
        });
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var attempt = 0;
        DateTimeOffset? lastAsked = null;
        string? toldNotReady = null; // logged once, not at every try
        while (!ct.IsCancellationRequested)
        {
            var wasUp = false;
            string? why = null;
            ChatRelayException? notReady = null;
            try
            {
                var end = await SessionAsync(ct);
                wasUp = end.WasUp;
                why = "The chat relay closed the connection.";
                // The relay ends sockets after some hours and asks for a new one: connect again at once, still Up (no drop
                // to show). Only once a minute, so a relay that keeps asking gets the usual wait.
                var now = _time.GetUtcNow();
                if (end.WasUp && end.AskedToReconnect && (lastAsked is null || now - lastAsked >= AskedAgainAfter))
                {
                    lastAsked = now;
                    attempt = 0;
                    _log?.Invoke("chat relay: the relay asked Crew to connect again");
                    continue;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (ChatRelayException ex) when (ex.NotReady)
            {
                why = ex.Message;
                notReady = ex;
            }
            catch (ChatRelayException ex) { why = ex.Message; }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or InvalidDataException or OperationCanceledException or TimeoutException)
            {
                why = $"Can't reach the chat relay ({Short(ex)}).";
            }
            catch (Exception ex)
            {
                why = "The chat relay connection failed: " + Short(ex);
                _log?.Invoke("chat relay: " + ex);
            }
            if (ct.IsCancellationRequested) break;
            if (notReady is not null)
            {
                // Only the user or their organisation can fix it: quiet (no Down, so no toast), one line in the log,
                // and the next try in an hour or when asked.
                var said = notReady.Detail is { } d ? $"{why} {d}" : why;
                if (said != toldNotReady) _log?.Invoke($"chat relay: not ready ({said}); again in {NotReadyEvery.TotalMinutes:0} min or when asked");
                toldNotReady = said;
                attempt = 0;
                Set(ChatSignalState.NotReady, why, ct);
                if (!await WaitAsync(NotReadyEvery, ct)) break;
                continue;
            }
            toldNotReady = null;
            if (wasUp) attempt = 0;
            var wait = Backoff(attempt++, Random.Shared.NextDouble());
            _log?.Invoke($"chat relay: down ({why}); again in {wait.TotalSeconds:0} s");
            Set(ChatSignalState.Down, why, ct);
            if (!await WaitAsync(wait, ct)) break;
            Set(ChatSignalState.Connecting, why, ct);
        }
    }

    /// <summary>Waits <paramref name="wait"/>, or less when <see cref="Retry"/> is called. False once stopped.</summary>
    private async Task<bool> WaitAsync(TimeSpan wait, CancellationToken ct)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate)
        {
            if (_again)
            {
                _again = false;
                return !ct.IsCancellationRequested;
            }
            _wake = wake;
        }
        try { await Task.Delay(wait, _time, wake.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } // Retry
        catch (OperationCanceledException) { return false; }
        finally
        {
            lock (_gate)
                if (ReferenceEquals(_wake, wake)) _wake = null;
        }
        return true;
    }

    /// <summary>How a connection ended: whether it got as far as ready (then the next try is quick), and whether the relay asked for a new one.</summary>
    private readonly record struct SessionEnd(bool WasUp, bool AskedToReconnect);

    /// <summary>One connection, until it drops.</summary>
    private async Task<SessionEnd> SessionAsync(CancellationToken ct)
    {
        var token = await _token(ct);
        using var ws = await _connect(ListenUri(_url), token, ct);
        var sub = await _subscription.EnsureAsync(_url, ct);
        // A renewal Graph refused keeps the running subscription (Value, not Ok): connected with it all the same.
        if (sub.Value is null) throw new ChatRelayException(SubscribeProblem(sub));
        lock (_gate) _current = sub.Value;
        await SendAsync(ws, ChatRelayWire.Hello([sub.Value.Registration]), ct);

        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var opened = _time.GetUtcNow();
        var heard = opened;
        var ready = false;
        string? dropped = null;
        var timers = TimersAsync();
        try
        {
            while (await ChatRelayWire.ReceiveAsync(ws, ct) is { } text)
            {
                heard = _time.GetUtcNow();
                switch (ChatRelayWire.Read(text))
                {
                    case { Type: "ready" } when !ready:
                        ready = true;
                        _log?.Invoke("chat relay: connected");
                        Set(ChatSignalState.Up, null, ct);
                        ChatChanged?.Invoke(null); // whatever came while not connected
                        break;
                    case { Type: "notice", Notice: { } n }:
                        await NoticeAsync(ws, n, ct);
                        break;
                    case { Type: "error", Message: var m }:
                        _log?.Invoke("chat relay: the relay says: " + m);
                        if (!ready) throw new ChatRelayException("The chat relay refused Crew: " + m);
                        break;
                }
            }
        }
        catch (Exception) when (dropped is not null && !ct.IsCancellationRequested)
        {
            throw new ChatRelayException(dropped);
        }
        finally
        {
            session.Cancel();
            try { await timers; } catch (OperationCanceledException) { }
        }
        if (dropped is not null) throw new ChatRelayException(dropped);
        return new SessionEnd(ready, ChatRelayWire.AsksToReconnect(ws));

        // Pings, the silence watch, the token and the subscription, beside the reads.
        async Task TimersAsync()
        {
            var nextPing = opened + PingEvery;
            var nextToken = opened + TokenEvery;
            var refusals = sub.Ok ? 0 : 1; // checks Graph refused in a row
            var nextCheck = sub.Ok ? NextCheck(opened, sub.Value) : RetryCheck(opened, sub, refusals);
            while (!session.Token.IsCancellationRequested)
            {
                await Task.Delay(Tick, _time, session.Token);
                var now = _time.GetUtcNow();
                if (!ready && now - opened > ReadyWithin) { Drop("The chat relay didn't answer."); return; }
                if (now - heard > Silence) { Drop("The chat relay stopped answering."); return; }
                try
                {
                    if (now >= nextPing)
                    {
                        nextPing = now + PingEvery;
                        await SendAsync(ws, ChatRelayWire.Ping(), session.Token);
                    }
                    if (now >= nextToken)
                    {
                        nextToken = now + TokenEvery;
                        await SendAsync(ws, ChatRelayWire.TokenFrame(await _token(session.Token)), session.Token);
                    }
                    if (now >= nextCheck)
                    {
                        nextCheck = now + MinCheck; // should the check itself throw
                        var again = await _subscription.EnsureAsync(_url, session.Token);
                        // The relay hears only of a new subscription: a kept one (renewed or not) is no new hello.
                        if (again.Value is { } kept) await Registered(ws, kept, session.Token);
                        if (again.Ok)
                        {
                            refusals = 0;
                            nextCheck = NextCheck(now, again.Value);
                        }
                        else
                        {
                            nextCheck = RetryCheck(now, again, ++refusals);
                            // A refused renewal is logged by the subscription; no subscription at all, here.
                            if (again.Value is null) _log?.Invoke($"chat relay: subscription check: {again.Problem}; again in {(nextCheck - now).TotalMinutes:0} min");
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Drop("The chat relay connection failed: " + Short(ex));
                    return;
                }
            }
        }

        void Drop(string why)
        {
            dropped = why;
            ws.Abort();
        }
    }

    private async Task NoticeAsync(WebSocket ws, ChatRelayWire.Notice n, CancellationToken ct)
    {
        if (n.LifecycleEvent is not { } lifecycle)
        {
            // The relay hands on only this user's notices (from this PC's subscription or the user's other Crew's).
            ChatChanged?.Invoke(n.ChatId);
            return;
        }
        ChatSubscriptionState? current;
        lock (_gate) current = _current;
        if (n.SubscriptionId != current?.Id) return; // another PC's subscription: that Crew answers it
        _log?.Invoke("chat relay: Graph says " + lifecycle);
        if (lifecycle == ChatRelayWire.Missed)
        {
            ChatChanged?.Invoke(null);
            return;
        }
        var after = await _subscription.LifecycleAsync(lifecycle, _url, ct);
        if (after.Ok) await Registered(ws, after.Value!, ct);
        else _log?.Invoke($"chat relay: {lifecycle}: {after.Problem}");
        if (lifecycle == ChatRelayWire.SubscriptionRemoved) ChatChanged?.Invoke(null); // what came between
    }

    /// <summary>The subscription after a check: when it is a new one, the relay is told.</summary>
    private async Task Registered(WebSocket ws, ChatSubscriptionState state, CancellationToken ct)
    {
        bool changed;
        lock (_gate)
        {
            changed = _current?.Id != state.Id;
            _current = state;
        }
        if (changed) await SendAsync(ws, ChatRelayWire.Hello([state.Registration]), ct);
    }

    private async Task SendAsync(WebSocket ws, string text, CancellationToken ct)
    {
        await _send.WaitAsync(ct);
        try { await ChatRelayWire.SendAsync(ws, text, ct); }
        finally { _send.Release(); }
    }

    /// <summary>The real connection: a ClientWebSocket with the token in the Authorization header, 20 s to connect.</summary>
    public static async Task<WebSocket> ConnectAsync(Uri uri, string token, CancellationToken ct)
    {
        var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", "Bearer " + token);
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        ws.Options.CollectHttpResponseDetails = true;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await ws.ConnectAsync(uri, limit.Token);
            return ws;
        }
        catch (WebSocketException) when (ws.HttpStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // The organisation's setup, not a passing fault: not ready (quiet) until it is done.
            var status = (int)ws.HttpStatusCode;
            ws.Dispose();
            throw new ChatRelayException("The chat relay didn't accept your Microsoft sign-in. Your organisation may need to set Crew's app registration up for the relay (see the README).",
                notReady: true, detail: $"the relay answered {status}");
        }
        catch (WebSocketException) when (ws.HttpStatusCode == HttpStatusCode.TooManyRequests && ws.HttpResponseHeaders?.ContainsKey("Retry-After") == true)
        {
            // The relay's limit on connects from one address (an office behind one NAT, after a relay restart).
            ws.Dispose();
            throw new ChatRelayException("The chat relay is busy. Crew connects again in a moment.");
        }
        catch (WebSocketException) when (ws.HttpStatusCode == HttpStatusCode.TooManyRequests)
        {
            ws.Dispose();
            throw new ChatRelayException("The chat relay has too many Crew windows open for you. Close one and Crew connects again.");
        }
        catch (WebSocketException) when (ws.HttpStatusCode is { } status && status != 0)
        {
            ws.Dispose();
            throw new ChatRelayException($"The chat relay answered {(int)status}: is the address right?");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ws.Dispose();
            throw new ChatRelayException("The chat relay didn't answer in 20 s.");
        }
        catch
        {
            ws.Dispose();
            throw;
        }
    }

    private static string SubscribeProblem(ChatResult<ChatSubscriptionState> r) => r.Problem switch
    {
        ChatProblem.Forbidden => "Teams refused the chat subscription: Crew needs Chat.Read or Chat.ReadWrite for your account.",
        ChatProblem.SignedOut or ChatProblem.NeedsSignIn => "Sign in to Microsoft again (Settings → Microsoft).",
        ChatProblem.Throttled => "Teams asks Crew to slow down; the chat relay connects again later.",
        _ => "Teams couldn't send notifications to the chat relay: " + (r.Error ?? r.Problem.ToString()),
    };

    private static string Short(Exception ex) => ex.Message.Length > 160 ? ex.Message[..160] + "…" : ex.Message;

    /// <summary>A new state; from the loop (<paramref name="ct"/> its token) only while it still runs, so a stopped loop can't
    /// say Down after Off.</summary>
    private void Set(ChatSignalState state, string? problem, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (ct.IsCancellationRequested || State == state && Problem == problem) return;
            State = state;
            Problem = problem;
        }
        StateChanged?.Invoke();
    }
}
