using System.Text.Json;

namespace Crew.Core.Widgets;

/// <param name="Color">A theme colour role (accent, success, warning, critical, info, review) that sets the widget's card
/// apart in the gallery, or null for a plain card.</param>
/// <param name="Version">meta.json's "version" (1.2, 2.0.1), shown on its card and in the widget.</param>
/// <param name="Type">meta.json's "type" (game, chat, utility, report), lower-case, shown as a tag on its card.</param>
public record GalleryItem(string Slug, string Name, string Icon, string Description, string Dir, string? Color = null, string? Version = null, string? Type = null);

/// <summary>The ready-made widgets shipped with Crew (WidgetGallery\&lt;slug&gt;\ with index.html and meta.json).</summary>
public static class Gallery
{
    public static IReadOnlyList<GalleryItem> List(string root)
    {
        if (!Directory.Exists(root)) return [];
        return Directory.GetDirectories(root)
            .Where(d => File.Exists(Path.Combine(d, "index.html")))
            .Select(d =>
            {
                var slug = Path.GetFileName(d);
                var meta = Path.Combine(d, "meta.json");
                var (name, icon, description) = Meta.Read(meta);
                return new GalleryItem(slug, name ?? slug, icon ?? WidgetStore.DefaultIcon, description ?? "", d, Meta.Color(meta), Meta.Version(meta), Meta.Type(meta));
            })
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>A widget's meta.json: {name, icon, description, color, version, type}, each optional.</summary>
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

    public static (string? Name, string? Icon, string? Description) Read(string path)
    {
        if (!File.Exists(path)) return (null, null, null);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            string? Str(string n) => doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(n, out var v)
                && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
            var name = Str("name");
            return (name is { Length: > 24 } ? name[..24] : name, Str("icon"), Str("description"));
        }
        catch (JsonException) { return (null, null, null); }
    }
}
