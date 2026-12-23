using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.App.Views;
using Crew.Core.Handlers;

namespace Crew.App.Services;

/// <summary>
/// The Marketplace's file handlers for this user: viewers (Markdown, PDF, Word, pictures…) the Git tab's Files shows a
/// file with, and language packs every code view (Files and the Diff tab) colours code with. The gallery ships in
/// HandlerGallery; installed copies live in LocalState\FileHandlers, synced at start (newer gallery copies, and the
/// preinstalled ones once).
/// </summary>
internal static class FileHandlerHost
{
    public static readonly string GalleryRoot = Path.Combine(AppContext.BaseDirectory, "HandlerGallery");
    public static readonly HandlerStore Store = new(Path.Combine(Paths.LocalState, "FileHandlers"));

    private static IReadOnlyList<FileHandler> _installed = [];
    private static bool _started;

    /// <summary>Installed or removed (also after the start's sync): on the UI thread.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<FileHandler> Installed => _installed;
    public static IReadOnlyList<FileHandler> Gallery() => HandlerGallery.List(GalleryRoot);

    /// <summary>At start, in the background: the sync, then the language packs to the code views.</summary>
    public static void Start()
    {
        if (_started) return; // a new window (theme change) starts the widgets again
        _started = true;
        MonacoDiffView.HandlersRoot = Store.Root;
        _ = Task.Run(() =>
        {
            try
            {
                var changed = Store.Sync(GalleryRoot);
                if (changed.Count > 0) Log.Write($"file handlers: {string.Join(", ", changed)} put in");
            }
            catch (Exception ex) { Log.Write("file handlers: sync: " + ex.Message); }
            Reload();
        });
    }

    public static void Install(FileHandler item)
    {
        Store.Install(item);
        Log.Write($"file handlers: {item.Slug} installed");
        Reload();
    }

    public static void Remove(string slug)
    {
        Store.Remove(slug);
        Log.Write($"file handlers: {slug} removed");
        Reload();
    }

    public static bool IsInstalled(string slug) => _installed.Any(h => h.Slug == slug);

    /// <summary>The installed viewer for a file (by its name), or null.</summary>
    public static FileHandler? ViewerFor(string path) => HandlerGallery.For(_installed, path, HandlerKinds.Viewer);

    /// <summary>The gallery's viewer that would show a file, installed or not (to offer it in Marketplace).</summary>
    public static FileHandler? GalleryViewerFor(string path) => HandlerGallery.For(Gallery(), path, HandlerKinds.Viewer);

    private static void Reload()
    {
        var installed = Store.Installed();
        var packs = installed.Where(h => !h.IsViewer).Select(Pack)
            .Concat(installed.Where(h => h.IsViewer && (h.Completion is not null || h.Language is not null)).Select(Completion)).OfType<object>().ToList();
        App.RunOnUi(() =>
        {
            _installed = installed;
            MonacoDiffView.SetLanguages(packs);
            Changed?.Invoke();
        });
    }

    /// <summary>
    /// A viewer's suggestions engine (meta.json "completion", the SQL package's complete.js) as the code page takes it:
    /// a pack for its language (one of Monaco's own, "existing") whose script the page loads from the viewer's folder.
    /// A viewer with a "language" and no script (Postman's JSON) only gives its files that language in Code.
    /// </summary>
    private static object Completion(FileHandler h) => new
    {
        id = h.Language ?? h.Slug,
        existing = true,
        extensions = h.Extensions,
        completion = h.Completion is null ? null : $"https://handlers.crew/{Uri.EscapeDataString(h.Slug)}/{h.Completion}?v={Uri.EscapeDataString(h.Version ?? "1")}",
    };

    /// <summary>A language pack as the code page takes it: language.json with meta.json's file names.</summary>
    private static object? Pack(FileHandler h)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path.Combine(h.Dir, "language.json"))) is not JsonObject lang) return null;
            lang["extensions"] = new JsonArray(h.Extensions.Select(e => (JsonNode)e).ToArray());
            lang["filenames"] = new JsonArray(h.Filenames.Select(e => (JsonNode)e).ToArray());
            lang["prefixes"] = new JsonArray(h.Prefixes.Select(e => (JsonNode)e).ToArray());
            lang["id"] ??= h.Slug;
            // The grammar goes as text, read by the page: the message is parsed by WebView2's own JSON reader, whose
            // objects come out with their keys sorted. Monarch starts in the grammar's first state and tries a "cases"
            // in its order, so sorted, pseudocode started in blockComment (every word a comment) and "@default" came
            // before "@keywords" (no keywords coloured) in every pack.
            if (lang["grammar"] is JsonObject grammar) lang["grammar"] = grammar.ToJsonString();
            return lang;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            Log.Write($"file handlers: {h.Slug}: {ex.Message}");
            return null;
        }
    }
}
