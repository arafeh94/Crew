using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace Crew.App.Services;

/// <summary>
/// Pictures of a design file (.figcraft, .vectorcraft) as Crew's own viewer draws it, for the agent that made it to look
/// at: no Craft app needed. The viewer's page runs in a browser nobody sees, closed afterwards. On the UI thread.
/// </summary>
internal static class DesignShots
{
    private const string Host = "designs.crew";
    /// <summary>The longest side of a picture in pixels (models shrink larger ones), and the most pictures of a file.</summary>
    private const int Side = 1568, Most = 5;
    private const long MaxBytes = 20 * 1024 * 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(40);

    /// <param name="Pictures">PNG files, with what each shows.</param>
    /// <param name="Error">Why the file can't be drawn (it isn't a design Crew can open), or null.</param>
    public sealed record Shots(IReadOnlyList<(string Path, string Shows)> Pictures, string? Error);

    public static bool Is(string path) =>
        path.EndsWith(".figcraft", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".vectorcraft", StringComparison.OrdinalIgnoreCase);

    /// <summary>Draws the file; its pictures go in <paramref name="folder"/>. Null when Crew couldn't try (no viewer, too big, too slow).</summary>
    public static async Task<Shots?> TakeAsync(string file, string folder, CancellationToken ct)
    {
        if (FileHandlerHost.ViewerFor(file) is not { } viewer || new FileInfo(file) is not { Exists: true, Length: <= MaxBytes }) return null;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var bytes = await File.ReadAllBytesAsync(file, ct);
        try
        {
            if (await RunAsync(viewer.Slug, $"CrewDesignPictures('{Convert.ToBase64String(bytes)}',{Side},{Most}).then(p=>({{pictures:p}}),e=>({{error:String(e&&e.message||e)}}))", ct) is not { } value) return null;
            if ((string?)value["error"] is { } why)
                return new Shots([], file.EndsWith(".figcraft", StringComparison.OrdinalIgnoreCase) && !bytes.AsSpan().StartsWith("PK"u8) ? "it isn't a ZIP holding document.json" : why);
            Directory.CreateDirectory(folder);
            var list = new List<(string, string)>();
            foreach (var p in value["pictures"]!.AsArray())
            {
                var path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(file)}-{list.Count + 1}.png");
                await File.WriteAllBytesAsync(path, Png(p!["data"]), ct);
                list.Add((path, (string)p["name"]!));
            }
            Log.Write($"timing: design drawn for Claude ({list.Count} picture(s)) in {watch.ElapsedMilliseconds} ms");
            return new Shots(list, null);
        }
        catch (Exception ex) when (ex is TimeoutException or JsonException or System.Runtime.InteropServices.COMException)
        {
            Log.Write("design picture: " + ex.Message);
            return null;
        }
    }

    /// <summary>One page of a design as the phone shows it, with the names and sizes of them all.</summary>
    /// <param name="Png">None when the design has no such page.</param>
    public sealed record OnePage(byte[]? Png, IReadOnlyList<(string Name, int Width, int Height)> Pages);

    /// <summary>Draws page <paramref name="n"/> (from 1) of a design's content; null when it can't be drawn.</summary>
    public static async Task<OnePage?> PageAsync(string name, byte[] design, int n, int side, int most, CancellationToken ct)
    {
        if (FileHandlerHost.ViewerFor(name) is not { } viewer || design.Length > MaxBytes) return null;
        return await DrawAsync(viewer.Slug, $"CrewDesignPage('{Convert.ToBase64String(design)}',{n},{side},{most}).then(p=>p,e=>({{error:String(e&&e.message||e)}}))", ct) is { } value
            ? new(value["data"] is { } png ? Png(png) : null, [.. value["pages"]!.AsArray().Select(p => ((string)p!["name"]!, (int)p["w"]!, (int)p["h"]!))]) : null;
    }

    /// <summary>An SVG as a PNG, drawn as a picture: no script in it runs and it loads nothing. Null when it can't be drawn.</summary>
    public static async Task<byte[]?> SvgAsync(byte[] svg, int side, CancellationToken ct) =>
        await DrawAsync(null, $$"""
            new Promise((done, fail) => { const i = new Image(); i.onload = () => done(i); i.onerror = () => fail("not a picture"); i.src = "data:image/svg+xml;base64,{{Convert.ToBase64String(svg)}}"; }).then((i) => {
              const w = i.naturalWidth || 300, h = i.naturalHeight || 300, s = Math.max(1, Math.min(4, 1000 / Math.max(w, h))), k = Math.min(s, {{side}} / Math.max(w, h));
              const c = document.createElement("canvas"); c.width = Math.max(1, Math.round(w * k)); c.height = Math.max(1, Math.round(h * k));
              c.getContext("2d").drawImage(i, 0, 0, c.width, c.height);
              return { data: c.toDataURL("image/png") };
            }).catch((e) => ({ error: String(e && e.message || e) }))
            """, ct) is { } value ? Png(value["data"]) : null;

    private static readonly SemaphoreSlim One = new(1, 1);

    /// <summary>For the phone: one at a time, and what goes wrong is only that it can't be drawn.</summary>
    private static async Task<JsonObject?> DrawAsync(string? viewer, string script, CancellationToken ct)
    {
        await One.WaitAsync(ct);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var value = await RunAsync(viewer, script, ct);
            Log.Write($"timing: drawn for the phone in {watch.ElapsedMilliseconds} ms{(value?["error"] is null ? "" : ": it can't be drawn")}");
            return value?["error"] is null ? value : null;
        }
        catch (Exception ex) when (ex is TimeoutException or System.Runtime.InteropServices.COMException) { Log.Write("phone: a picture wasn't drawn: " + ex.GetType().Name); return null; }
        finally { One.Release(); }
    }

    private static byte[] Png(JsonNode? data) => Convert.FromBase64String(((string)data!).Split(',', 2)[1]);

    /// <summary>What a script answers in a browser nobody sees: in a viewer's page, or in an empty one.</summary>
    private static async Task<JsonObject?> RunAsync(string? viewer, string script, CancellationToken ct)
    {
        var env = await WidgetHost.Instance.EnvironmentAsync();
        var controller = await env.CreateCoreWebView2ControllerAsync(CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)App.MainHwnd));
        try
        {
            controller.IsVisible = false;
            controller.Bounds = new Windows.Foundation.Rect(0, 0, 1200, 900);
            var core = controller.CoreWebView2;
            if (viewer is not null) core.SetVirtualHostNameToFolderMapping(Host, FileHandlerHost.Store.Root, CoreWebView2HostResourceAccessKind.Allow);
            var loaded = new TaskCompletionSource<bool>();
            core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            core.Navigate(viewer is null ? "about:blank" : $"https://{Host}/{Uri.EscapeDataString(viewer)}/index.html");
            if (!await loaded.Task.WaitAsync(Limit, ct)) return null;
            var call = new JsonObject
            {
                ["expression"] = script,
                ["awaitPromise"] = true,
                ["returnByValue"] = true,
            };
            var answer = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", call.ToJsonString()).AsTask().WaitAsync(Limit, ct);
            if (JsonNode.Parse(answer)?["result"]?["value"] is JsonObject value) return value;
            Log.Write("design picture: no answer from the viewer");
            return null;
        }
        finally { controller.Close(); }
    }
}
