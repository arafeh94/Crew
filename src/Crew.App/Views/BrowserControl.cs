using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Browser;
using Microsoft.Web.WebView2.Core;

namespace Crew.App.Views;

/// <summary>
/// Carries out an agent's action on a page of Crew's browser (<see cref="BrowserPage"/>) through the DevTools protocol:
/// clicks and keys are the browser's own input events (trusted, as a person's), scripts run in the page, cookies and
/// storage go through the Network and Storage domains, routes through Fetch, emulation through Emulation. Runs on the
/// UI thread. Every answer starts with the page it ended on, and says when the console got new errors, the page opened
/// a dialog (the action then answers at once instead of hanging) or a new tab.
/// </summary>
public static class BrowserControl
{
    private static readonly TimeSpan LoadLimit = TimeSpan.FromSeconds(30);
    /// <summary>A snapshot's page text: <see cref="MaxText"/> by default (it stays in the agent's conversation), more with full.</summary>
    public const int MaxResult = 20_000, MaxText = 4_000, MaxFullText = 12_000, MaxWait = 30_000;

    public static async Task<BrowserReply> RunAsync(BrowserPage page, BrowserCall c, CancellationToken ct)
    {
        await page.Ready;
        var core = page.Core ?? throw new InvalidOperationException("That tab's browser didn't start, or it closed.");
        // A dialog holds the page: scripts and input wait on it. Only reading what Crew kept, or answering it, goes on.
        if (page.Dialog is { } open && !c.Reads && c.Action is not ("screenshot" or "dialog"))
            return new($"Page: {page.Where} ({page.Id})\nA dialog is open: {open.Describe()}. Answer it first: dialog (accept: true or false; text: a prompt's answer).");
        var errorsBefore = page.Log.Errors;
        var addressBefore = core.Source;
        var tabsBefore = BrowserPages.All.ToList();
        var dialog = page.NextDialog();
        page.Driving(true);
        BrowserReply reply;
        try
        {
            var act = ActAsync(page, core, c, ct);
            var first = await Task.WhenAny(act, dialog);
            if (first == act) reply = await act;
            else
            {
                // The action waits on the dialog (an alert from a click): answer now; it finishes once the dialog is answered.
                _ = act.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                reply = new($"The page opened a dialog: {dialog.Result.Describe()}. Answer it with dialog (accept: true or false; text: a prompt's answer).");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            reply = new BrowserReply("Couldn't " + c.Action + ": " + ex.Message);
        }
        finally
        {
            page.Driving(false);
        }
        var tail = new StringBuilder();
        // Where an action led (a click that navigated): said here, so no snapshot is needed just to know it.
        try
        {
            if (page.Core is { } now && now.Source != addressBefore && c.Action is not ("snapshot" or "tabs"))
                tail.Append($"\nNow at {now.Source} · {now.DocumentTitle}");
        }
        catch (Exception) { /* the page closed */ }
        var fresh = page.Log.Errors - errorsBefore;
        if (fresh > 0 && c.Action is not ("console" or "network")) tail.Append($"\n{fresh} new error{(fresh == 1 ? "" : "s")} in the console or network: read them with console or network.");
        foreach (var born in BrowserPages.All.Except(tabsBefore).Where(p => p.Opener == page.Id))
            tail.Append($"\nIt opened a new tab, {born.Id} ({born.Start}), now in front: actions go there unless tab: {page.Id}.");
        return reply with { Text = $"Page: {page.Where} ({page.Id})\n{reply.Text}{tail}" };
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
            case "snapshot": return new(Snapshot(await EvalAsync(core, BrowserScripts.SnapshotScript(c.Full ? MaxFullText : MaxText, c.Full))));
            case "click" or "double_click" or "right_click" or "hover":
            {
                var (x, y, what, error) = await PointAsync(core, c);
                if (error is not null) return new(error);
                var mods = c.Key is { Length: > 0 } k ? BrowserScripts.Chord(k + "+x").Modifiers : 0;
                await MouseAsync(core, "mouseMoved", x, y, "none", 0, mods);
                if (c.Action == "hover") return new($"Pointer over {what}.");
                var button = c.Action == "right_click" ? "right" : "left";
                // The page's own contextmenu runs; Edge's menu would stay open over it, so it's off for the click.
                if (button == "right") core.Settings.AreDefaultContextMenusEnabled = false;
                try
                {
                    await ClickAsync(core, x, y, button, 1, mods);
                    if (c.Action == "double_click") await ClickAsync(core, x, y, button, 2, mods);
                    await Task.Delay(400, ct); // what the click starts (a navigation, a request) has begun
                }
                finally { if (button == "right") core.Settings.AreDefaultContextMenusEnabled = true; }
                return new($"{c.Action switch { "double_click" => "Double-clicked", "right_click" => "Right-clicked", _ => "Clicked" }} {what}{(c.Key is { Length: > 0 } held ? " with " + held : "")}.");
            }
            case "check" or "uncheck":
            {
                if (c.Target is not { Length: > 0 } target) return new("Give target: the checkbox, radio or switch.");
                var at = JsonNode.Parse(await EvalAsync(core, BrowserScripts.Locate(target)));
                if (at?["error"] is { } why) return new(why.GetValue<string>());
                var want = c.Action == "check";
                if (at!["checked"] is not { } state || state.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                    return new($"{target} isn't a checkbox, radio or switch (no checked state): click it instead.");
                if (state.GetValue<bool>() == want) return new($"{target} is already {(want ? "checked" : "unchecked")}.");
                await ClickAsync(core, at["x"]!.GetValue<double>(), at["y"]!.GetValue<double>(), "left", 1, 0);
                await Task.Delay(150, ct);
                var after = JsonNode.Parse(await EvalAsync(core, BrowserScripts.Locate(target)))?["checked"];
                return new(after?.GetValueKind() == (want ? JsonValueKind.True : JsonValueKind.False) ? $"{(want ? "Checked" : "Unchecked")} {target}."
                    : $"Clicked {target}, but it's still {(want ? "unchecked" : "checked")}: the page may not let it change.");
            }
            case "select":
            {
                if (c.Target is not { Length: > 0 } target || c.Value is null) return new("Give target (the <select>) and value (an option's value or label).");
                var r = JsonNode.Parse(await EvalAsync(core, BrowserScripts.Select(target, c.Value)));
                if (r?["error"] is { } why)
                    return new(why.GetValue<string>() + (r["options"]?.AsArray() is { Count: > 0 } o ? " Options: " + string.Join(", ", o.Select(x => x?.GetValue<string>())) : ""));
                return new($"Picked {string.Join(", ", r!["picked"]!.AsArray().Select(x => $"\"{x}\""))} in {target}.");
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
            case "upload":
            {
                if (c.Target is not { Length: > 0 } target || c.Files is not { Count: > 0 } files) return new("Give target (the file input, or its label or button) and files (full paths).");
                if (files.FirstOrDefault(f => !File.Exists(f)) is { } missing) return new($"No file at {missing}.");
                var r = JsonNode.Parse(await EvalAsync(core, BrowserScripts.FileInput(target)));
                if (r?["error"] is { } why) return new(why.GetValue<string>());
                if (files.Count > 1 && r?["multiple"]?.GetValue<bool>() != true) return new($"{target} takes one file.");
                var el = JsonNode.Parse(await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", Json(new { expression = "document.querySelector('[data-crew-upload]')" })));
                if (el?["result"]?["objectId"]?.GetValue<string>() is not { } objectId) return new("The file input went before the files could be given.");
                await core.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles", Json(new { files, objectId }));
                return new($"Gave {target} {files.Count} file{(files.Count == 1 ? "" : "s")}: {string.Join(", ", files.Select(Path.GetFileName))}.");
            }
            case "drag": return new(await DragAsync(page, core, c, ct));
            case "scroll":
            {
                var dy = c.Y ?? 600;
                if (c.Target is { Length: > 0 } target)
                {
                    var at = JsonNode.Parse(await EvalAsync(core, BrowserScripts.Locate(target)));
                    if (at?["error"] is { } why) return new(why.GetValue<string>());
                    if (c.Y is null) return new($"Scrolled {target} into view.");
                }
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    Json(new { type = "mouseWheel", x = Math.Max(1, page.Web.ActualWidth / 2), y = Math.Max(1, page.Web.ActualHeight / 2), deltaX = c.X ?? 0, deltaY = dy }));
                await Task.Delay(250, ct);
                return new($"Scrolled {(dy >= 0 ? "down" : "up")} {Math.Abs(dy):0} px.");
            }
            case "wait": return new(await WaitAsync(page, core, c, ct));
            case "find":
            {
                if (string.IsNullOrWhiteSpace(c.Text)) return new("Give text.");
                var r = JsonNode.Parse(await EvalAsync(core, BrowserScripts.Find(c.Text)));
                var n = r?["count"]?.GetValue<int>() ?? 0;
                return new(n == 0 ? $"\"{c.Text}\" isn't on the page." : $"\"{c.Text}\" shows {n} time{(n == 1 ? "" : "s")}; the first is selected and in view{(r?["at"] is { } at ? $" at {at["x"]}, {at["y"]}" : "")}.");
            }
            case "eval" or "script" or "js":
            {
                if (string.IsNullOrWhiteSpace(c.Script)) return new("Give script.");
                var raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                    Json(new { expression = c.Script, awaitPromise = true, returnByValue = true, userGesture = true, replMode = true, timeout = 30_000 }));
                return new(EvalResult(raw));
            }
            case "inspect":
            {
                if (c.Target is not { Length: > 0 } target) return new("Give target.");
                var styles = c.Name?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                return new(BrowserScripts.InspectText(await EvalAsync(core, BrowserScripts.Inspect(target, styles))));
            }
            case "console":
            {
                var text = page.Log.ConsoleText(filter: c.Text);
                if (c.Clear) page.Log.ClearConsole();
                return new(text);
            }
            case "network":
            {
                var text = page.Log.NetworkText(problems: !c.Full, filter: c.Text ?? c.Url);
                if (c.Clear) page.Log.ClearNetwork();
                return new(text);
            }
            case "request":
            {
                if (c.Id is not { Length: > 0 } id) return new("Give id: a request's, from network.");
                if (page.Log.Request(id.Trim('[', ']', ' ')) is not { } req) return new($"No request {id} (network lists them, with their ids).");
                string? body = null;
                if (req.Done && req.Failed is null && !req.Redirected)
                {
                    try { body = BrowserLog.BodyText(await core.CallDevToolsProtocolMethodAsync("Network.getResponseBody", Json(new { requestId = req.Id })), req.MimeType); }
                    catch (Exception ex) { body = "(not available: " + ex.Message.Split('\n')[0] + ")"; }
                }
                else if (!req.Done) body = "(still loading)";
                return new(BrowserLog.RequestText(req, body));
            }
            case "route":
            {
                if (c.Url is not { Length: > 0 } pattern) return new("Give url: the addresses to route (* matches anything: */api/*).");
                var (route, error) = page.Routes.Add(pattern, c.Block, c.Status, c.Body, c.Headers);
                if (route is null) return new(error!);
                await page.ApplyRoutesAsync();
                return new($"Route {route.Describe()}. unroute (id: {route.Id}) takes it away.");
            }
            case "unroute":
            {
                var n = page.Routes.Remove(c.Id);
                await page.ApplyRoutesAsync();
                return new(n == 0 ? $"No route {c.Id}." : $"Took away {n} route{(n == 1 ? "" : "s")}.\n{page.Routes.Text()}");
            }
            case "routes": return new(page.Routes.Text());
            case "add_script":
            {
                if (string.IsNullOrWhiteSpace(c.Script)) return new("Give script.");
                var r = JsonNode.Parse(await core.CallDevToolsProtocolMethodAsync("Page.addScriptToEvaluateOnNewDocument", Json(new { source = c.Script })));
                var id = page.NextScriptId();
                page.InitScripts[id] = r?["identifier"]?.GetValue<string>() ?? "";
                return new($"Added script {id}: it runs before the page's own in every new document of this tab (reload to run it here now).");
            }
            case "remove_script":
            {
                var ids = c.Id is { Length: > 0 } one ? page.InitScripts.Keys.Where(k => k.Equals(one.Trim(), StringComparison.OrdinalIgnoreCase)).ToList() : page.InitScripts.Keys.ToList();
                if (ids.Count == 0) return new(c.Id is null ? "No scripts added." : $"No script {c.Id}.");
                foreach (var id in ids)
                {
                    await core.CallDevToolsProtocolMethodAsync("Page.removeScriptToEvaluateOnNewDocument", Json(new { identifier = page.InitScripts[id] }));
                    page.InitScripts.Remove(id);
                }
                return new($"Removed {string.Join(", ", ids)}.");
            }
            case "storage": return new(BrowserScripts.StorageText(await EvalAsync(core, BrowserScripts.Storage(c.Session, c.Name)), c.Session));
            case "set_storage":
            {
                if (c.Name is not { Length: > 0 } key) return new("Give name (the key) and value (none removes it).");
                await EvalAsync(core, BrowserScripts.SetStorage(c.Session, key, c.Value));
                return new($"{(c.Value is null ? "Removed" : "Set")} {(c.Session ? "sessionStorage" : "localStorage")}[{key}].");
            }
            case "cookies":
            {
                var raw = c.Url is { Length: > 0 } u
                    ? await core.CallDevToolsProtocolMethodAsync("Network.getCookies", Json(new { urls = new[] { u } }))
                    : await AllCookiesAsync(core);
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
                return new(JsonNode.Parse(raw)?["success"]?.GetValue<bool>() == false ? "The browser refused that cookie (check its domain, or secure for https)." : $"Set the cookie {c.Name}{(c.HttpOnly ? " (HttpOnly)" : "")}.");
            }
            case "delete_cookies":
            {
                if (c.Name is not { Length: > 0 } name)
                {
                    if (c.Url is null && c.Domain is null) { await core.CallDevToolsProtocolMethodAsync("Network.clearBrowserCookies", "{}"); return new("Deleted every cookie."); }
                    var raw = c.Url is { Length: > 0 } u ? await core.CallDevToolsProtocolMethodAsync("Network.getCookies", Json(new { urls = new[] { u } }))
                        : await AllCookiesAsync(core);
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
            case "dialog":
            {
                if (page.Dialog is not { } open) return new("No dialog is open.");
                var accept = c.Accept ?? true;
                var args = new JsonObject { ["accept"] = accept };
                if (c.Text is { } answer) args["promptText"] = answer;
                await core.CallDevToolsProtocolMethodAsync("Page.handleJavaScriptDialog", args.ToJsonString());
                await Task.Delay(200, ct);
                return new($"{(accept ? "Accepted" : "Dismissed")} the {open.Type}{(accept && c.Text is { } t ? $" with \"{t}\"" : "")}.");
            }
            case "emulate":
            {
                if (c.Options is not { } options) return new(page.Emulation.Text());
                var (calls, error) = page.Emulation.Apply(options);
                if (error is not null) return new(error);
                foreach (var (method, args) in calls) await core.CallDevToolsProtocolMethodAsync(method, args);
                var reload = options.TryGetProperty("user_agent", out _) || options.TryGetProperty("device", out _) ? " Reload for the server to see the new user agent."
                    : page.Emulation.Cleared ? " Reload for the page to drop what it already read." : "";
                return new(page.Emulation.Text() + reload);
            }
            case "performance":
            {
                await core.CallDevToolsProtocolMethodAsync("Performance.enable", "{}");
                var metrics = await core.CallDevToolsProtocolMethodAsync("Performance.getMetrics", "{}");
                var raw = JsonNode.Parse(await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                    Json(new { expression = BrowserScripts.Performance, awaitPromise = true, returnByValue = true })));
                return new(BrowserScripts.PerformanceText(raw?["result"]?["value"]?.GetValue<string>() ?? "{}", metrics));
            }
            case "downloads": return new(BrowserText.Downloads(BrowserPages.Downloads));
            case "screenshot": return await ScreenshotAsync(core, c, ct);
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
    private static async Task<(double X, double Y, string What, string? Error)> PointAsync(CoreWebView2 core, BrowserCall c, string? target = null)
    {
        if ((target ?? c.Target) is { Length: > 0 } t)
        {
            var at = JsonNode.Parse(await EvalAsync(core, BrowserScripts.Locate(t)));
            if (at?["error"] is { } why) return (0, 0, "", why.GetValue<string>());
            var label = at?["label"]?.GetValue<string>() ?? "";
            return (at!["x"]!.GetValue<double>(), at["y"]!.GetValue<double>(), $"{at["tag"]?.GetValue<string>()}{(label.Length > 0 ? $" \"{label}\"" : "")}", null);
        }
        if (target is null && c.X is { } x && c.Y is { } y) return (x, y, $"the point {x:0}, {y:0}", null);
        return (0, 0, "", "Give target (a ref, a CSS selector or text=Label), or x and y.");
    }

    private static async Task MouseAsync(CoreWebView2 core, string type, double x, double y, string button, int clicks, int modifiers) =>
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", Json(new { type, x, y, button, clickCount = clicks, modifiers, buttons = type == "mouseMoved" && button != "none" ? 1 : 0 }));

    private static async Task ClickAsync(CoreWebView2 core, double x, double y, string button, int count, int modifiers)
    {
        await MouseAsync(core, "mousePressed", x, y, button, count, modifiers);
        await MouseAsync(core, "mouseReleased", x, y, button, count, modifiers);
    }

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

    /// <summary>
    /// A drag from the target to another element (or a point), as a mouse does it: press, move in steps, release. An
    /// HTML drag and drop (draggable, dragstart/drop) is carried through DevTools' drag events, so it lands as a person's.
    /// </summary>
    private static async Task<string> DragAsync(BrowserPage page, CoreWebView2 core, BrowserCall c, CancellationToken ct)
    {
        if (c.Target is not { Length: > 0 }) return "Give target (what to drag) and to (where to drop it), or x and y for the drop.";
        var (x0, y0, what, error) = await PointAsync(core, c, c.Target);
        if (error is not null) return error;
        double x1, y1;
        string where;
        if (c.To is { Length: > 0 } to)
        {
            (x1, y1, where, error) = await PointAsync(core, c, to);
            if (error is not null) return error;
            // Bringing the drop into view may have moved the thing dragged.
            (x0, y0, _, _) = await PointAsync(core, c, c.Target);
        }
        else if (c.X is { } x && c.Y is { } y) (x1, y1, where) = (x, y, $"the point {x:0}, {y:0}");
        else return "Give to: where to drop it (a ref, a selector or text=…), or x and y.";

        var held = page.DragWait = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await core.CallDevToolsProtocolMethodAsync("Input.setInterceptDrags", """{"enabled":true}""");
        try
        {
            await MouseAsync(core, "mouseMoved", x0, y0, "none", 0, 0);
            await MouseAsync(core, "mousePressed", x0, y0, "left", 1, 0);
            const int steps = 8;
            for (var i = 1; i <= steps; i++)
            {
                await MouseAsync(core, "mouseMoved", x0 + (x1 - x0) * i / steps, y0 + (y1 - y0) * i / steps, "left", 0, 0);
                await Task.Delay(16, ct);
            }
            if (await Task.WhenAny(held.Task, Task.Delay(150, ct)) == held.Task)
            {
                var data = JsonNode.Parse(held.Task.Result);
                foreach (var type in new[] { "dragEnter", "dragOver", "drop" })
                    await core.CallDevToolsProtocolMethodAsync("Input.dispatchDragEvent", new JsonObject { ["type"] = type, ["x"] = x1, ["y"] = y1, ["data"] = data?.DeepClone() }.ToJsonString());
            }
            await MouseAsync(core, "mouseReleased", x1, y1, "left", 1, 0);
        }
        finally
        {
            page.DragWait = null;
            await core.CallDevToolsProtocolMethodAsync("Input.setInterceptDrags", """{"enabled":false}""");
        }
        await Task.Delay(200, ct);
        return $"Dragged {what} to {where}.";
    }

    /// <summary>wait: for an element, text, an address, a quiet network, or a time; up to 30 s.</summary>
    private static async Task<string> WaitAsync(BrowserPage page, CoreWebView2 core, BrowserCall c, CancellationToken ct)
    {
        var limit = TimeSpan.FromMilliseconds(Math.Clamp(c.Ms ?? 15_000, 100, MaxWait));
        var until = DateTime.UtcNow + limit;
        Func<Task<bool>>? done = null;
        string what = "", missed = "";
        if (c.Target is { Length: > 0 } target)
        {
            done = async () => JsonNode.Parse(await EvalAsync(core, BrowserScripts.Locate(target)))?["error"] is null;
            (what, missed) = ($"{target} is there.", $"{target} didn't appear");
        }
        else if (c.Text is { Length: > 0 } text)
        {
            done = async () => JsonNode.Parse(await EvalAsync(core, BrowserScripts.Find(text)))?["count"]?.GetValue<int>() > 0;
            (what, missed) = ($"\"{text}\" is on the page.", $"\"{text}\" didn't show");
        }
        else if (c.Url is { Length: > 0 } url)
        {
            done = () => Task.FromResult(core.Source.Contains(url, StringComparison.OrdinalIgnoreCase) || BrowserRoutes.Matches(url, core.Source));
            (what, missed) = ($"The address is {core.Source}.", $"The address didn't come to {url}");
        }
        else if (c.Idle)
        {
            done = () => Task.FromResult(page.Log.Idle(DateTimeOffset.Now, TimeSpan.FromMilliseconds(500)));
            (what, missed) = ("The network is quiet.", $"The network didn't go quiet ({page.Log.InFlight(DateTimeOffset.Now)} requests still loading)");
        }
        if (done is null)
        {
            var ms = Math.Clamp(c.Ms ?? 1000, 0, MaxWait);
            await Task.Delay(ms, ct);
            return $"Waited {ms} ms.";
        }
        while (DateTime.UtcNow < until)
        {
            if (await done()) return c.Url is { Length: > 0 } ? $"The address is {core.Source}." : what;
            await Task.Delay(200, ct);
        }
        return $"{missed} in {limit.TotalSeconds:0.#} s.";
    }

    private static async Task<BrowserReply> ScreenshotAsync(CoreWebView2 core, BrowserCall c, CancellationToken ct)
    {
        var args = new JsonObject { ["format"] = "png", ["captureBeyondViewport"] = c.Full || c.Target is { Length: > 0 } };
        if (c.Target is { Length: > 0 } target)
        {
            var box = JsonNode.Parse(await EvalAsync(core, BrowserScripts.Box(target)));
            if (box?["error"] is { } why) return new(why.GetValue<string>());
            args["clip"] = new JsonObject { ["x"] = box!["x"]!.GetValue<double>(), ["y"] = box["y"]!.GetValue<double>(), ["width"] = box["width"]!.GetValue<double>(), ["height"] = box["height"]!.GetValue<double>(), ["scale"] = 1 };
        }
        else if (c.Full)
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
        var png = Convert.FromBase64String(shot);
        await File.WriteAllBytesAsync(file, png, ct);
        return new("Took a screenshot" + (c.Target is { Length: > 0 } t ? " of " + t + "." : c.Full ? " of the whole page." : " of what's in view."), file, await Services.ChatPictures.ForModelAsync(png));
    }

    /// <summary>Every cookie of the profile: Storage.getCookies, or Network.getAllCookies where the page's session lacks it.</summary>
    private static async Task<string> AllCookiesAsync(CoreWebView2 core)
    {
        try { return await core.CallDevToolsProtocolMethodAsync("Storage.getCookies", "{}"); }
        catch (Exception) { return await core.CallDevToolsProtocolMethodAsync("Network.getAllCookies", "{}"); }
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
        if (s["below"]?.GetValue<int>() is > 0 and var below)
            b.AppendLine($"{below} more out of view: scroll, or snapshot with full: true.");
        b.AppendLine("Text:");
        b.Append(s["text"]?.GetValue<string>() ?? "");
        if (s["textCut"]?.GetValue<bool>() == true) b.Append("\n… (more: snapshot with full: true, or find a word)");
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
