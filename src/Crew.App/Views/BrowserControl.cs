using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Browser;
using Microsoft.Web.WebView2.Core;

namespace Crew.App.Views;

/// <summary>
/// Carries out an agent's action in Crew's browser (<see cref="BrowserPage"/>) through the DevTools protocol: clicks
/// and keys are the browser's own input events (trusted, as a person's), scripts run in the page, cookies and storage
/// go through the Network and Storage domains. Runs on the UI thread. Every answer starts with the page it ended on
/// and says when the console got new errors.
/// </summary>
public static class BrowserControl
{
    private static readonly TimeSpan LoadLimit = TimeSpan.FromSeconds(30);
    public const int MaxResult = 20_000, MaxText = 12_000;

    public static async Task<BrowserReply> RunAsync(BrowserPage page, BrowserCall c, CancellationToken ct)
    {
        await page.Ready;
        var core = page.Core ?? throw new InvalidOperationException("The browser didn't start.");
        var errorsBefore = page.Log.Errors;
        BrowserReply reply;
        try
        {
            reply = await ActAsync(page, core, c, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            reply = new BrowserReply("Couldn't " + c.Action + ": " + ex.Message);
        }
        var fresh = page.Log.Errors - errorsBefore;
        var tail = fresh > 0 && c.Action is not ("console" or "network") ? $"\n{fresh} new error{(fresh == 1 ? "" : "s")} in the console or network: read them with console or network." : "";
        return reply with { Text = $"Page: {page.Where}\n{reply.Text}{tail}" };
    }

    private static async Task<BrowserReply> ActAsync(BrowserPage page, CoreWebView2 core, BrowserCall c, CancellationToken ct)
    {
        switch (c.Action)
        {
            case "open" or "navigate" or "goto":
            {
                if (string.IsNullOrWhiteSpace(c.Url)) return new("Give url.");
                var ok = await page.GoAndWaitAsync(c.Url, LoadLimit);
                return new(ok switch { true => "Loaded.", false => "It didn't load (the address can't be reached, or it refused).", _ => "Still loading after 30 s." });
            }
            case "back": return new(core.CanGoBack ? Loaded(await page.WaitAsync(core.GoBack, LoadLimit)) : "No page to go back to.");
            case "forward": return new(core.CanGoForward ? Loaded(await page.WaitAsync(core.GoForward, LoadLimit)) : "No page to go forward to.");
            case "reload": return new(Loaded(await page.WaitAsync(core.Reload, LoadLimit)));
            case "devtools": core.OpenDevToolsWindow(); return new("DevTools is open for the developer.");
            case "snapshot": return new(Snapshot(await EvalAsync(core, BrowserScripts.SnapshotScript(MaxText))));
            case "click" or "hover":
            {
                var (x, y, what, error) = await PointAsync(core, c);
                if (error is not null) return new(error);
                await MouseAsync(core, "mouseMoved", x, y);
                if (c.Action == "hover") return new($"Pointer over {what}.");
                await MouseAsync(core, "mousePressed", x, y, 1);
                await MouseAsync(core, "mouseReleased", x, y, 1);
                await Task.Delay(400, ct); // what the click starts (a navigation, a request) has begun
                return new($"Clicked {what}.");
            }
            case "type":
            {
                if (c.Target is { Length: > 0 } target)
                {
                    var at = JsonNode.Parse(await EvalAsync(core, BrowserScripts.Focus(target)));
                    if (at?["error"] is { } why) return new(why.GetValue<string>());
                }
                if (string.IsNullOrEmpty(c.Text)) await KeyAsync(core, "Backspace", 0);
                else await core.CallDevToolsProtocolMethodAsync("Input.insertText", Json(new { text = c.Text }));
                if (c.Submit)
                {
                    await KeyAsync(core, "Enter", 0);
                    await Task.Delay(400, ct);
                }
                return new($"Typed {(c.Text ?? "").Length} characters{(c.Target is { } t ? " into " + t : "")}{(c.Submit ? ", then Enter" : "")}.");
            }
            case "press":
            {
                if (string.IsNullOrWhiteSpace(c.Key)) return new("Give key.");
                var (mods, key) = BrowserScripts.Chord(c.Key);
                await KeyAsync(core, key, mods);
                return new($"Pressed {c.Key}.");
            }
            case "scroll":
            {
                var dy = c.Y ?? 600;
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    Json(new { type = "mouseWheel", x = Math.Max(1, page.Web.ActualWidth / 2), y = Math.Max(1, page.Web.ActualHeight / 2), deltaX = c.X ?? 0, deltaY = dy }));
                await Task.Delay(250, ct);
                return new($"Scrolled {(dy >= 0 ? "down" : "up")} {Math.Abs(dy):0} px.");
            }
            case "wait":
            {
                if (c.Target is { Length: > 0 } target)
                {
                    var until = DateTime.UtcNow + TimeSpan.FromMilliseconds(Math.Clamp(c.Ms ?? 15_000, 100, 15_000));
                    while (DateTime.UtcNow < until)
                    {
                        if (JsonNode.Parse(await EvalAsync(core, BrowserScripts.Locate(target)))?["error"] is null) return new($"{target} is there.");
                        await Task.Delay(250, ct);
                    }
                    return new($"{target} didn't appear.");
                }
                var ms = Math.Clamp(c.Ms ?? 1000, 0, 15_000);
                await Task.Delay(ms, ct);
                return new($"Waited {ms} ms.");
            }
            case "eval" or "script" or "js":
            {
                if (string.IsNullOrWhiteSpace(c.Script)) return new("Give script.");
                var raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                    Json(new { expression = c.Script, awaitPromise = true, returnByValue = true, userGesture = true, replMode = true, timeout = 30_000 }));
                return new(EvalResult(raw));
            }
            case "console":
            {
                var text = page.Log.ConsoleText();
                if (c.Clear) page.Log.ClearConsole();
                return new(text);
            }
            case "network":
            {
                var text = page.Log.NetworkText(problems: !c.Full);
                if (c.Clear) page.Log.ClearNetwork();
                return new(text);
            }
            case "cookies":
            {
                var raw = c.Url is { Length: > 0 } u
                    ? await core.CallDevToolsProtocolMethodAsync("Network.getCookies", Json(new { urls = new[] { u } }))
                    : await core.CallDevToolsProtocolMethodAsync("Storage.getCookies", "{}");
                return new(Cookies(raw, c.Domain));
            }
            case "set_cookie":
            {
                if (string.IsNullOrWhiteSpace(c.Name)) return new("Give name and value.");
                var cookie = new JsonObject { ["name"] = c.Name, ["value"] = c.Value ?? "", ["path"] = string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path,
                    ["httpOnly"] = c.HttpOnly, ["secure"] = c.Secure };
                if (c.Url is { Length: > 0 } cu) cookie["url"] = cu;
                else if (c.Domain is { Length: > 0 } d) cookie["domain"] = d;
                else cookie["url"] = core.Source;
                if (c.Expires is { } ex) cookie["expires"] = ex;
                var raw = await core.CallDevToolsProtocolMethodAsync("Network.setCookie", cookie.ToJsonString());
                return new(JsonNode.Parse(raw)?["success"]?.GetValue<bool>() == false ? "The browser refused that cookie (check its domain, or secure for https)." : $"Set the cookie {c.Name}.");
            }
            case "delete_cookies":
            {
                if (c.Name is not { Length: > 0 } name)
                {
                    if (c.Url is null && c.Domain is null) { await core.CallDevToolsProtocolMethodAsync("Network.clearBrowserCookies", "{}"); return new("Deleted every cookie."); }
                    var raw = c.Url is { Length: > 0 } u ? await core.CallDevToolsProtocolMethodAsync("Network.getCookies", Json(new { urls = new[] { u } }))
                        : await core.CallDevToolsProtocolMethodAsync("Storage.getCookies", "{}");
                    var all = CookieList(raw, c.Domain);
                    foreach (var k in all)
                        await core.CallDevToolsProtocolMethodAsync("Network.deleteCookies", Json(new { name = k["name"]?.GetValue<string>(), domain = k["domain"]?.GetValue<string>(), path = k["path"]?.GetValue<string>() }));
                    return new($"Deleted {all.Count} cookie{(all.Count == 1 ? "" : "s")}.");
                }
                var del = new JsonObject { ["name"] = name };
                if (c.Url is { Length: > 0 } du) del["url"] = du;
                else if (c.Domain is { Length: > 0 } dd) del["domain"] = dd;
                else del["url"] = core.Source;
                await core.CallDevToolsProtocolMethodAsync("Network.deleteCookies", del.ToJsonString());
                return new($"Deleted the cookie {name}.");
            }
            case "clear_storage":
            {
                var from = c.Url is { Length: > 0 } u ? u : core.Source;
                if (!Uri.TryCreate(from, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return new("Give url: an http or https page's address.");
                var origin = uri.GetLeftPart(UriPartial.Authority);
                await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", Json(new { origin, storageTypes = "all" }));
                return new($"Cleared {origin}'s storage: local and session storage, IndexedDB, cache, service workers and cookies.");
            }
            case "screenshot":
            {
                var args = new JsonObject { ["format"] = "png", ["captureBeyondViewport"] = c.Full };
                if (c.Full)
                {
                    var metrics = JsonNode.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}"));
                    var size = metrics?["cssContentSize"] ?? metrics?["contentSize"];
                    var w = size?["width"]?.GetValue<double>() ?? 1280;
                    var h = Math.Min(size?["height"]?.GetValue<double>() ?? 800, 16_000);
                    args["clip"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["width"] = w, ["height"] = h, ["scale"] = 1 };
                }
                var shot = JsonNode.Parse(await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", args.ToJsonString()))?["data"]?.GetValue<string>();
                if (shot is null) return new("No picture came back.");
                var folder = Path.Combine(BrowserPage.Folder, "Screenshots");
                Directory.CreateDirectory(folder);
                foreach (var old in new DirectoryInfo(folder).GetFiles("*.png").OrderByDescending(f => f.CreationTimeUtc).Skip(40)) old.Delete();
                var file = Path.Combine(folder, $"page-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
                await File.WriteAllBytesAsync(file, Convert.FromBase64String(shot), ct);
                return new("Took a screenshot" + (c.Full ? " of the whole page." : " of what's in view."), file);
            }
            default:
                return new($"No action {c.Action}: {BrowserCall.Actions}.");
        }
    }

    private static string Loaded(bool? ok) => ok switch { true => "Loaded.", false => "It didn't load.", _ => "Still loading after 30 s." };

    private static string Json(object o) => JsonSerializer.Serialize(o);

    /// <summary>A script's value: the page's JSON for it (ExecuteScriptAsync gives a JSON string), as text.</summary>
    private static async Task<string> EvalAsync(CoreWebView2 core, string script)
    {
        var raw = await core.ExecuteScriptAsync(script);
        return raw.StartsWith('"') ? JsonSerializer.Deserialize<string>(raw) ?? "" : raw;
    }

    /// <summary>Where to click: the target's centre (scrolled into view) or the x and y given; what it is, or why not.</summary>
    private static async Task<(double X, double Y, string What, string? Error)> PointAsync(CoreWebView2 core, BrowserCall c)
    {
        if (c.Target is { Length: > 0 } target)
        {
            var at = JsonNode.Parse(await EvalAsync(core, BrowserScripts.Locate(target)));
            if (at?["error"] is { } why) return (0, 0, "", why.GetValue<string>());
            var label = at?["label"]?.GetValue<string>() ?? "";
            return (at!["x"]!.GetValue<double>(), at["y"]!.GetValue<double>(), $"{at["tag"]?.GetValue<string>()}{(label.Length > 0 ? $" \"{label}\"" : "")}", null);
        }
        if (c.X is { } x && c.Y is { } y) return (x, y, $"the point {x:0}, {y:0}", null);
        return (0, 0, "", "Give target (a ref, a CSS selector or text=Label), or x and y.");
    }

    private static async Task MouseAsync(CoreWebView2 core, string type, double x, double y, int clicks = 0) =>
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", Json(new { type, x, y, button = clicks > 0 || type != "mouseMoved" ? "left" : "none", clickCount = clicks }));

    private static async Task KeyAsync(CoreWebView2 core, string name, int modifiers)
    {
        var (key, code, vk, text) = BrowserScripts.KeyOf(name);
        var typed = modifiers is 0 or 8 ? text : null; // Ctrl, Alt or Meta held: a shortcut, no text
        var down = new JsonObject { ["type"] = typed is null ? "rawKeyDown" : "keyDown", ["key"] = key, ["code"] = code, ["windowsVirtualKeyCode"] = vk, ["modifiers"] = modifiers };
        if (typed is not null) { down["text"] = typed; down["unmodifiedText"] = typed; }
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", down.ToJsonString());
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
            new JsonObject { ["type"] = "keyUp", ["key"] = key, ["code"] = code, ["windowsVirtualKeyCode"] = vk, ["modifiers"] = modifiers }.ToJsonString());
    }

    /// <summary>The snapshot script's JSON as the agent reads it: a line per element, then the page's text.</summary>
    public static string Snapshot(string json)
    {
        var s = JsonNode.Parse(json);
        if (s is null) return "The page gave nothing back.";
        var b = new StringBuilder();
        b.AppendLine($"Title: {s["title"]} · {s["readyState"]} · scrolled {s["scroll"]?["y"]} of {s["scroll"]?["height"]} px (view {s["scroll"]?["viewport"]} px)");
        var items = s["elements"]?.AsArray() ?? [];
        b.AppendLine(items.Count == 0 ? "No elements to act on." : "Elements (ref, kind, label):");
        foreach (var e in items)
        {
            if (e is null) continue;
            var extra = new List<string>();
            if (e["href"] is { } href) extra.Add("→ " + href);
            if (e["value"] is { } value) extra.Add($"value \"{value}\"");
            if (e["checked"] is not null) extra.Add("checked");
            if (e["disabled"] is not null) extra.Add("disabled");
            if (e["offscreen"] is not null) extra.Add("out of view");
            b.AppendLine($"- {e["ref"]} {e["kind"]} \"{e["label"]}\"{(extra.Count > 0 ? " (" + string.Join(", ", extra) + ")" : "")}");
        }
        b.AppendLine("Text:");
        b.Append(s["text"]?.GetValue<string>() ?? "");
        if (s["textCut"]?.GetValue<bool>() == true) b.Append("\n… (more: scroll, or eval document.body.innerText)");
        return b.ToString();
    }

    /// <summary>Runtime.evaluate's answer as the agent reads it: the value as JSON, or the error it threw.</summary>
    public static string EvalResult(string raw)
    {
        var r = JsonNode.Parse(raw);
        if (r?["exceptionDetails"] is { } ex)
            return "It threw: " + (ex["exception"]?["description"]?.GetValue<string>() ?? ex["text"]?.GetValue<string>() ?? "an error");
        var result = r?["result"];
        var text = result?["type"]?.GetValue<string>() == "undefined" ? "undefined"
            : result?["value"] is { } v ? v.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            : result?["description"]?.GetValue<string>() ?? result?["unserializableValue"]?.ToString() ?? "(no value)";
        return text.Length > MaxResult ? text[..MaxResult] + "\n… (cut)" : text;
    }

    private static List<JsonNode> CookieList(string raw, string? domain) =>
        (JsonNode.Parse(raw)?["cookies"]?.AsArray() ?? []).OfType<JsonNode>()
            .Where(k => domain is not { Length: > 0 } d || (k["domain"]?.GetValue<string>() ?? "").TrimStart('.').EndsWith(d.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
            .ToList();

    private static string Cookies(string raw, string? domain)
    {
        var all = CookieList(raw, domain);
        if (all.Count == 0) return "No cookies.";
        var b = new StringBuilder($"{all.Count} cookie{(all.Count == 1 ? "" : "s")}:\n");
        foreach (var k in all.Take(200))
        {
            var value = k["value"]?.GetValue<string>() ?? "";
            var expires = k["expires"]?.GetValue<double>() is > 0 and var e ? DateTimeOffset.FromUnixTimeSeconds((long)e).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "session";
            var flags = string.Join(" ", new[] { k["httpOnly"]?.GetValue<bool>() == true ? "HttpOnly" : null, k["secure"]?.GetValue<bool>() == true ? "Secure" : null,
                k["sameSite"]?.GetValue<string>() is { } ss ? "SameSite=" + ss : null }.Where(x => x is not null));
            b.AppendLine($"- {k["name"]}={(value.Length > 200 ? value[..200] + "…" : value)}  {k["domain"]}{k["path"]}  {expires}{(flags.Length > 0 ? "  " + flags : "")}");
        }
        return b.ToString().TrimEnd();
    }
}
