using System.Text.Json;
using Crew.Core.Widgets;

namespace Crew.Core.Handlers;

/// <summary>
/// A file handler from the Marketplace: a viewer (a web page that shows a kind of file: Markdown rendered, a PDF, a
/// Word document, a picture) or a language (a grammar that colours a kind of code in the code view and the Diff tab).
/// Which files it takes: exact <see cref="Filenames"/>, then name <see cref="Prefixes"/> (".env" takes .env.local), then
/// <see cref="Extensions"/>.
/// </summary>
/// <param name="Kind"><see cref="HandlerKinds.Viewer"/> or <see cref="HandlerKinds.Language"/>.</param>
/// <param name="Binary">A viewer that reads the file itself (a PDF): no Code view for it.</param>
/// <param name="Preview">A text viewer that a file opens in (Markdown); otherwise the file opens as code with a Preview switch.</param>
/// <param name="Preinstalled">Installed on the first start (and only then: one removed stays removed).</param>
/// <param name="Editor">
/// The page of the handler's folder that edits the format (meta.json "editor": "editor.html", or "index.html" when the
/// viewer's own page does both): the file view's third view, Editor, beside Preview and Code. Null: no Editor. Only a
/// text viewer has one; the page is told it's the editor (crew:file's view) and sends the file's new text back.
/// </param>
/// <param name="Writes">
/// What the viewer may write (meta.json "writes"): <see cref="ViewerWrites.Self"/> its own open file (FigCraft keeps
/// its comments in the .figcraft), <see cref="ViewerWrites.Sidecar"/> only the file beside it named after it (a .fig's
/// comments). Null: neither. Crew checks it on every write (<see cref="ViewerWrites.Allows"/>).
/// </param>
public sealed record FileHandler(
    string Slug, string Name, string Icon, string Description, string Dir, string Kind,
    IReadOnlyList<string> Extensions, IReadOnlyList<string> Filenames, IReadOnlyList<string> Prefixes,
    bool Binary = false, bool Preview = false, bool Preinstalled = false, string? Color = null, string? Version = null,
    string? Editor = null, string? Writes = null)
{
    public bool IsViewer => Kind == HandlerKinds.Viewer;
}

public static class HandlerKinds
{
    public const string Viewer = "viewer", Language = "language";
}

/// <summary>
/// The file handlers shipped with Crew (HandlerGallery\&lt;slug&gt;\ with meta.json, and index.html for a viewer or
/// language.json for a language), and the same layout where they're installed. _shared holds what viewers share.
/// </summary>
public static class HandlerGallery
{
    public const string Shared = "_shared";

    public static IReadOnlyList<FileHandler> List(string root)
    {
        if (!Directory.Exists(root)) return [];
        return Directory.GetDirectories(root)
            .Where(d => !Path.GetFileName(d).StartsWith('_'))
            .Select(Read)
            .OfType<FileHandler>()
            .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A handler's folder as a handler, or null when its meta.json is missing, unreadable or its kind's file is missing.</summary>
    public static FileHandler? Read(string dir)
    {
        var meta = Path.Combine(dir, "meta.json");
        if (!File.Exists(meta)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(meta));
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            string? Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
            bool Flag(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
            List<string> Names(string n, bool lower) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.Trim()).Where(s => s.Length > 0)
                    .Select(s => lower ? s.ToLowerInvariant() : s).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
            var kind = Str("type")?.ToLowerInvariant();
            if (kind == HandlerKinds.Viewer ? !File.Exists(Path.Combine(dir, "index.html"))
                : kind == HandlerKinds.Language ? !File.Exists(Path.Combine(dir, "language.json"))
                : true) return null;
            var (name, icon, description) = Meta.Read(meta);
            var slug = Path.GetFileName(dir);
            var binary = Str("mode") == "binary";
            return new FileHandler(slug, name ?? slug, icon ?? "\uE8A5", description ?? "", dir, kind!,
                Names("extensions", true).Select(e => e.StartsWith('.') ? e : "." + e).ToList(), Names("filenames", false), Names("prefixes", true),
                Binary: binary, Preview: Str("start") == "preview", Preinstalled: Flag("preinstalled"),
                Color: Meta.Color(meta), Version: Meta.Version(meta),
                Editor: kind == HandlerKinds.Viewer && !binary ? EditorPage(dir, Str("editor")) : null,
                Writes: kind == HandlerKinds.Viewer ? ViewerWrites.KindOf(Str("writes")) : null);
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    /// <summary>
    /// A viewer's editor page: a page (.html) of its own folder, named without a path ("editor.html"), that is there.
    /// Null for anything else, so a handler can't point the Editor out of its folder.
    /// </summary>
    private static string? EditorPage(string dir, string? page)
    {
        if (string.IsNullOrEmpty(page) || page.Length > 64 || page.StartsWith('.') || !page.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            || page.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))) return null;
        return File.Exists(Path.Combine(dir, page)) ? page : null;
    }

    /// <summary>
    /// The handler of a kind for a file name: one naming it exactly ("Makefile"), else the longest prefix it starts with
    /// (".env" for ".env.local"), else its extension (".md"); null when none takes it.
    /// </summary>
    public static FileHandler? For(IEnumerable<FileHandler> handlers, string fileName, string kind)
    {
        var name = fileName[(fileName.LastIndexOfAny(['/', '\\']) + 1)..];
        var lower = name.ToLowerInvariant();
        var of = handlers.Where(h => h.Kind == kind).ToList();
        if (of.FirstOrDefault(h => h.Filenames.Any(f => f.Equals(name, StringComparison.OrdinalIgnoreCase))) is { } exact) return exact;
        var prefixed = of.SelectMany(h => h.Prefixes.Where(lower.StartsWith).Select(p => (h, p.Length))).OrderByDescending(x => x.Length).FirstOrDefault();
        if (prefixed.h is not null) return prefixed.h;
        var dot = lower.LastIndexOf('.');
        if (dot < 0) return null;
        var ext = lower[dot..]; // ".gitignore" is its own extension
        return of.FirstOrDefault(h => h.Extensions.Contains(ext));
    }
}

/// <summary>
/// The file handlers installed for this user (LocalState\FileHandlers\&lt;slug&gt;, a copy of the gallery's folder, and
/// _shared). Nobody edits them, so a newer gallery copy simply replaces an installed one at start.
/// handlers.json keeps each installed one's gallery fingerprint, and which preinstalled ones were put in once.
/// </summary>
public sealed class HandlerStore(string root)
{
    private sealed record State(Dictionary<string, string> Installed, List<string> Seeded);

    private readonly object _gate = new();
    public string Root => root;
    private string StateFile => Path.Combine(root, "handlers.json");

    public IReadOnlyList<FileHandler> Installed()
    {
        lock (_gate) return HandlerGallery.List(root);
    }

    public bool IsInstalled(string slug)
    {
        lock (_gate) return HandlerGallery.Read(Path.Combine(root, slug)) is not null;
    }

    /// <summary>Copies a gallery handler in (over an older copy), with the gallery's _shared.</summary>
    public void Install(FileHandler item)
    {
        lock (_gate)
        {
            var state = Load();
            Put(item, state);
            Save(state);
        }
    }

    public void Remove(string slug)
    {
        lock (_gate)
        {
            var dir = Path.Combine(root, slug);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            var state = Load();
            state.Installed.Remove(slug);
            Save(state);
        }
    }

    /// <summary>
    /// At start: the gallery's _shared, newer copies of installed handlers, and the preinstalled ones never put in before.
    /// Returns the slugs that changed.
    /// </summary>
    public IReadOnlyList<string> Sync(string galleryRoot)
    {
        lock (_gate)
        {
            var state = Load();
            var changed = new List<string>();
            foreach (var item in HandlerGallery.List(galleryRoot))
            {
                var installed = HandlerGallery.Read(Path.Combine(root, item.Slug)) is not null;
                if (installed)
                {
                    if (state.Installed.GetValueOrDefault(item.Slug) != WidgetStore.Fingerprint(item.Dir)) { Put(item, state); changed.Add(item.Slug); }
                }
                else if (item.Preinstalled && !state.Seeded.Contains(item.Slug))
                {
                    Put(item, state);
                    changed.Add(item.Slug);
                }
                if (item.Preinstalled && !state.Seeded.Contains(item.Slug)) state.Seeded.Add(item.Slug);
            }
            CopyShared(galleryRoot);
            Save(state);
            return changed;
        }
    }

    private void Put(FileHandler item, State state)
    {
        var to = Path.Combine(root, item.Slug);
        if (Directory.Exists(to)) Directory.Delete(to, recursive: true);
        CopyFolder(item.Dir, to);
        CopyShared(Path.GetDirectoryName(item.Dir)!);
        state.Installed[item.Slug] = WidgetStore.Fingerprint(item.Dir);
    }

    private void CopyShared(string galleryRoot)
    {
        var from = Path.Combine(galleryRoot, HandlerGallery.Shared);
        if (!Directory.Exists(from)) return;
        var to = Path.Combine(root, HandlerGallery.Shared);
        if (Directory.Exists(to) && WidgetStore.Fingerprint(to) == WidgetStore.Fingerprint(from)) return;
        if (Directory.Exists(to)) Directory.Delete(to, recursive: true);
        CopyFolder(from, to);
    }

    private State Load()
    {
        try
        {
            if (File.Exists(StateFile) && JsonSerializer.Deserialize<State>(File.ReadAllText(StateFile)) is { } s)
                return new State(s.Installed ?? [], s.Seeded ?? []);
        }
        catch (Exception e) when (e is JsonException or IOException) { }
        return new State([], []);
    }

    private void Save(State state)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(StateFile, JsonSerializer.Serialize(state));
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(from)) CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
