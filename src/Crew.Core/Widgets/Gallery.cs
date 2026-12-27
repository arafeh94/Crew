using System.Text.Json;

namespace Crew.Core.Widgets;

/// <param name="Color">A theme colour role (accent, success, warning, critical, info, review) that sets the widget's card
/// apart in the gallery, or null for a plain card.</param>
/// <param name="Version">meta.json's "version" (1.2, 2.0.1), shown on its card and in the widget.</param>
/// <param name="Type">meta.json's "type" (game, chat, utility, report), lower-case, shown as a tag on its card.</param>
/// <param name="Featured">Its place in the gallery's featured.json (0 first), or null when it isn't featured.</param>
/// <param name="Skill">A file handler with a skill.md: it tells Ask Claude how to read and make its files (FileSkills).</param>
/// <param name="Preinstalled">meta.json's "preinstalled": true: installed by itself once (<see cref="WidgetStore.InstallPreinstalled"/>).</param>
public record GalleryItem(string Slug, string Name, string Icon, string Description, string Dir, string? Color = null, string? Version = null, string? Type = null, int? Featured = null,
    bool Skill = false, bool Preinstalled = false);

/// <summary>The ready-made widgets shipped with Crew (WidgetGallery\&lt;slug&gt;\ with index.html and meta.json).</summary>
public static class Gallery
{
    /// <summary>The kind of the widget in <paramref name="dir"/>: its meta.json's "type" (game, report…), or null.</summary>
    public static string? TypeOf(string dir) => Meta.Type(Path.Combine(dir, "meta.json"));

    /// <summary>The gallery's list of featured widgets: a JSON array of folder names, in the order they show.</summary>
    public const string FeaturedFile = "featured.json";

    /// <summary>What a widget uses, as <see cref="Uses"/> names it, in the order a store lists them.</summary>
    public static readonly string[] UseKinds = ["jira", "bugs", "ai", "teams", "files", "notify"];

    public static IReadOnlyList<GalleryItem> List(string root)
    {
        if (!Directory.Exists(root)) return [];
        var featured = FeaturedSlugs(root);
        return Directory.GetDirectories(root)
            .Where(d => File.Exists(Path.Combine(d, "index.html")))
            .Select(d =>
            {
                var slug = Path.GetFileName(d);
                var meta = Path.Combine(d, "meta.json");
                var (name, icon, description) = Meta.Read(meta);
                var at = featured.IndexOf(slug);
                return new GalleryItem(slug, name ?? slug, icon ?? WidgetStore.DefaultIcon, description ?? "", d, Meta.Color(meta), Meta.Version(meta), Meta.Type(meta), at >= 0 ? at : null,
                    Preinstalled: Meta.Preinstalled(meta));
            })
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>featured.json's folder names (each once), or none when it's missing or not an array of strings.</summary>
    private static List<string> FeaturedSlugs(string root)
    {
        var path = Path.Combine(root, FeaturedFile);
        if (!File.Exists(path)) return [];
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            return doc.RootElement.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!.Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>
    /// What a widget uses, from the crew calls in its .js and .html files (<see cref="UseKinds"/>, in that order): jira
    /// (reads or changes Jira as the user: crew.jira, comment, attachment, download, jiraProjects), bugs (fills in a bug
    /// report: crew.reportBug), ai (crew.ask), teams (crew.microsoft, crew.clock), files (folders on this PC:
    /// crew.pickFolder, listFiles, folders), notify (crew.notify).
    /// </summary>
    public static IReadOnlyList<string> Uses(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        var calls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".html", StringComparison.OrdinalIgnoreCase)))
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), @"\bcrew\.(\w+)\s*\("))
                calls.Add(m.Groups[1].Value);
        bool Any(params string[] names) => names.Any(calls.Contains);
        var uses = new List<string>();
        if (Any("jira", "comment", "attachment", "download", "jiraProjects")) uses.Add("jira");
        if (Any("reportBug")) uses.Add("bugs");
        if (Any("ask")) uses.Add("ai");
        if (Any("microsoft", "clock")) uses.Add("teams");
        if (Any("pickFolder", "listFiles", "folders")) uses.Add("files");
        if (Any("notify")) uses.Add("notify");
        return uses;
    }
}

/// <summary>A widget's meta.json: {name, icon, description, color, version, type, assets}, each optional.</summary>
internal static class Meta
{
    /// <summary>The colour roles a gallery card can use: theme colours, so the card follows the chosen theme.</summary>
    public static readonly string[] Colors = ["accent", "success", "warning", "critical", "info", "review"];

    /// <summary>The meta's "color", lower-cased, if it names one of <see cref="Colors"/>; anything else is no colour.</summary>
    public static string? Color(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("color", out var v)
                && v.ValueKind == JsonValueKind.String && v.GetString()?.Trim().ToLowerInvariant() is { } c && Colors.Contains(c) ? c : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The meta's "preinstalled": true; anything else is false.</summary>
    public static bool Preinstalled(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("preinstalled", out var v) && v.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// The meta's "assets": {url, sha256, size}, the pack its assets\ folder is downloaded from; null without one. A
    /// field that's missing or wrong stays empty: the widget still needs a pack, and getting it says what's wrong.
    /// </summary>
    public static AssetPack? Assets(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("assets", out var a) || a.ValueKind != JsonValueKind.Object) return null;
            string Str(string n) => a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            return new AssetPack(Str("url"), Str("sha256"), a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var size) ? size : 0);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The meta's "version": digits with up to three dots (1.2, 2.0.1), else null.</summary>
    public static string? Version(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("version", out var v)
                && v.ValueKind == JsonValueKind.String && v.GetString()?.Trim() is { } s
                && System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d{1,4}(\.\d{1,4}){0,3}$") ? s : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The meta's "type": one word of up to 16 letters (game, utility), lower-cased, else null.</summary>
    public static string? Type(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("type", out var v)
                && v.ValueKind == JsonValueKind.String && v.GetString()?.Trim().ToLowerInvariant() is { } s
                && System.Text.RegularExpressions.Regex.IsMatch(s, "^[a-z]{1,16}$") ? s : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The meta's name, icon (the folder's icon.svg when it has one Crew can draw, <see cref="WidgetDrawing"/>, else its glyph) and description.</summary>
    /// <param name="drawing">False: the glyph only (file handlers, whose icons also stand in lists of glyphs).</param>
    public static (string? Name, string? Icon, string? Description) Read(string path, bool drawing = true)
    {
        var drawn = drawing && Path.GetDirectoryName(path) is { } dir ? WidgetDrawing.Read(dir) : null;
        if (!File.Exists(path)) return (null, drawn, null);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            string? Str(string n) => doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(n, out var v)
                && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
            var name = Str("name");
            return (name is { Length: > 24 } ? name[..24] : name, drawn ?? Str("icon"), Str("description"));
        }
        catch (JsonException) { return (null, drawn, null); }
    }
}

/// <summary>
/// The colour role a widget's icon is drawn in (its tile tinted, the glyph in the matching text colour): its own, from
/// meta.json's "color", else one picked from its id, the same every time, so every widget's icon has a colour.
/// </summary>
public static class WidgetColors
{
    public static string Of(string id, string? color)
    {
        if (color is not null && Meta.Colors.Contains(color)) return color;
        var h = 2166136261u; // FNV-1a: string.GetHashCode changes from run to run
        foreach (var ch in id) h = (h ^ ch) * 16777619u;
        return Meta.Colors[h % (uint)Meta.Colors.Length];
    }
}
