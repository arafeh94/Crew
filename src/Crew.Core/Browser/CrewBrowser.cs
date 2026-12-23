using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Crew.Core.Browser;

/// <summary>
/// One action an agent asks of Crew's browser (the MCP tool "browser"): Crew's Browser tab, a real Chromium (WebView2)
/// with its own profile kept between runs (cookies, local storage, IndexedDB, sign-ins), that the agent drives through
/// the DevTools protocol. <see cref="Actions"/> lists them; the fields each takes are in the tool's description.
/// </summary>
public sealed record BrowserCall(string Action, string? Url = null, string? Target = null, double? X = null, double? Y = null,
    string? Text = null, string? Key = null, string? Script = null, bool Submit = false, int? Ms = null, string? Name = null,
    string? Value = null, string? Domain = null, string? Path = null, bool HttpOnly = false, bool Secure = false, double? Expires = null,
    bool Clear = false, bool Full = false)
{
    public const string Actions = "open, snapshot, click, type, press, scroll, hover, wait, eval, console, network, cookies, set_cookie, " +
        "delete_cookies, clear_storage, screenshot, back, forward, reload, devtools";
}

/// <summary>What an action gives back: text for the agent, and a screenshot's file when it took one.</summary>
public sealed record BrowserReply(string Text, string? Image = null);

/// <summary>A console line (console.log, an uncaught exception, a browser warning) of the page.</summary>
public sealed record BrowserConsoleEntry(DateTimeOffset At, string Level, string Text, string? Where = null);

/// <summary>A request the page made: its method, address, resource type, and how it ended.</summary>
public sealed class BrowserRequest
{
    public required string Id { get; init; }
    public required string Method { get; init; }
    public required string Url { get; init; }
    public string Type { get; init; } = "";
    public DateTimeOffset At { get; init; }
    public int Status { get; set; }
    public string? MimeType { get; set; }
    public string? Failed { get; set; }
    public bool Done { get; set; }
}

/// <summary>
/// The page's console and network as the DevTools protocol reports them (Runtime.consoleAPICalled,
/// Runtime.exceptionThrown, Log.entryAdded, Network.*), kept for the agent: the last 500 console lines and 300 requests.
/// </summary>
public sealed class BrowserLog
{
    public const int MaxConsole = 500, MaxRequests = 300, MaxLine = 2000;
    private readonly object _gate = new();
    private readonly List<BrowserConsoleEntry> _console = [];
    private readonly List<BrowserRequest> _requests = [];
    private readonly Dictionary<string, BrowserRequest> _byId = [];

    /// <summary>Errors since the log was last cleared (an uncaught exception, console.error, a failed request).</summary>
    public int Errors { get; private set; }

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
                    case "Network.loadingFinished": if (Find(p) is { } done) done.Done = true; break;
                    case "Network.loadingFailed": Failed(p); break;
                    default: return;
                }
            }
            Changed?.Invoke();
        }
        catch (JsonException) { }
    }

    /// <summary>The page started over (a navigation): the requests are the new page's; the console keeps going.</summary>
    public void Navigated(string url)
    {
        lock (_gate) Add(new BrowserConsoleEntry(DateTimeOffset.Now, "nav", "→ " + url));
        Changed?.Invoke();
    }

    public void ClearConsole() { lock (_gate) { _console.Clear(); Errors = 0; } Changed?.Invoke(); }
    public void ClearNetwork() { lock (_gate) { _requests.Clear(); _byId.Clear(); } Changed?.Invoke(); }

    public IReadOnlyList<BrowserConsoleEntry> Console() { lock (_gate) return [.. _console]; }
    public IReadOnlyList<BrowserRequest> Requests() { lock (_gate) return [.. _requests]; }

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
        Add(new BrowserConsoleEntry(DateTimeOffset.Now, level, string.Join(" ", args), Frame(p)));
    }

    private void Exception(JsonElement p)
    {
        if (!p.TryGetProperty("exceptionDetails", out var d)) return;
        var text = d.TryGetProperty("exception", out var ex) && ex.TryGetProperty("description", out var desc) && desc.ValueKind == JsonValueKind.String
            ? desc.GetString()! : S(d, "text");
        var where = S(d, "url") is { Length: > 0 } u ? $"{u}:{I(d, "lineNumber") + 1}:{I(d, "columnNumber") + 1}" : null;
        Add(new BrowserConsoleEntry(DateTimeOffset.Now, "error", "Uncaught " + text, where));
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
        var req = new BrowserRequest { Id = id, Method = S(r, "method"), Url = url, Type = S(p, "type"), At = DateTimeOffset.Now };
        _byId[id] = req; // a redirect reuses the id: the new hop is the request now
        _requests.Add(req);
        if (_requests.Count > MaxRequests)
        {
            foreach (var old in _requests.Take(_requests.Count - MaxRequests)) _byId.Remove(old.Id);
            _requests.RemoveRange(0, _requests.Count - MaxRequests);
        }
    }

    private void Response(JsonElement p)
    {
        if (Find(p) is not { } req || !p.TryGetProperty("response", out var r)) return;
        req.Status = I(r, "status");
        req.MimeType = S(r, "mimeType");
        if (req.Status >= 400) Errors++;
    }

    private void Failed(JsonElement p)
    {
        if (Find(p) is not { } req) return;
        var why = S(p, "errorText");
        if (p.TryGetProperty("canceled", out var c) && c.ValueKind == JsonValueKind.True) why = "canceled";
        req.Failed = string.IsNullOrEmpty(why) ? "failed" : why;
        req.Done = true;
        if (why != "canceled") Errors++;
    }

    private BrowserRequest? Find(JsonElement p) => _byId.GetValueOrDefault(S(p, "requestId"));

    private static string? Frame(JsonElement p)
    {
        if (!p.TryGetProperty("stackTrace", out var st) || !st.TryGetProperty("callFrames", out var frames) || frames.GetArrayLength() == 0) return null;
        var f = frames[0];
        return S(f, "url") is { Length: > 0 } u ? $"{u}:{I(f, "lineNumber") + 1}" : null;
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

    // ---------------------------------------------------------------- what the agent reads

    /// <summary>The console for the agent: the last <paramref name="max"/> lines, oldest first, errors marked.</summary>
    public string ConsoleText(int max = 200)
    {
        var all = Console();
        if (all.Count == 0) return "The console is empty.";
        var b = new StringBuilder();
        if (all.Count > max) b.AppendLine($"(the last {max} of {all.Count} lines)");
        foreach (var e in all.TakeLast(max))
            b.AppendLine($"[{e.At:HH:mm:ss}] {e.Level.ToUpperInvariant()} {e.Text}{(e.Where is { } w ? $"  ({w})" : "")}");
        return b.ToString().TrimEnd();
    }

    /// <summary>The requests for the agent: the last <paramref name="max"/>, failures and errors first when <paramref name="problems"/>.</summary>
    public string NetworkText(int max = 100, bool problems = false)
    {
        var all = Requests();
        var shown = problems ? all.Where(r => r.Failed is not null && r.Failed != "canceled" || r.Status >= 400).ToList() : all;
        if (shown.Count == 0) return problems ? "No request failed." : "No requests yet.";
        var b = new StringBuilder();
        if (shown.Count > max) b.AppendLine($"(the last {max} of {shown.Count})");
        foreach (var r in shown.TakeLast(max))
        {
            var end = r.Failed is { } f ? "FAILED " + f : r.Status > 0 ? r.Status.ToString(CultureInfo.InvariantCulture) : r.Done ? "done" : "pending";
            b.AppendLine($"{r.Method} {end} {r.Type} {r.Url}{(r.MimeType is { Length: > 0 } m ? "  " + m : "")}");
        }
        return b.ToString().TrimEnd();
    }
}

/// <summary>The page-side scripts and key codes the browser's actions use.</summary>
public static class BrowserScripts
{
    /// <summary>
    /// The page as the agent reads it: its address and title, the elements one can act on, each with a ref
    /// (data-crew-ref, kept on the element) to click or type into, and its visible text. Returns a JSON string.
    /// </summary>
    public const string Snapshot = """
        (() => {
          const max = __MAX__;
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
            if (items.length >= 300 || seen.has(el) || !visible(el)) continue;
            seen.add(el);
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
            scroll: { y: Math.round(scrollY), height: document.documentElement.scrollHeight, viewport: innerHeight }, elements: items, text,
            textCut: (document.body ? document.body.innerText.length : 0) > max });
        })()
        """;

    /// <summary>
    /// Finds the element a target names: a ref from snapshot (e12), a CSS selector, or text it shows ("text=Sign in"),
    /// scrolls it into view and returns its centre as JSON {x, y, tag, label}, or {error}.
    /// </summary>
    public static string Locate(string target) => """
        (() => {
          const t = __TARGET__;
          let el = null;
          if (/^e\d+$/.test(t)) el = document.querySelector(`[data-crew-ref="${t}"]`);
          else if (t.startsWith("text=")) {
            const want = t.slice(5).trim().toLowerCase();
            const all = [...document.querySelectorAll("a,button,input[type=submit],input[type=button],[role=button],[role=link],[role=tab],[role=menuitem],label,summary,li,span,div,td,th,p,h1,h2,h3,h4")];
            const shown = (e) => (e.innerText || (e.type === "password" ? "" : e.value) || "").trim().toLowerCase();
            el = all.find((e) => shown(e) === want) || all.find((e) => shown(e).includes(want) && e.children.length === 0)
              || all.find((e) => shown(e).includes(want));
          } else { try { el = document.querySelector(t); } catch (e) { return JSON.stringify({ error: "Not a CSS selector: " + e.message }); } }
          if (!el) return JSON.stringify({ error: "Nothing matches " + t + ". Take a snapshot for the page's refs." });
          el.scrollIntoView({ block: "center", inline: "center", behavior: "instant" });
          const r = el.getBoundingClientRect();
          return JSON.stringify({ x: r.left + r.width / 2, y: r.top + r.height / 2, tag: el.tagName.toLowerCase(),
            label: (el.getAttribute("aria-label") || el.innerText || (el.type === "password" ? "" : el.value) || "").trim().replace(/\s+/g, " ").slice(0, 60) });
        })()
        """.Replace("__TARGET__", JsonSerializer.Serialize(target));

    /// <summary>Puts the focus in the element at a target (Locate's lookup) and selects what it holds, to type over it.</summary>
    public static string Focus(string target) => Locate(target).Replace("el.scrollIntoView(", "el.focus(); if (el.select) el.select(); else if (el.isContentEditable) { const r0 = document.createRange(); r0.selectNodeContents(el); getSelection().removeAllRanges(); getSelection().addRange(r0); } el.scrollIntoView(");

    public static string SnapshotScript(int maxText) => Snapshot.Replace("__MAX__", maxText.ToString(CultureInfo.InvariantCulture));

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
