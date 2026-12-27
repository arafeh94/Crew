using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Phone;
using Microsoft.Web.WebView2.Core;

namespace Crew.App.Services;

/// <summary>
/// PDFs, Word documents and workbooks as pages the phone can show. A PDF has its own; the others are read by the libraries
/// of Crew's viewers in a browser nobody sees (HandlerGallery\_shared\phone), laid out as wide as a phone and printed to a
/// PDF there. So Office isn't needed, no macro runs and nothing is fetched. What breaks is that browser's page, not Crew.
/// </summary>
internal static class DocumentShots
{
    private const string Host = "documents.crew", Top = $"https://{Host}/", Page = Top + "_shared/phone/index.html";
    /// <summary>The letters of a Word document that are laid out: more than the pages that are sent can hold.</summary>
    private const int TextMost = 400_000;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(40);

    /// <param name="Of">The page (from 1) of the sheet that this one goes on with.</param>
    public sealed record OnePage(string Name, int Width, int Height, int? Of = null);

    /// <param name="Pages">Those the phone can ask for.</param>
    /// <param name="Count">All it has; null when that isn't known, only that there are more.</param>
    /// <param name="Grids">The cells of each sheet, by its page.</param>
    /// <param name="Text">What it says; null when that can't be read.</param>
    public sealed record Document(byte[] Pdf, IReadOnlyList<OnePage> Pages, bool Parts, int? Count, IReadOnlyList<JsonObject?> Grids, string? Text)
    {
        /// <summary>Page <paramref name="n"/> (from 1) as a PNG; null when it can't be drawn.</summary>
        public async Task<byte[]?> DrawAsync(int n, int side, CancellationToken ct)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var png = await PdfPages.DrawAsync(Pdf, n, side, Parts ? (Pages[n - 1].Width, Pages[n - 1].Height) : null, ct);
                Log.Write($"timing: a document's page drawn for the phone in {watch.ElapsedMilliseconds} ms");
                return png;
            }
            catch (Exception ex) when (IsDrawing(ex, ct)) { Log.Write("phone: a page wasn't drawn: " + ex.GetType().Name); return null; }
        }
    }

    private static bool IsDrawing(Exception ex, CancellationToken ct) =>
        ex is COMException or TimeoutException or ArgumentException or IOException or JsonException or InvalidOperationException or FormatException or OutOfMemoryException && !ct.IsCancellationRequested;

    /// <summary>Reads a document, off the UI thread; or the sentence that says why not.</summary>
    public static async Task<(Document? Made, string? Error)> MakeAsync(string name, string format, byte[] data, int most, CancellationToken ct)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var made = data.Length == 0 ? (null, PhoneDocument.Empty) : format == PhoneFileList.Pdf ? await PdfAsync(data, most, ct) : await OfficeAsync(name, format, data, most, ct);
            Log.Write($"timing: {format} read for the phone in {watch.ElapsedMilliseconds} ms{(made.Item1 is null ? ": not shown" : "")}");
            return made;
        }
        catch (PdfPages.LockedException) { return (null, PhoneDocument.Locked); }
        catch (Exception ex) when (IsDrawing(ex, ct))
        {
            Log.Write($"phone: a {format} wasn't read: {ex.GetType().Name}");
            return (null, ex switch { TimeoutException => PhoneDocument.Slow, OutOfMemoryException => PhoneDocument.TooBig, _ => PhoneDocument.Broken });
        }
    }

    private static async Task<(Document?, string?)> PdfAsync(byte[] data, int most, CancellationToken ct)
    {
        var (sizes, count) = await PdfPages.SizesAsync(data, most, ct);
        return count == 0 ? (null, PhoneDocument.Empty) : (new(data, [.. sizes.Select(s => new OnePage("", s.Width, s.Height))], false, count, [], await PdfPages.TextAsync(data, ct)), null);
    }

    private static async Task<(Document?, string?)> OfficeAsync(string name, string format, byte[] data, int most, CancellationToken ct)
    {
        var (clean, error) = PhoneDocument.Prepare(data, name);
        if (clean is null) return (null, error);
        var word = format == PhoneFileList.Word;
        var call = Request(("expression", $"{(word ? "word" : "sheets")}('{Convert.ToBase64String(clean)}',{(word ? TextMost : most)})"), ("awaitPromise", true), ("returnByValue", true));
        // One more than are sent, to know whether there are more.
        var print = Request(("preferCSSPageSize", true), ("printBackground", true), ("pageRanges", $"1-{most + 1}"));
        var (said, printed) = await PhoneService.OnUi(() => RunAsync(call, print, ct));
        if (JsonNode.Parse(said)?["result"]?["value"] is not JsonObject value) return (null, PhoneDocument.Broken);
        if ((string?)value["error"] is { } why) return (null, why switch { "locked" => PhoneDocument.Locked, "empty" => PhoneDocument.Empty, _ => PhoneDocument.Broken });
        var pdf = Convert.FromBase64String((string)JsonNode.Parse(printed!)!["data"]!);
        var more = (bool?)value["cut"] == true;
        if (word)
        {
            var (sizes, count) = await PdfPages.SizesAsync(pdf, most, ct);
            return (new(pdf, [.. sizes.Select(s => new OnePage("", s.Width, s.Height))], false, more || count > most ? null : count, [], (string)value["text"]!), null);
        }
        var pages = value["pages"]!.AsArray().Select(p => new OnePage(Short((string)p!["name"]!), (int)p["w"]!, (int)p["h"]!, (int?)p["of"])).ToList();
        return (new(pdf, pages, true, more ? null : pages.Count, [.. value["grids"]!.AsArray().Select(g => g as JsonObject)], (string)value["text"]!), null);
    }

    private static string Short(string name) => name.Length <= 100 ? name : name[..(char.IsHighSurrogate(name[98]) ? 98 : 99)] + "…";

    private static string Request(params (string Name, object Value)[] fields) => PhoneRecord.Object([.. fields.Select(f => (f.Name, (object?)f.Value))]).ToJsonString();

    private static readonly SemaphoreSlim One = new(1, 1);

    /// <summary>What the page answers, and what it is printed. On the UI thread, which only waits here; the browser does the work.</summary>
    private static async Task<(string Said, string? Printed)> RunAsync(string call, string print, CancellationToken ct)
    {
        await One.WaitAsync(ct);
        try
        {
            var env = await WidgetHost.Instance.EnvironmentAsync();
            var controller = await env.CreateCoreWebView2ControllerAsync(CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)App.MainHwnd));
            try
            {
                controller.IsVisible = false;
                controller.Bounds = new Windows.Foundation.Rect(0, 0, 800, 900);
                var core = controller.CoreWebView2;
                // The copies Crew came with, not the installed viewers: they are always there, and always of this version.
                core.SetVirtualHostNameToFolderMapping(Host, FileHandlerHost.GalleryRoot, CoreWebView2HostResourceAccessKind.Deny);
                // The page's own policy allows no other address. This is the second lock on the same door.
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, e) =>
                {
                    if (!e.Request.Uri.StartsWith(Top, StringComparison.Ordinal) && !e.Request.Uri.StartsWith("data:", StringComparison.Ordinal)) e.Response = env.CreateWebResourceResponse(null, 403, "Forbidden", "");
                };
                core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Page;
                core.NewWindowRequested += (_, e) => e.Handled = true;
                var loaded = new TaskCompletionSource<bool>();
                var gone = new TaskCompletionSource<string>();
                core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
                core.ProcessFailed += (_, _) => gone.TrySetException(new IOException("the page is gone"));
                _ = gone.Task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); // seen, also when nobody waits any more
                core.Navigate(Page);
                if (!await loaded.Task.WaitAsync(Limit, ct)) throw new IOException("the page didn't load");
                async Task<string> Do(string method, string with) =>
                    await await Task.WhenAny(core.CallDevToolsProtocolMethodAsync(method, with).AsTask(), gone.Task).WaitAsync(Limit, ct);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var said = await Do("Runtime.evaluate", call);
                if (!said.Contains("\"text\":", StringComparison.Ordinal)) return (said, null);
                var laid = watch.ElapsedMilliseconds;
                var printed = await Do("Page.printToPDF", print);
                Log.Write($"timing: a document laid out in {laid} ms, printed in {watch.ElapsedMilliseconds - laid} ms");
                return (said, printed);
            }
            finally { controller.Close(); }
        }
        finally { One.Release(); }
    }
}
