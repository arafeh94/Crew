using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Browser;

/// <summary>
/// The page-side scripts behind select, inspect, storage, find and performance, and how their answers read for the
/// agent. Each returns a JSON string ({error} when the target isn't there).
/// </summary>
public static partial class BrowserScripts
{
    /// <summary>
    /// Picks an option of a &lt;select&gt; by its value or its label (case aside), as a person would: input and change
    /// fire. Several, comma separated, for a multiple select. {picked: [labels]} or {error, options}.
    /// </summary>
    public static string Select(string target, string value) => WithTarget(target, """
          const f = find(t);
          if (f.error) return JSON.stringify({ error: f.error });
          let el = f.el;
          if (el.tagName !== "SELECT") el = el.closest("label")?.control || el.querySelector?.("select") || el;
          if (el.tagName !== "SELECT") return JSON.stringify({ error: t + " is a " + el.tagName.toLowerCase() + ", not a <select>: click it, then click the option." });
          const wants = (el.multiple ? __VALUE__.split(",") : [__VALUE__]).map((w) => w.trim().toLowerCase());
          const opts = [...el.options];
          const pick = wants.map((w) => opts.find((o) => o.value.toLowerCase() === w) || opts.find((o) => o.label.trim().toLowerCase() === w)
            || opts.find((o) => o.label.trim().toLowerCase().includes(w)));
          if (pick.some((o) => !o)) return JSON.stringify({ error: "No option " + __VALUE__ + ".", options: opts.map((o) => o.label.trim() + (o.value !== o.label.trim() ? " (" + o.value + ")" : "")).slice(0, 50) });
          el.focus();
          for (const o of opts) o.selected = pick.includes(o);
          el.dispatchEvent(new Event("input", { bubbles: true }));
          el.dispatchEvent(new Event("change", { bubbles: true }));
          return JSON.stringify({ picked: pick.map((o) => o.label.trim()) });
        """.Replace("__VALUE__", JsonSerializer.Serialize(value)));

    /// <summary>The computed styles inspect gives when none are named.</summary>
    public static readonly string[] InspectStyles =
    [
        "display", "position", "top", "left", "z-index", "visibility", "opacity", "width", "height", "box-sizing", "margin", "padding",
        "border", "border-radius", "color", "background-color", "background-image", "font-family", "font-size", "font-weight", "line-height",
        "text-align", "white-space", "overflow", "flex-direction", "justify-content", "align-items", "gap", "grid-template-columns",
        "transform", "pointer-events", "cursor",
    ];

    /// <summary>
    /// An element as DevTools' Elements panel shows it: tag, attributes, box, visibility, computed styles (those named,
    /// else <see cref="InspectStyles"/>), its HTML and text, and where it sits.
    /// </summary>
    public static string Inspect(string target, IReadOnlyList<string>? styles = null) => WithTarget(target, """
          const f = find(t);
          if (f.error) return JSON.stringify({ error: f.error });
          const el = f.el;
          const r = el.getBoundingClientRect();
          const cs = getComputedStyle(el);
          const styles = {};
          for (const name of __STYLES__) { const v = cs.getPropertyValue(name); if (v !== "") styles[name] = v; }
          const attrs = {};
          for (const a of el.attributes) if (a.name !== "data-crew-ref") attrs[a.name] = a.value.slice(0, 300);
          if (el.type === "password" && "value" in attrs) attrs.value = "•••";
          const path = [];
          for (let e = el; e && e.nodeType === 1 && path.length < 6; e = e.parentElement)
            path.unshift(e.tagName.toLowerCase() + (e.id ? "#" + e.id : "") + (e.classList.length ? "." + [...e.classList].slice(0, 2).join(".") : ""));
          const visible = r.width > 0 && r.height > 0 && cs.visibility !== "hidden" && cs.display !== "none" && Number(cs.opacity) !== 0;
          const cx = r.left + r.width / 2, cy = r.top + r.height / 2;
          const top = visible && cx >= 0 && cy >= 0 && cx < innerWidth && cy < innerHeight ? document.elementFromPoint(cx, cy) : null;
          const covered = top && top !== el && !el.contains(top) ? top.tagName.toLowerCase() + (top.id ? "#" + top.id : "") + (top.classList.length ? "." + top.classList[0] : "") : null;
          let html = el.outerHTML.replace(/ data-crew-ref="e\d+"/g, "");
          if (el.type === "password") html = html.replace(/ value="[^"]*"/, ' value="•••"');
          return JSON.stringify({
            tag: el.tagName.toLowerCase(), attributes: attrs, path: path.join(" > "),
            box: { x: Math.round(r.left), y: Math.round(r.top), width: Math.round(r.width), height: Math.round(r.height) },
            visible, inView: r.bottom > 0 && r.top < innerHeight && r.right > 0 && r.left < innerWidth, covered,
            focused: document.activeElement === el, disabled: !!el.disabled, children: el.children.length,
            value: "value" in el && el.type !== "password" ? String(el.value).slice(0, 300) : undefined,
            text: (el.innerText || "").trim().slice(0, 500), html: html.slice(0, 4000), htmlCut: html.length > 4000, styles });
        """.Replace("__STYLES__", JsonSerializer.Serialize(styles is { Count: > 0 } ? styles : InspectStyles)));

    /// <summary>inspect's JSON as the agent reads it.</summary>
    public static string InspectText(string json)
    {
        var s = JsonNode.Parse(json);
        if (s is null) return "The page gave nothing back.";
        if (s["error"] is { } error) return error.GetValue<string>();
        var b = new StringBuilder();
        var box = s["box"];
        b.AppendLine($"<{s["tag"]}> at {box?["x"]},{box?["y"]} size {box?["width"]}×{box?["height"]} · {(s["visible"]?.GetValue<bool>() == true ? "visible" : "hidden")}" +
            $"{(s["inView"]?.GetValue<bool>() == false ? ", out of view" : "")}{(s["covered"] is { } c && c.GetValueKind() == JsonValueKind.String ? $", covered by {c}" : "")}" +
            $"{(s["focused"]?.GetValue<bool>() == true ? ", focused" : "")}{(s["disabled"]?.GetValue<bool>() == true ? ", disabled" : "")}");
        b.AppendLine("Path: " + s["path"]);
        if (s["attributes"] is JsonObject attrs && attrs.Count > 0)
            b.AppendLine("Attributes: " + string.Join(" ", attrs.Select(a => $"{a.Key}=\"{a.Value}\"")));
        if (s["value"] is { } value) b.AppendLine($"Value: \"{value}\"");
        if (s["styles"] is JsonObject styles) b.AppendLine("Styles: " + string.Join("; ", styles.Select(x => $"{x.Key}: {x.Value}")));
        if (s["text"]?.GetValue<string>() is { Length: > 0 } text) b.AppendLine("Text: " + text);
        b.AppendLine($"Children: {s["children"]}");
        b.Append("HTML: " + s["html"]);
        if (s["htmlCut"]?.GetValue<bool>() == true) b.Append("\n… (cut)");
        return b.ToString();
    }

    /// <summary>
    /// The page's localStorage (sessionStorage when <paramref name="session"/>): every key, or the one named. Values
    /// are cut at 2000 characters unless one key is asked.
    /// </summary>
    public static string Storage(bool session, string? key) => """
        (() => {
          const s = __STORE__;
          const key = __KEY__;
          if (key !== null) return JSON.stringify({ origin: location.origin, key, value: s.getItem(key) });
          const items = {};
          for (let i = 0; i < s.length && i < 300; i++) { const k = s.key(i); const v = s.getItem(k) || ""; items[k] = v.length > 2000 ? v.slice(0, 2000) + "…" : v; }
          return JSON.stringify({ origin: location.origin, count: s.length, items });
        })()
        """.Replace("__STORE__", session ? "sessionStorage" : "localStorage").Replace("__KEY__", key is null ? "null" : JsonSerializer.Serialize(key));

    /// <summary>Sets a key of the page's localStorage (sessionStorage when <paramref name="session"/>), or removes it when <paramref name="value"/> is null.</summary>
    public static string SetStorage(bool session, string key, string? value) => """
        (() => {
          const s = __STORE__;
          const v = __VALUE__;
          if (v === null) s.removeItem(__KEY__); else s.setItem(__KEY__, v);
          return JSON.stringify({ origin: location.origin, count: s.length });
        })()
        """.Replace("__STORE__", session ? "sessionStorage" : "localStorage").Replace("__KEY__", JsonSerializer.Serialize(key))
        .Replace("__VALUE__", value is null ? "null" : JsonSerializer.Serialize(value));

    /// <summary>storage's JSON as the agent reads it.</summary>
    public static string StorageText(string json, bool session)
    {
        var s = JsonNode.Parse(json);
        var what = session ? "sessionStorage" : "localStorage";
        if (s is null) return "The page gave nothing back.";
        if (s["key"] is { } key)
            return s["value"] is { } v && v.GetValueKind() == JsonValueKind.String ? $"{what}[{key}] of {s["origin"]}:\n{v.GetValue<string>()}" : $"{s["origin"]}'s {what} has no {key}.";
        var items = s["items"] as JsonObject;
        if (items is null || items.Count == 0) return $"{s["origin"]}'s {what} is empty.";
        var b = new StringBuilder($"{s["origin"]}'s {what}, {s["count"]} key{(s["count"]?.GetValue<int>() == 1 ? "" : "s")}:\n");
        foreach (var (k, v) in items) b.AppendLine($"- {k} = {v?.GetValue<string>()}");
        return b.ToString().TrimEnd();
    }

    /// <summary>
    /// Finds text on the page as Ctrl+F does: how many times it shows, and the first one selected and scrolled into view.
    /// </summary>
    public static string Find(string text) => """
        (() => {
          const want = __TEXT__;
          const all = (document.body ? document.body.innerText : "").toLowerCase();
          let count = 0;
          for (let i = all.indexOf(want.toLowerCase()); i >= 0 && count < 10000; i = all.indexOf(want.toLowerCase(), i + Math.max(1, want.length))) count++;
          getSelection().removeAllRanges();
          const found = count > 0 && window.find(want, false, false, true);
          let at = null;
          if (found && getSelection().rangeCount) {
            const r = getSelection().getRangeAt(0);
            (r.startContainer.parentElement || document.body).scrollIntoView({ block: "center", behavior: "instant" });
            const b = r.getBoundingClientRect();
            at = { x: Math.round(b.left + b.width / 2), y: Math.round(b.top + b.height / 2) };
          }
          return JSON.stringify({ count, at });
        })()
        """.Replace("__TEXT__", JsonSerializer.Serialize(text));

    /// <summary>
    /// The page's timing as DevTools' Performance panel sums it up: navigation (first byte, DOM ready, load), paints
    /// (first contentful, largest), layout shift, long tasks, the resources it loaded (count, bytes, the slowest), and
    /// the JavaScript heap. A promise: the paints observed buffered.
    /// </summary>
    public const string Performance = """
        new Promise((done) => {
          const out = { url: location.href };
          const nav = performance.getEntriesByType("navigation")[0];
          if (nav) out.nav = { ttfb: nav.responseStart - nav.startTime, domReady: nav.domContentLoadedEventEnd - nav.startTime,
            load: nav.loadEventEnd > 0 ? nav.loadEventEnd - nav.startTime : null, transfer: nav.transferSize, type: nav.type };
          const fcp = performance.getEntriesByName("first-contentful-paint")[0];
          if (fcp) out.fcp = fcp.startTime;
          const res = performance.getEntriesByType("resource");
          out.resources = { count: res.length, bytes: res.reduce((a, r) => a + (r.transferSize || 0), 0),
            slowest: [...res].sort((a, b) => b.duration - a.duration).slice(0, 5).map((r) => ({ url: r.name, ms: Math.round(r.duration), type: r.initiatorType })) };
          if (performance.memory) out.heap = { used: performance.memory.usedJSHeapSize, total: performance.memory.totalJSHeapSize };
          out.nodes = document.getElementsByTagName("*").length;
          let lcp = null, cls = 0, long = 0, longMs = 0;
          const types = PerformanceObserver.supportedEntryTypes || [];
          const watch = (type, take) => { if (!types.includes(type)) return; try { new PerformanceObserver((l) => l.getEntries().forEach(take)).observe({ type, buffered: true }); } catch (e) {} };
          watch("largest-contentful-paint", (e) => { lcp = e.startTime; });
          watch("layout-shift", (e) => { if (!e.hadRecentInput) cls += e.value; });
          watch("longtask", (e) => { long++; longMs += e.duration; });
          setTimeout(() => { out.lcp = lcp; out.cls = cls; out.longTasks = { count: long, ms: longMs }; done(JSON.stringify(out)); }, 50);
        })
        """;

    /// <summary>performance's JSON (and DevTools' Performance.getMetrics, when read) as the agent reads it.</summary>
    public static string PerformanceText(string json, string? metrics = null)
    {
        var s = JsonNode.Parse(json);
        if (s is null) return "The page gave nothing back.";
        static string Ms(JsonNode? n) => n is null || n.GetValueKind() != JsonValueKind.Number ? "—" : Math.Round(n.GetValue<double>()).ToString(CultureInfo.InvariantCulture) + " ms";
        var b = new StringBuilder();
        if (s["nav"] is { } nav)
            b.AppendLine($"Navigation ({nav["type"]}): first byte {Ms(nav["ttfb"])}, DOM ready {Ms(nav["domReady"])}, load {Ms(nav["load"])}, document {BrowserLog.Bytes((long)(nav["transfer"]?.GetValue<double>() ?? 0))}");
        b.AppendLine($"Paint: first contentful {Ms(s["fcp"])}, largest contentful {Ms(s["lcp"])}; layout shift {(s["cls"]?.GetValue<double>() ?? 0).ToString("0.###", CultureInfo.InvariantCulture)}");
        if (s["longTasks"] is { } lt) b.AppendLine($"Long tasks: {lt["count"]} ({Ms(lt["ms"])} in all)");
        if (s["resources"] is { } res)
        {
            b.AppendLine($"Resources: {res["count"]}, {BrowserLog.Bytes((long)(res["bytes"]?.GetValue<double>() ?? 0))} over the network");
            foreach (var r in res["slowest"]?.AsArray() ?? [])
                if (r is not null) b.AppendLine($"  {r["ms"]} ms {r["type"]} {r["url"]}");
        }
        if (s["heap"] is { } heap) b.AppendLine($"JS heap: {BrowserLog.Bytes((long)(heap["used"]?.GetValue<double>() ?? 0))} used of {BrowserLog.Bytes((long)(heap["total"]?.GetValue<double>() ?? 0))}");
        b.Append($"DOM: {s["nodes"]} elements");
        if (metrics is not null && JsonNode.Parse(metrics)?["metrics"]?.AsArray() is { } list)
        {
            var m = list.OfType<JsonNode>().ToDictionary(x => x["name"]?.GetValue<string>() ?? "", x => x["value"]?.GetValue<double>() ?? 0);
            string Sec(string k) => m.TryGetValue(k, out var v) ? Math.Round(v * 1000).ToString(CultureInfo.InvariantCulture) + " ms" : "—";
            b.Append($"\nSince the page opened: script {Sec("ScriptDuration")}, layout {Sec("LayoutDuration")} ({(m.TryGetValue("LayoutCount", out var lc) ? lc : 0)} layouts), " +
                $"style {Sec("RecalcStyleDuration")}, tasks {Sec("TaskDuration")}; listeners {(m.TryGetValue("JSEventListeners", out var ev) ? ev : 0)}");
        }
        return b.ToString();
    }

    /// <summary>An element's box in the page (CSS pixels from the document's top-left) for a screenshot of it: {x, y, width, height} or {error}.</summary>
    public static string Box(string target) => WithTarget(target, """
          const f = find(t);
          if (f.error) return JSON.stringify({ error: f.error });
          f.el.scrollIntoView({ block: "nearest", behavior: "instant" });
          const r = f.el.getBoundingClientRect();
          return JSON.stringify({ x: r.left + scrollX, y: r.top + scrollY, width: Math.max(1, r.width), height: Math.max(1, r.height) });
        """);

    /// <summary>A file input at a target, or the one a label or button holds, marked so DevTools can hand it files. {ok} or {error}.</summary>
    public static string FileInput(string target) => WithTarget(target, """
          const f = find(t);
          if (f.error) return JSON.stringify({ error: f.error });
          let el = f.el;
          if (!(el.tagName === "INPUT" && el.type === "file")) el = el.control || el.querySelector?.("input[type=file]") || el.closest("form")?.querySelector("input[type=file]")
            || document.querySelectorAll("input[type=file]").length === 1 && document.querySelector("input[type=file]") || el;
          if (!(el.tagName === "INPUT" && el.type === "file")) return JSON.stringify({ error: t + " isn't a file input, and none goes with it." });
          document.querySelectorAll("[data-crew-upload]").forEach((e) => e.removeAttribute("data-crew-upload"));
          el.setAttribute("data-crew-upload", "1");
          return JSON.stringify({ ok: true, multiple: el.multiple });
        """);
}
