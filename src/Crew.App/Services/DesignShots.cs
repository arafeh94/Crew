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
        var env = await WidgetHost.Instance.EnvironmentAsync();
        var controller = await env.CreateCoreWebView2ControllerAsync(CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)App.MainHwnd));
        try
        {
            controller.IsVisible = false;
            controller.Bounds = new Windows.Foundation.Rect(0, 0, 1200, 900);
            var core = controller.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(Host, FileHandlerHost.Store.Root, CoreWebView2HostResourceAccessKind.Allow);
            var loaded = new TaskCompletionSource<bool>();
            core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            core.Navigate($"https://{Host}/{Uri.EscapeDataString(viewer.Slug)}/index.html");
            if (!await loaded.Task.WaitAsync(Limit, ct)) return null;
            var call = new JsonObject
            {
                ["expression"] = $"CrewDesignPictures('{Convert.ToBase64String(bytes)}',{Side},{Most}).then(p=>({{pictures:p}}),e=>({{error:String(e&&e.message||e)}}))",
                ["awaitPromise"] = true,
                ["returnByValue"] = true,
            };
            var answer = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", call.ToJsonString()).AsTask().WaitAsync(Limit, ct);
            if (JsonNode.Parse(answer)?["result"]?["value"] is not JsonObject value)
            {
                Log.Write("design picture: no answer from the viewer");
                return null;
            }
            if ((string?)value["error"] is { } why)
                return new Shots([], file.EndsWith(".figcraft", StringComparison.OrdinalIgnoreCase) && !bytes.AsSpan().StartsWith("PK"u8) ? "it isn't a ZIP holding document.json" : why);
            Directory.CreateDirectory(folder);
            var list = new List<(string, string)>();
            foreach (var p in value["pictures"]!.AsArray())
            {
                var path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(file)}-{list.Count + 1}.png");
                await File.WriteAllBytesAsync(path, Convert.FromBase64String(((string)p!["data"]!).Split(',', 2)[1]), ct);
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
        finally { controller.Close(); }
    }
}
