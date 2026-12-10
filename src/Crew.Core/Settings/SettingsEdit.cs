using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crew.Core.Settings;

/// <summary>
/// The Settings page's copy of the settings, as it was when the page opened. Saving takes only what the page changed;
/// everything else is what the file holds by then (a branch pinned, a filter saved, a tab opened meanwhile). It covers
/// every setting, so a new one needs no line here.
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
            if (Text(p, _copy) == _opened[p.Name]) p.SetValue(_copy, p.GetValue(onDisk));
    }

    /// <summary>The copy was saved: changes are counted from here (the page can stay open).</summary>
    public void Saved() => _opened = Snapshot(_copy);

    private static Dictionary<string, string> Snapshot(CrewSettings s) => All.ToDictionary(p => p.Name, p => Text(p, s));

    private static string Text(PropertyInfo p, CrewSettings s) => JsonSerializer.Serialize(p.GetValue(s), p.PropertyType, SettingsStore.Json);
}
