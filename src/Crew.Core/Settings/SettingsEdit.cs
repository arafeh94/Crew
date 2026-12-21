using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crew.Core.Settings;

/// <summary>
/// The Settings page's copy of the settings, as it was when the page opened. Saving takes only what the page changed;
/// everything else is what the file holds by then (a branch pinned, a filter saved, a tab opened meanwhile). It covers
/// every setting, so a new one needs no line here. A map of names to values (project colours) is taken name by name:
/// the page's changes go on top of the file's, so a colour set elsewhere meanwhile (the Git tab's Project settings)
/// stays unless the page changed that same one.
/// </summary>
public sealed class SettingsEdit
{
    private static readonly PropertyInfo[] All = typeof(CrewSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() is null).ToArray();

    private readonly CrewSettings _copy;
    private Dictionary<string, string> _opened;

    public SettingsEdit(CrewSettings copy)
    {
        _copy = copy;
        _opened = Snapshot(copy);
    }

    /// <summary>Puts the file's value in the copy for every setting the page left as it was.</summary>
    public void TakeUnchangedFrom(CrewSettings onDisk)
    {
        foreach (var p in All)
        {
            if (Text(p, _copy) == _opened[p.Name]) p.SetValue(_copy, p.GetValue(onDisk));
            else if (p.PropertyType == typeof(Dictionary<string, string>)) p.SetValue(_copy, Merge(p, (Dictionary<string, string>?)p.GetValue(_copy), (Dictionary<string, string>?)p.GetValue(onDisk)));
        }
    }

    /// <summary>The file's map with the names the page added, changed or removed done to it.</summary>
    private Dictionary<string, string> Merge(PropertyInfo p, Dictionary<string, string>? now, Dictionary<string, string>? onDisk)
    {
        now ??= [];
        var opened = new Dictionary<string, string>(JsonSerializer.Deserialize<Dictionary<string, string>>(_opened[p.Name], SettingsStore.Json) ?? [], now.Comparer);
        var merged = new Dictionary<string, string>(onDisk ?? [], now.Comparer);
        foreach (var (name, value) in now)
            if (!opened.TryGetValue(name, out var was) || was != value) merged[name] = value;
        foreach (var name in opened.Keys)
            if (!now.ContainsKey(name)) merged.Remove(name);
        return merged;
    }

    /// <summary>The copy was saved: changes are counted from here (the page can stay open).</summary>
    public void Saved() => _opened = Snapshot(_copy);

    private static Dictionary<string, string> Snapshot(CrewSettings s) => All.ToDictionary(p => p.Name, p => Text(p, s));

    private static string Text(PropertyInfo p, CrewSettings s) => JsonSerializer.Serialize(p.GetValue(s), p.PropertyType, SettingsStore.Json);
}
