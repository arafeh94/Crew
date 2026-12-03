using System.Text.Json;

namespace Crew.Core.Widgets;

public record GalleryItem(string Slug, string Name, string Icon, string Description, string Dir);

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
                var (name, icon, description) = Meta.Read(Path.Combine(d, "meta.json"));
                return new GalleryItem(slug, name ?? slug, icon ?? WidgetStore.DefaultIcon, description ?? "", d);
            })
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>A widget's meta.json: {name, icon, description}, each optional.</summary>
internal static class Meta
{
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
