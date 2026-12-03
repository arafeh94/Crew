using System.Text.Json;

namespace Crew.Core.Widgets;

/// <summary>A button a widget puts on its own tab: an id the page gets back on click, a Segoe Fluent Icons glyph, a name.</summary>
public record TabButton(string Id, string Icon, string Label);

/// <summary>Reads the list a widget passes to crew.tabButtons([...]).</summary>
public static class TabButtons
{
    public const int Max = 3;

    public static IReadOnlyList<TabButton> Read(JsonElement list)
    {
        if (list.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return [];
        if (list.ValueKind != JsonValueKind.Array) throw new ArgumentException("tabButtons takes a list of {id, icon, label}");
        var buttons = new List<TabButton>();
        foreach (var b in list.EnumerateArray())
        {
            string Str(string n) => b.ValueKind == JsonValueKind.Object && b.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
            var (id, icon, label) = (Str("id"), Str("icon"), Str("label"));
            if (id.Length == 0) throw new ArgumentException("each tab button needs an id");
            if (icon.Length is 0 or > 2) throw new ArgumentException($"tab button {id}: icon is one Segoe Fluent Icons glyph, e.g. \"\\uE768\"");
            if (buttons.Any(x => x.Id == id)) throw new ArgumentException($"two tab buttons with the id {id}");
            buttons.Add(new TabButton(id, icon, label.Length > 40 ? label[..40] : label.Length == 0 ? id : label));
        }
        if (buttons.Count > Max) throw new ArgumentException($"at most {Max} tab buttons");
        return buttons;
    }
}
