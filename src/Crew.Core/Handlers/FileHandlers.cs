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
/// <param name="Database">
/// A text viewer that works on its file's database (meta.json "database": true, the SQL viewer): Crew answers its
/// database requests (tables, a page of rows, edits) on the file's SQL run configuration. Refused for any other viewer.
/// </param>
/// <param name="Http">
/// A text viewer that sends HTTP requests (meta.json "http": true, the Postman viewer): Crew sends them for it
/// (<see cref="ViewerHttp"/>), as Postman's app does, so a page's CORS rules don't apply. Refused for any other viewer.
/// </param>
/// <param name="Component">
/// A text viewer that draws the file's component (meta.json "component": true): Crew runs the project's own Vite for it
/// and has Claude write the component's example (<see cref="Previews.PreviewServers"/>). Refused for any other viewer.
/// Its Preview is picked per file, never remembered for the type: the first one of a file asks Claude.
/// </param>
/// <param name="Commands">
/// What the viewer adds to its files' menus (meta.json "commands": [{"id", "label", "icon"}]): the Files tree's
/// right-click and the code's menu run one by showing the file in Preview and telling the page its id.
/// </param>
/// <param name="Completion">
/// A script of the viewer's folder the code view loads for its files' suggestions (meta.json "completion":
/// "complete.js"), for the code language <paramref name="Language"/> (meta.json "language", Monaco's id: "sql").
/// </param>
/// <param name="Skill">
/// The handler's skill for AI agents: the full path of its folder's skill.md (how to read, create and change its
/// files), or null. Ask Claude lists every installed one and gives the open file's (<see cref="FileSkills"/>).
/// </param>
/// <param name="Formats">
/// Its <paramref name="Completion"/> script formats its files too (meta.json "format": true, a <c>format(text, engine)</c>):
/// Format and Ctrl+Alt+L run it in the code page when no formatter tool takes the file.
/// </param>
public sealed record FileHandler(
    string Slug, string Name, string Icon, string Description, string Dir, string Kind,
    IReadOnlyList<string> Extensions, IReadOnlyList<string> Filenames, IReadOnlyList<string> Prefixes,
    bool Binary = false, bool Preview = false, bool Preinstalled = false, string? Color = null, string? Version = null,
    string? Editor = null, string? Writes = null, bool Database = false, IReadOnlyList<HandlerCommand>? Commands = null,
    string? Completion = null, string? Language = null, bool Formats = false, string? Skill = null, bool Http = false, bool Component = false)
{
    public bool IsViewer => Kind == HandlerKinds.Viewer;
}

/// <summary>A viewer's command on its files: an id the page is told, the menu's words, a Segoe Fluent glyph.</summary>
public sealed record HandlerCommand(string Id, string Label, string Icon);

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
            var (name, icon, description) = Meta.Read(meta, drawing: false);
            var slug = Path.GetFileName(dir);
            var binary = Str("mode") == "binary";
            return new FileHandler(slug, name ?? slug, icon ?? "\uE8A5", description ?? "", dir, kind!,
                Names("extensions", true).Select(e => e.StartsWith('.') ? e : "." + e).ToList(), Names("filenames", false), Names("prefixes", true),
                Binary: binary, Preview: Str("start") == "preview", Preinstalled: Flag("preinstalled"),
                Color: Meta.Color(meta), Version: Meta.Version(meta),
                Editor: kind == HandlerKinds.Viewer && !binary ? EditorPage(dir, Str("editor")) : null,
                Writes: kind == HandlerKinds.Viewer ? ViewerWrites.Declared(Str("writes")) : null,
                Database: kind == HandlerKinds.Viewer && !binary && Flag("database"),
                Commands: kind == HandlerKinds.Viewer ? CommandsOf(r) : null,
                Completion: kind == HandlerKinds.Viewer && !binary ? OwnFile(dir, Str("completion"), ".js") : null,
                Language: Str("language") is { } lang && System.Text.RegularExpressions.Regex.IsMatch(lang, "^[a-z][a-z0-9-]{0,31}$") ? lang : null,
                Formats: kind == HandlerKinds.Viewer && !binary && Flag("format") && OwnFile(dir, Str("completion"), ".js") is not null,
                Skill: File.Exists(Path.Combine(dir, FileSkills.FileName)) ? Path.Combine(dir, FileSkills.FileName) : null,
                Http: kind == HandlerKinds.Viewer && !binary && Flag("http"),
                Component: kind == HandlerKinds.Viewer && !binary && Flag("component"));
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    /// <summary>
    /// A viewer's editor page: a page (.html) of its own folder, named without a path ("editor.html"), that is there.
    /// Null for anything else, so a handler can't point the Editor out of its folder.
    /// </summary>
    private static string? EditorPage(string dir, string? page) => OwnFile(dir, page, ".html");

    /// <summary>A file of the handler's own folder with that ending, named without a path, that is there; else null.</summary>
    private static string? OwnFile(string dir, string? page, string ending)
    {
        if (string.IsNullOrEmpty(page) || page.Length > 64 || page.StartsWith('.') || !page.EndsWith(ending, StringComparison.OrdinalIgnoreCase)
            || page.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))) return null;
        return File.Exists(Path.Combine(dir, page)) ? page : null;
    }

    /// <summary>meta.json's commands: each with an id (lower-case letters, digits, dashes) and a label; at most 8.</summary>
    private static IReadOnlyList<HandlerCommand> CommandsOf(JsonElement r)
    {
        if (!r.TryGetProperty("commands", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var found = new List<HandlerCommand>();
        foreach (var c in list.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            string? S(string n) => c.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
            if (S("id") is not { } id || !System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z][a-z0-9-]{0,31}$")) continue;
            if (S("label") is not { Length: > 0 and <= 40 } label || found.Any(x => x.Id == id)) continue;
            found.Add(new HandlerCommand(id, label, S("icon") is { Length: 1 } icon ? icon : "\uE756"));
            if (found.Count == 8) break;
        }
        return found;
    }

    /// <summary>
    /// The handler of a kind for a file name: one naming it exactly ("Makefile"), else the longest prefix it starts with
    /// (".env" for ".env.local"), else the longest ending of two parts or more it has (".postman_collection.json", before
    /// .json's handler), else its extension (".md"); null when none takes it.
    /// </summary>
    public static FileHandler? For(IEnumerable<FileHandler> handlers, string fileName, string kind)
    {
        var name = fileName[(fileName.LastIndexOfAny(['/', '\\']) + 1)..];
        var lower = name.ToLowerInvariant();
        var of = handlers.Where(h => h.Kind == kind).ToList();
        if (of.FirstOrDefault(h => h.Filenames.Any(f => f.Equals(name, StringComparison.OrdinalIgnoreCase))) is { } exact) return exact;
        var prefixed = of.SelectMany(h => h.Prefixes.Where(lower.StartsWith).Select(p => (h, p.Length))).OrderByDescending(x => x.Length).FirstOrDefault();
        if (prefixed.h is not null) return prefixed.h;
        var ending = of.SelectMany(h => h.Extensions.Where(e => e.LastIndexOf('.') > 0 && lower.EndsWith(e) && lower.Length > e.Length).Select(e => (h, e.Length)))
            .OrderByDescending(x => x.Length).FirstOrDefault();
        if (ending.h is not null) return ending.h;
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

    /// <summary>Viewers taken out of the gallery, uninstalled at start: React preview (▶ runs the app in Crew's browser instead).</summary>
    public static readonly IReadOnlyList<string> Retired = ["react", "figma"];

    /// <summary>
    /// At start: the gallery's _shared, newer copies of installed handlers, the preinstalled ones never put in before,
    /// and retired ones (<see cref="Retired"/>) uninstalled. Returns the slugs that changed.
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
            // A viewer taken out of the gallery goes from where it was installed too.
            foreach (var slug in Retired)
            {
                var dir = Path.Combine(root, slug);
                if (!Directory.Exists(dir)) continue;
                Directory.Delete(dir, recursive: true);
                state.Installed.Remove(slug);
                changed.Add(slug);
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
