using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Crew.Core.Browser;

/// <summary>
/// One action an agent asks of Crew's browser (the MCP tool "browser"): Crew's browser, a real Chromium (WebView2) with
/// its own profile kept between runs (cookies, local storage, IndexedDB, sign-ins), in tabs (Crew's Browser tabs, and a
/// project's run in the Git tab's files), that the agent drives through the DevTools protocol. <see cref="Actions"/>
/// lists them; the fields each takes are in the tool's description.
/// </summary>
public sealed record BrowserCall(string Action)
{
    public const string Actions = "open, snapshot, click, double_click, right_click, type, press, select, check, uncheck, upload, drag, " +
        "scroll, hover, wait, find, eval, inspect, console, network, request, route, unroute, routes, add_script, remove_script, storage, set_storage, " +
        "cookies, set_cookie, delete_cookies, clear_storage, dialog, emulate, performance, downloads, screenshot, tabs, new_tab, switch_tab, " +
        "close_tab, back, forward, reload, devtools";

    /// <summary>The tab to act on (t2); null: the one in front.</summary>
    public string? Tab { get; init; }
    public string? Url { get; init; }
    public string? Target { get; init; }
    /// <summary>drag: where to drop (a ref, a selector, text=…).</summary>
    public string? To { get; init; }
    public double? X { get; init; }
    public double? Y { get; init; }
    public string? Text { get; init; }
    public string? Key { get; init; }
    public string? Script { get; init; }
    public bool Submit { get; init; }
    public int? Ms { get; init; }
    public string? Name { get; init; }
    public string? Value { get; init; }
    public string? Domain { get; init; }
    public string? Path { get; init; }
    public bool HttpOnly { get; init; }
    public bool Secure { get; init; }
    public double? Expires { get; init; }
    public bool Clear { get; init; }
    public bool Full { get; init; }
    /// <summary>request: a request's id; unroute: a route's; remove_script: a script's.</summary>
    public string? Id { get; init; }
    /// <summary>upload: the files' paths.</summary>
    public IReadOnlyList<string>? Files { get; init; }
    /// <summary>dialog: accept (true) or dismiss (false).</summary>
    public bool? Accept { get; init; }
    /// <summary>route: the answer's status; with body or headers it answers the request itself.</summary>
    public int? Status { get; init; }
    public string? Body { get; init; }
    /// <summary>route: headers (the answer's when it answers, else added to the request).</summary>
    public JsonElement? Headers { get; init; }
    /// <summary>route: fail the matching requests.</summary>
    public bool Block { get; init; }
    /// <summary>emulate: what to pretend (<see cref="BrowserEmulation"/>).</summary>
    public JsonElement? Options { get; init; }
    /// <summary>storage, set_storage: sessionStorage instead of localStorage.</summary>
    public bool Session { get; init; }
    /// <summary>wait: until the network is quiet.</summary>
    public bool Idle { get; init; }

    /// <summary>Actions that act on the page as a person would: its tab comes to the front so the developer sees them.</summary>
    public bool Shows => Action is "open" or "navigate" or "goto" or "click" or "double_click" or "right_click" or "type" or "press" or "select"
        or "check" or "uncheck" or "upload" or "drag" or "scroll" or "hover" or "screenshot" or "back" or "forward" or "reload" or "switch_tab" or "new_tab" or "find";

    /// <summary>Actions that only read what Crew kept, so they run even while a dialog holds the page.</summary>
    public bool Reads => Action is "console" or "network" or "request" or "tabs" or "downloads" or "dialog" or "routes" or "unroute" or "devtools"
        or "new_tab" or "switch_tab" or "close_tab";
}

/// <summary>
/// What an action gives back: text for the agent, and a screenshot's file when it took one, with the picture itself as a
/// JPEG small enough for a model (null: too long a page to read at that size).
/// </summary>
public sealed record BrowserReply(string Text, string? Image = null, byte[]? Picture = null);

/// <summary>A console line (console.log, an uncaught exception, a browser warning) of the page, with its stack when it threw.</summary>
public sealed record BrowserConsoleEntry(DateTimeOffset At, string Level, string Text, string? Where = null, string? Stack = null);

/// <summary>A request the page made: its method, address, resource type, headers, and how it ended.</summary>
public sealed class BrowserRequest
{
    public required string Id { get; init; }
    public required string Method { get; init; }
    public required string Url { get; init; }
    public string Type { get; init; } = "";
    public DateTimeOffset At { get; init; }
    /// <summary>DevTools' clock (seconds) when it was sent, for how long it took.</summary>
    public double Sent { get; init; }
    public IReadOnlyDictionary<string, string> RequestHeaders { get; init; } = new Dictionary<string, string>();
    /// <summary>The body it sent, when DevTools gave it (small ones); <see cref="HasBody"/> says there was one.</summary>
    public string? PostData { get; init; }
    public bool HasBody { get; init; }
    public int Status { get; set; }
    public string? StatusText { get; set; }
    public string? MimeType { get; set; }
    public IReadOnlyDictionary<string, string> ResponseHeaders { get; set; } = new Dictionary<string, string>();
    public string? Remote { get; set; }
    public bool FromCache { get; set; }
    public string? Failed { get; set; }
    public bool Done { get; set; }
    /// <summary>Bytes it took on the wire, once done.</summary>
    public long Size { get; set; }
    /// <summary>How long it took, once done (ms).</summary>
    public int Ms { get; set; }
    /// <summary>A redirect's next hop is a new request with the same id: this one ended there.</summary>
    public bool Redirected { get; set; }
}

/// <summary>
/// The page's console and network as the DevTools protocol reports them (Runtime.consoleAPICalled,
/// Runtime.exceptionThrown, Log.entryAdded, Network.*), kept for the agent: the last 500 console lines and 300 requests.
/// </summary>
public sealed class BrowserLog
{
    public const int MaxConsole = 500, MaxRequests = 300, MaxLine = 2000, MaxStack = 10, MaxPostData = 20_000;
    private readonly object _gate = new();
    private readonly List<BrowserConsoleEntry> _console = [];
    private readonly List<BrowserRequest> _requests = [];
    private readonly Dictionary<string, BrowserRequest> _byId = [];
    private DateTimeOffset _navigatedAt = DateTimeOffset.MinValue;

    /// <summary>Errors since the log was last cleared (an uncaught exception, console.error, a failed request).</summary>
    public int Errors { get; private set; }

    /// <summary>When a request last started or ended: the network is idle once nothing is in flight for a while after.</summary>
    public DateTimeOffset LastActivity { get; private set; } = DateTimeOffset.MinValue;

    public event Action? Changed;

    /// <summary>Takes one DevTools event (its method name and params JSON). Unknown ones are ignored.</summary>
    public void Take(string method, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var p = doc.RootElement;
            lock (_gate)
            {
                switch (method)
                {
                    case "Runtime.consoleAPICalled": Console(p); break;
                    case "Runtime.exceptionThrown": Exception(p); break;
                    case "Log.entryAdded": Entry(p); break;
                    case "Network.requestWillBeSent": Request(p); break;
                    case "Network.responseReceived": Response(p); break;
                    case "Network.requestServedFromCache": if (Find(p) is { } cached) cached.FromCache = true; break;
                    case "Network.loadingFinished": Finished(p); break;
                    case "Network.loadingFailed": Failed(p); break;
                    default: return;
                }
            }
            Changed?.Invoke();
        }
        // Any failure drops the one event: it runs inside a WebView2 event, where an exception ends the app.
        catch (Exception) { }
    }

    /// <summary>The page started over (a navigation): the console notes it; requests still in flight no longer count for idle.</summary>
    public void Navigated(string url)
    {
        lock (_gate)
        {
            Add(new BrowserConsoleEntry(DateTimeOffset.Now, "nav", "→ " + url));
            _navigatedAt = DateTimeOffset.Now;
        }
        Changed?.Invoke();
    }

    /// <summary>A line Crew adds itself (a dialog the page opened, a download).</summary>
    public void Note(string level, string text)
    {
        lock (_gate) Add(new BrowserConsoleEntry(DateTimeOffset.Now, level, text));
        Changed?.Invoke();
    }

    public void ClearConsole() { lock (_gate) { _console.Clear(); Errors = 0; } Changed?.Invoke(); }
    public void ClearNetwork() { lock (_gate) { _requests.Clear(); _byId.Clear(); } Changed?.Invoke(); }

    public IReadOnlyList<BrowserConsoleEntry> Console() { lock (_gate) return [.. _console]; }
    public IReadOnlyList<BrowserRequest> Requests() { lock (_gate) return [.. _requests]; }
    public BrowserRequest? Request(string id) { lock (_gate) return _requests.LastOrDefault(r => r.Id == id); }

    /// <summary>
    /// Requests of this page still loading, leaving out those that never end on their own (a WebSocket, an
    /// EventSource, a long poll: anything open for over 15 s).
    /// </summary>
    public int InFlight(DateTimeOffset now)
    {
        lock (_gate)
            return _requests.Count(r => !r.Done && r.At >= _navigatedAt && r.Type is not ("WebSocket" or "EventSource") && now - r.At < TimeSpan.FromSeconds(15));
    }

    /// <summary>Whether the network has been quiet (nothing in flight) for <paramref name="quiet"/>.</summary>
    public bool Idle(DateTimeOffset now, TimeSpan quiet) => InFlight(now) == 0 && now - LastActivity >= quiet;

    private void Add(BrowserConsoleEntry e)
    {
        _console.Add(e with { Text = e.Text.Length > MaxLine ? e.Text[..MaxLine] + "…" : e.Text });
        if (_console.Count > MaxConsole) _console.RemoveRange(0, _console.Count - MaxConsole);
        if (e.Level == "error") Errors++;
    }

    private void Console(JsonElement p)
    {
        var type = S(p, "type");
        var level = type switch { "error" or "assert" => "error", "warning" => "warn", "info" => "info", "debug" => "debug", _ => "log" };
        var args = p.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(Remote).ToList() : [];
        Add(new BrowserConsoleEntry(DateTimeOffset.Now, level, string.Join(" ", args), Frame(p), level == "error" ? Stack(p) : null));
    }

    private void Exception(JsonElement p)
    {
        if (!p.TryGetProperty("exceptionDetails", out var d)) return;
        var text = d.TryGetProperty("exception", out var ex) && ex.TryGetProperty("description", out var desc) && desc.ValueKind == JsonValueKind.String
            ? desc.GetString()! : S(d, "text");
        // V8's description already holds the stack ("TypeError: …\n    at f (url:1:2)"): the first line is the message.
        var lines = text.Split('\n');
        var where = S(d, "url") is { Length: > 0 } u ? $"{u}:{I(d, "lineNumber") + 1}:{I(d, "columnNumber") + 1}" : null;
        var stack = lines.Length > 1 ? string.Join("\n", lines.Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0).Take(MaxStack)) : Stack(d);
        Add(new BrowserConsoleEntry(DateTimeOffset.Now, "error", "Uncaught " + lines[0].TrimEnd(), where, stack is { Length: > 0 } ? stack : null));
    }

    private void Entry(JsonElement p)
    {
        if (!p.TryGetProperty("entry", out var e)) return;
        var level = S(e, "level") switch { "error" => "error", "warning" => "warn", "verbose" => "debug", _ => "info" };
        var where = S(e, "url") is { Length: > 0 } u ? u + (e.TryGetProperty("lineNumber", out _) ? ":" + (I(e, "lineNumber") + 1) : "") : null;
        Add(new BrowserConsoleEntry(DateTimeOffset.Now, level, S(e, "text"), where));
    }

    private void Request(JsonElement p)
    {
        if (!p.TryGetProperty("request", out var r)) return;
        var id = S(p, "requestId");
        var url = S(r, "url");
        if (url.StartsWith("data:", StringComparison.Ordinal)) return;
        LastActivity = DateTimeOffset.Now;
        // A redirect reuses the id: the hop before ended with the redirect's status; the new hop is the request now.
        if (p.TryGetProperty("redirectResponse", out var redirect) && _byId.GetValueOrDefault(id) is { } before)
        {
            before.Status = I(redirect, "status");
            before.StatusText = S(redirect, "statusText");
            before.ResponseHeaders = Headers(redirect);
            before.Redirected = before.Done = true;
        }
        var post = S(r, "postData");
        var req = new BrowserRequest
        {
            Id = id, Method = S(r, "method"), Url = url, Type = S(p, "type"), At = DateTimeOffset.Now, Sent = D(p, "timestamp"),
            RequestHeaders = Headers(r), PostData = post.Length == 0 ? null : post.Length > MaxPostData ? post[..MaxPostData] + "…" : post,
            HasBody = post.Length > 0 || (r.TryGetProperty("hasPostData", out var h) && h.ValueKind == JsonValueKind.True),
        };
        _byId[id] = req;
        _requests.Add(req);
        if (_requests.Count > MaxRequests)
        {
            foreach (var old in _requests.Take(_requests.Count - MaxRequests)) if (_byId.GetValueOrDefault(old.Id) == old) _byId.Remove(old.Id);
            _requests.RemoveRange(0, _requests.Count - MaxRequests);
        }
    }

    private void Response(JsonElement p)
    {
        if (Find(p) is not { } req || !p.TryGetProperty("response", out var r)) return;
        req.Status = I(r, "status");
        req.StatusText = S(r, "statusText");
        req.MimeType = S(r, "mimeType");
        req.ResponseHeaders = Headers(r);
        if (S(r, "remoteIPAddress") is { Length: > 0 } ip) req.Remote = ip + (r.TryGetProperty("remotePort", out _) ? ":" + I(r, "remotePort") : "");
        if (r.TryGetProperty("fromDiskCache", out var fc) && fc.ValueKind == JsonValueKind.True) req.FromCache = true;
        if (req.Status >= 400) Errors++;
    }

    private void Finished(JsonElement p)
    {
        LastActivity = DateTimeOffset.Now;
        if (Find(p) is not { } req) return;
        req.Done = true;
        req.Size = (long)D(p, "encodedDataLength");
        Took(req, p);
    }

    private void Failed(JsonElement p)
    {
        LastActivity = DateTimeOffset.Now;
        if (Find(p) is not { } req) return;
        var why = S(p, "errorText");
        if (p.TryGetProperty("canceled", out var c) && c.ValueKind == JsonValueKind.True) why = "canceled";
        if (S(p, "blockedReason") is { Length: > 0 } blocked) why = $"{(why.Length > 0 ? why + " " : "")}(blocked: {blocked})";
        req.Failed = string.IsNullOrEmpty(why) ? "failed" : why;
        req.Done = true;
        Took(req, p);
        if (why != "canceled") Errors++;
    }

    private static void Took(BrowserRequest req, JsonElement p)
    {
        var end = D(p, "timestamp");
        if (end > 0 && req.Sent > 0 && end >= req.Sent) req.Ms = (int)Math.Round((end - req.Sent) * 1000);
    }

    private BrowserRequest? Find(JsonElement p) => _byId.GetValueOrDefault(S(p, "requestId"));

    private static IReadOnlyDictionary<string, string> Headers(JsonElement e)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (e.TryGetProperty("headers", out var h) && h.ValueKind == JsonValueKind.Object)
            foreach (var x in h.EnumerateObject()) d[x.Name] = x.Value.ValueKind == JsonValueKind.String ? x.Value.GetString()! : x.Value.GetRawText();
        return d;
    }

    private static string? Frame(JsonElement p)
    {
        if (!p.TryGetProperty("stackTrace", out var st) || !st.TryGetProperty("callFrames", out var frames) || frames.GetArrayLength() == 0) return null;
        var f = frames[0];
        return S(f, "url") is { Length: > 0 } u ? $"{u}:{I(f, "lineNumber") + 1}" : null;
    }

    /// <summary>A stackTrace's frames, one "at fn (url:line:col)" a line.</summary>
    private static string? Stack(JsonElement p)
    {
        if (!p.TryGetProperty("stackTrace", out var st) || !st.TryGetProperty("callFrames", out var frames) || frames.GetArrayLength() == 0) return null;
        return string.Join("\n", frames.EnumerateArray().Take(MaxStack).Select(f =>
            $"at {(S(f, "functionName") is { Length: > 0 } fn ? fn : "(anonymous)")} ({S(f, "url")}:{I(f, "lineNumber") + 1}:{I(f, "columnNumber") + 1})"));
    }

    /// <summary>A console argument as DevTools gives it (a RemoteObject): its value, or its preview, or its description.</summary>
    public static string Remote(JsonElement o)
    {
        if (o.TryGetProperty("value", out var v))
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString()!,
                JsonValueKind.Null => "null",
                _ => v.GetRawText(),
            };
        if (S(o, "unserializableValue") is { Length: > 0 } un) return un;
        if (o.TryGetProperty("preview", out var pr) && pr.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
        {
            var array = S(pr, "subtype") == "array";
            var parts = props.EnumerateArray().Select(x => array ? S(x, "value") : $"{S(x, "name")}: {(S(x, "type") == "string" ? $"\"{S(x, "value")}\"" : S(x, "value"))}");
            var more = pr.TryGetProperty("overflow", out var of) && of.ValueKind == JsonValueKind.True ? ", …" : "";
            return array ? $"[{string.Join(", ", parts)}{more}]" : $"{{{string.Join(", ", parts)}{more}}}";
        }
        return S(o, "description") is { Length: > 0 } d ? d : S(o, "type");
    }

    private static string S(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()! : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "" : "";

    private static int I(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? (int)d : 0;

    private static double D(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : 0;

    // ---------------------------------------------------------------- what the agent reads

    /// <summary>
    /// The console for the agent: the last <paramref name="max"/> lines, oldest first, errors marked, an exception's
    /// stack under it; only lines holding <paramref name="filter"/> (in their level, text or place) when given.
    /// </summary>
    public string ConsoleText(int max = 200, string? filter = null)
    {
        var all = Console();
        if (all.Count == 0) return "The console is empty.";
        string Line(BrowserConsoleEntry e) => $"[{e.At:HH:mm:ss}] {e.Level.ToUpperInvariant()} {e.Text}{(e.Where is { } w ? $"  ({w})" : "")}";
        var shown = filter is { Length: > 0 } f ? all.Where(e => Line(e).Contains(f, StringComparison.OrdinalIgnoreCase)).ToList() : all;
        if (shown.Count == 0) return $"No console line has \"{filter}\" (of {all.Count}).";
        var b = new StringBuilder();
        if (shown.Count > max) b.AppendLine($"(the last {max} of {shown.Count} lines)");
        foreach (var e in shown.TakeLast(max))
        {
            b.AppendLine(Line(e));
            if (e.Stack is { } stack) foreach (var s in stack.Split('\n')) b.AppendLine("    " + s);
        }
        return b.ToString().TrimEnd();
    }

    /// <summary>
    /// The requests for the agent: the last <paramref name="max"/>, each with its id (for request), status, type, time
    /// and size; only failures and errors when <paramref name="problems"/>, only addresses holding <paramref name="filter"/>.
    /// </summary>
    public string NetworkText(int max = 100, bool problems = false, string? filter = null)
    {
        var all = Requests();
        IEnumerable<BrowserRequest> pick = all;
        if (problems) pick = pick.Where(r => r.Failed is not null && r.Failed != "canceled" || r.Status >= 400);
        if (filter is { Length: > 0 } f) pick = pick.Where(r => r.Url.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Method.Equals(f, StringComparison.OrdinalIgnoreCase) || r.Type.Equals(f, StringComparison.OrdinalIgnoreCase));
        var shown = pick.ToList();
        if (shown.Count == 0) return filter is { Length: > 0 } ? $"No request matches \"{filter}\"." : problems ? "No request failed." : "No requests yet.";
        var b = new StringBuilder();
        if (shown.Count > max) b.AppendLine($"(the last {max} of {shown.Count})");
        foreach (var r in shown.TakeLast(max))
        {
            var end = r.Failed is { } fail ? "FAILED " + fail : r.Status > 0 ? r.Status.ToString(CultureInfo.InvariantCulture) : r.Done ? "done" : "pending";
            var facts = new List<string>();
            if (r.MimeType is { Length: > 0 } m) facts.Add(m);
            if (r.Ms > 0) facts.Add(r.Ms + " ms");
            if (r.Size > 0) facts.Add(Bytes(r.Size));
            if (r.FromCache) facts.Add("cache");
            if (r.Redirected && r.ResponseHeaders.TryGetValue("location", out var to)) facts.Add("→ " + to);
            b.AppendLine($"[{r.Id}] {r.Method} {end} {r.Type} {r.Url}{(facts.Count > 0 ? "  " + string.Join(" · ", facts) : "")}");
        }
        return b.ToString().TrimEnd();
    }

    public static string Bytes(long n) => n switch
    {
        < 1024 => $"{n} B",
        < 1024 * 1024 => (n / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        _ => (n / 1024.0 / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
    };

    /// <summary>One request in full for the agent: its headers both ways, what it sent, and <paramref name="body"/> (its answer) when read.</summary>
    public static string RequestText(BrowserRequest r, string? body)
    {
        var b = new StringBuilder();
        b.AppendLine($"{r.Method} {r.Url}");
        var end = r.Failed is { } f ? "FAILED " + f : r.Status > 0 ? $"{r.Status} {r.StatusText}".TrimEnd() : r.Done ? "done" : "pending";
        b.AppendLine($"{end} · {r.Type}{(r.Ms > 0 ? $" · {r.Ms} ms" : "")}{(r.Size > 0 ? " · " + Bytes(r.Size) : "")}{(r.Remote is { } ip ? " · " + ip : "")}{(r.FromCache ? " · from cache" : "")}");
        b.AppendLine("Request headers:");
        foreach (var (k, v) in r.RequestHeaders) b.AppendLine($"  {k}: {v}");
        if (r.HasBody) b.AppendLine("Request body:").AppendLine(r.PostData ?? "(not kept: too big)");
        if (r.ResponseHeaders.Count > 0)
        {
            b.AppendLine("Response headers:");
            foreach (var (k, v) in r.ResponseHeaders) b.AppendLine($"  {k}: {v}");
        }
        if (body is not null) b.AppendLine("Response body:").Append(body);
        return b.ToString().TrimEnd();
    }

    /// <summary>
    /// Network.getResponseBody's answer as the agent reads it: text as it is (cut at <paramref name="max"/>), binary as
    /// its size and type.
    /// </summary>
    public static string BodyText(string json, string? mime, int max = 20_000)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var body = S(root, "body");
        var base64 = root.TryGetProperty("base64Encoded", out var b64) && b64.ValueKind == JsonValueKind.True;
        if (base64)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(body); }
            catch (FormatException) { return "(binary)"; }
            var texty = mime is { } m && (m.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || m.Contains("json") || m.Contains("xml") || m.Contains("javascript"));
            if (!texty) return $"(binary, {Bytes(bytes.Length)}{(mime is { Length: > 0 } t ? ", " + t : "")})";
            body = Encoding.UTF8.GetString(bytes);
        }
        if (mime is { } j && j.Contains("json") && body.Length < 200_000)
        {
            try { body = JsonSerializer.Serialize(JsonDocument.Parse(body).RootElement, Pretty); }
            catch (JsonException) { }
        }
        return body.Length > max ? body[..max] + $"\n… (cut: {body.Length} characters)" : body;
    }

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}

/// <summary>The page-side scripts and key codes the browser's actions use.</summary>
public static partial class BrowserScripts
{
    /// <summary>
    /// The page as the agent reads it: its address and title, the elements one can act on, each with a ref
    /// (data-crew-ref, kept on the element) to click or type into, and its visible text. Returns a JSON string.
    /// </summary>
    public const string Snapshot = """
        (() => {
          const max = __MAX__, all = __ALL__, cap = all ? 300 : 120;
          let below = 0;
          const seen = new Set();
          let n = Number(document.documentElement.dataset.crewRefs || 0);
          const visible = (el) => { const r = el.getBoundingClientRect(); const s = getComputedStyle(el);
            return r.width > 0 && r.height > 0 && s.visibility !== "hidden" && s.display !== "none" && Number(s.opacity) !== 0; };
          // A field's value is never its label when it's a password (it would be read out), nor for a checkbox ("on").
          const own = (el) => el.type === "password" || el.type === "checkbox" || el.type === "radio" ? "" : el.value;
          const label = (el) => (el.getAttribute("aria-label") || (el.labels && el.labels[0] && el.labels[0].innerText) || el.getAttribute("title")
            || el.getAttribute("placeholder") || el.innerText || own(el) || el.getAttribute("alt") || el.getAttribute("name") || "").trim().replace(/\s+/g, " ").slice(0, 80);
          const sel = 'a[href],button,input,select,textarea,summary,[role=button],[role=link],[role=checkbox],[role=tab],[role=menuitem],[role=option],[contenteditable=""],[contenteditable=true],[onclick],[tabindex]:not([tabindex="-1"])';
          const items = [];
          for (const el of document.querySelectorAll(sel)) {
            if (items.length >= cap || seen.has(el) || !visible(el)) continue;
            seen.add(el);
            const box = el.getBoundingClientRect();
            // By default only what's in view: every element of a long page, kept in the agent's conversation, is sent
            // again on each of its later calls. The rest is counted; full: true lists it.
            if (!all && (box.bottom < 0 || box.top > innerHeight)) { below++; continue; }
            if (!el.dataset.crewRef) el.dataset.crewRef = "e" + (++n);
            const tag = el.tagName.toLowerCase();
            const type = tag === "input" ? (el.type || "text") : el.getAttribute("role") || tag;
            const r = el.getBoundingClientRect();
            const out = { ref: el.dataset.crewRef, kind: type, label: label(el) };
            if (tag === "a") out.href = el.getAttribute("href");
            if ("value" in el && tag !== "button" && el.value !== "" && type !== "password") out.value = String(el.value).slice(0, 80);
            if (el.checked) out.checked = true;
            if (el.disabled) out.disabled = true;
            if (r.bottom < 0 || r.top > innerHeight) out.offscreen = true;
            items.push(out);
          }
          document.documentElement.dataset.crewRefs = String(n);
          const text = (document.body ? document.body.innerText : "").replace(/\n{3,}/g, "\n\n").slice(0, max);
          return JSON.stringify({ url: location.href, title: document.title, readyState: document.readyState,
            scroll: { y: Math.round(scrollY), height: document.documentElement.scrollHeight, viewport: innerHeight }, elements: items, text, below,
            textCut: (document.body ? document.body.innerText.length : 0) > max });
        })()
        """;

    /// <summary>
    /// The page-side lookup every action on an element shares: find(t) gives {el} for a ref from snapshot (e12), a CSS
    /// selector, or text it shows ("text=Sign in"), else {error}. Looks into open shadow roots for a selector too.
    /// </summary>
    public const string Finder = """
          const find = (t) => {
            let el = null;
            if (/^e\d+$/.test(t)) el = document.querySelector(`[data-crew-ref="${t}"]`);
            else if (t.startsWith("text=")) {
              const want = t.slice(5).trim().toLowerCase();
              const all = [...document.querySelectorAll("a,button,input[type=submit],input[type=button],[role=button],[role=link],[role=tab],[role=menuitem],[role=option],label,summary,option,li,span,div,td,th,p,h1,h2,h3,h4,h5,h6")];
              const shown = (e) => (e.innerText || (e.type === "password" ? "" : e.value) || "").trim().toLowerCase();
              el = all.find((e) => shown(e) === want) || all.find((e) => shown(e).includes(want) && e.children.length === 0)
                || all.find((e) => shown(e).includes(want));
            } else {
              try { el = document.querySelector(t); } catch (e) { return { error: "Not a CSS selector: " + e.message }; }
              if (!el) {
                const deep = (root) => { for (const h of root.querySelectorAll("*")) if (h.shadowRoot) { const x = h.shadowRoot.querySelector(t) || deep(h.shadowRoot); if (x) return x; } return null; };
                el = deep(document);
              }
            }
            return el ? { el } : { error: "Nothing matches " + t + ". Take a snapshot for the page's refs." };
          };
          const labelOf = (el) => (el.getAttribute("aria-label") || el.innerText || (el.labels && el.labels[0] && el.labels[0].innerText)
            || (["password", "checkbox", "radio"].includes(el.type) ? "" : el.value) || "").trim().replace(/\s+/g, " ").slice(0, 60);
        """;

    /// <summary>A page script: <see cref="Finder"/>, then <paramref name="body"/> with the target as <c>t</c>, run as one expression.</summary>
    public static string WithTarget(string target, string body) =>
        "(() => {\n" + Finder + "\n  const t = " + JsonSerializer.Serialize(target) + ";\n" + body + "\n})()";

    /// <summary>
    /// Finds the element a target names (<see cref="Finder"/>), scrolls it into view and returns its centre as JSON
    /// {x, y, tag, label, checked}, or {error}.
    /// </summary>
    public static string Locate(string target) => WithTarget(target, """
          const f = find(t);
          if (f.error) return JSON.stringify({ error: f.error });
          const el = f.el;
          el.scrollIntoView({ block: "center", inline: "center", behavior: "instant" });
          const r = el.getBoundingClientRect();
          const checked = "checked" in el && (el.type === "checkbox" || el.type === "radio") ? el.checked
            : el.getAttribute("aria-checked") !== null ? el.getAttribute("aria-checked") === "true" : null;
          return JSON.stringify({ x: r.left + r.width / 2, y: r.top + r.height / 2, tag: el.tagName.toLowerCase(), label: labelOf(el), checked });
        """);

    /// <summary>Puts the focus in the element at a target (Locate's lookup) and selects what it holds, to type over it.</summary>
    public static string Focus(string target) => Locate(target).Replace("el.scrollIntoView(", "el.focus(); if (el.select) el.select(); else if (el.isContentEditable) { const r0 = document.createRange(); r0.selectNodeContents(el); getSelection().removeAllRanges(); getSelection().addRange(r0); } el.scrollIntoView(");

    /// <param name="all">Every element (up to 300), not only those in view (up to 120).</param>
    public static string SnapshotScript(int maxText, bool all = false) =>
        Snapshot.Replace("__MAX__", maxText.ToString(CultureInfo.InvariantCulture)).Replace("__ALL__", all ? "true" : "false");

    /// <summary>A key's DevTools fields (Input.dispatchKeyEvent): key, code, Windows key code, and its text for printable ones.</summary>
    public static (string Key, string Code, int VirtualKey, string? Text) KeyOf(string name)
    {
        var k = name.Trim();
        switch (k.ToLowerInvariant())
        {
            case "enter" or "return": return ("Enter", "Enter", 13, "\r");
            case "tab": return ("Tab", "Tab", 9, null);
            case "escape" or "esc": return ("Escape", "Escape", 27, null);
            case "backspace": return ("Backspace", "Backspace", 8, null);
            case "delete": return ("Delete", "Delete", 46, null);
            case "space": return (" ", "Space", 32, " ");
            case "arrowup" or "up": return ("ArrowUp", "ArrowUp", 38, null);
            case "arrowdown" or "down": return ("ArrowDown", "ArrowDown", 40, null);
            case "arrowleft" or "left": return ("ArrowLeft", "ArrowLeft", 37, null);
            case "arrowright" or "right": return ("ArrowRight", "ArrowRight", 39, null);
            case "home": return ("Home", "Home", 36, null);
            case "end": return ("End", "End", 35, null);
            case "pageup": return ("PageUp", "PageUp", 33, null);
            case "pagedown": return ("PageDown", "PageDown", 34, null);
        }
        if (k.Length >= 2 && (k[0] is 'F' or 'f') && int.TryParse(k[1..], out var f) && f is >= 1 and <= 12) return ($"F{f}", $"F{f}", 111 + f, null);
        if (k.Length == 1)
        {
            var c = k[0];
            if (char.IsLetter(c)) return (k, "Key" + char.ToUpperInvariant(c), char.ToUpperInvariant(c), k);
            if (char.IsDigit(c)) return (k, "Digit" + c, c, k);
            return (k, "", 0, k);
        }
        return (k, k, 0, null);
    }

    /// <summary>The modifier bits DevTools takes for "Control+Shift+K" style keys (Alt 1, Ctrl 2, Meta 4, Shift 8), and the key left.</summary>
    public static (int Modifiers, string Key) Chord(string keys)
    {
        var parts = keys.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return (0, keys);
        var mods = 0;
        foreach (var m in parts[..^1])
            mods |= m.ToLowerInvariant() switch { "alt" => 1, "ctrl" or "control" => 2, "meta" or "cmd" or "win" => 4, "shift" => 8, _ => 0 };
        return (mods, parts[^1]);
    }
}
