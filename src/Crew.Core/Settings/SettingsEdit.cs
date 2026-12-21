using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crew.Core.Settings;

/// <summary>
/// An item of a settings list with an id of its own (<see cref="ProjectCommand"/>): the Settings page's save merges
/// such a list item by item, by id, instead of taking it whole.
/// </summary>
public interface ISettingsItem
{
    string Id { get; }
}

/// <summary>
/// The Settings page's copy of the settings, as it was when the page opened. Saving takes only what the page changed;
/// everything else is what the file holds by then (a branch pinned, a filter saved, a tab opened meanwhile). It covers
/// every setting, so a new one needs no line here. A map of names to values (project colours) is taken name by name,
/// and a list of <see cref="ISettingsItem"/>s (Commands) item by item: the page's changes go on top of the file's, so
/// a colour or a ▶ set elsewhere meanwhile (the Git tab's Project settings) stays unless the page changed that same one.
/// The page stays open and saves again and again: what it shows after a save is still what it showed before (its
/// rows aren't redrawn with the file's values), so a change is counted from that, not from what the save wrote.
/// </summary>
public sealed class SettingsEdit
{
    private static readonly PropertyInfo[] All = typeof(CrewSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() is null).ToArray();

    private readonly CrewSettings _copy;
    // What the page held when it opened, then at its last save before the file's values went in: a change differs from it.
    private Dictionary<string, string> _opened;
    // What the last save wrote. A setting the page doesn't show keeps that in the copy, and it isn't a change either.
    private Dictionary<string, string> _written;
    // What the page held at the save under way (TakeUnchangedFrom, then Saved).
    private Dictionary<string, string>? _held;

    public SettingsEdit(CrewSettings copy)
    {
        _copy = copy;
        _opened = _written = Snapshot(copy);
    }

    /// <summary>Puts the file's value in the copy for every setting the page left as it was.</summary>
    public void TakeUnchangedFrom(CrewSettings onDisk)
    {
        _held = Snapshot(_copy);
        foreach (var p in All)
        {
            var now = _held[p.Name];
            if (now == _opened[p.Name] || now == _written[p.Name]) p.SetValue(_copy, p.GetValue(onDisk));
            else if (p.PropertyType == typeof(Dictionary<string, string>)) p.SetValue(_copy, Merge(p, (Dictionary<string, string>?)p.GetValue(_copy), (Dictionary<string, string>?)p.GetValue(onDisk)));
            else if (ItemsOf(p.PropertyType) is { } item) p.SetValue(_copy, MergeItems(p, item, (IList?)p.GetValue(_copy), (IList?)p.GetValue(onDisk)));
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

    /// <summary>
    /// The file's list with the items the page added, changed or removed (by id) done to it. The file's order for the
    /// rest; a new one goes after the item the page has before it. An item the page didn't change keeps the file's
    /// value, and one removed elsewhere meanwhile stays removed; one the page changed comes back.
    /// </summary>
    private IList MergeItems(PropertyInfo p, Type item, IList? now, IList? onDisk)
    {
        string Json(ISettingsItem i) => JsonSerializer.Serialize(i, item, SettingsStore.Json);
        var page = Items(now);
        var opened = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var i in Items((IList?)JsonSerializer.Deserialize(_opened[p.Name], p.PropertyType, SettingsStore.Json)))
            opened.TryAdd(i.Id, Json(i));
        // Added or changed on the page.
        var mine = new Dictionary<string, ISettingsItem>(StringComparer.Ordinal);
        foreach (var i in page)
            if (!opened.TryGetValue(i.Id, out var was) || was != Json(i)) mine.TryAdd(i.Id, i);
        var kept = page.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);

        var merged = new List<ISettingsItem>();
        foreach (var i in Items(onDisk))
        {
            if (opened.ContainsKey(i.Id) && !kept.Contains(i.Id)) continue; // the page removed it
            merged.Add(mine.Remove(i.Id, out var changed) ? changed : i);
        }
        var at = 0;
        foreach (var i in page)
        {
            var found = merged.FindIndex(m => m.Id == i.Id);
            if (found >= 0) at = found + 1;
            else if (mine.Remove(i.Id, out var added)) merged.Insert(at++, added);
        }

        var list = (IList)Activator.CreateInstance(p.PropertyType)!;
        foreach (var i in merged) list.Add(i);
        return list;
    }

    private static List<ISettingsItem> Items(IList? list) => list?.OfType<ISettingsItem>().ToList() ?? [];

    /// <summary>The item type of a <c>List&lt;T&gt;</c> of <see cref="ISettingsItem"/>s; null for any other setting.</summary>
    private static Type? ItemsOf(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) && typeof(ISettingsItem).IsAssignableFrom(type.GetGenericArguments()[0])
            ? type.GetGenericArguments()[0]
            : null;

    /// <summary>
    /// A list one page edits while another can change it too (Project settings' Hidden and Files' Hide): the list as it
    /// is <paramref name="now"/>, with only what the page added and removed since <paramref name="opened"/> done to it,
    /// so a change made elsewhere meanwhile stays. In <paramref name="now"/>'s order, added ones after.
    /// </summary>
    public static List<string> Apply(IEnumerable<string> now, IEnumerable<string> opened, IEnumerable<string> edited, StringComparer comparer)
    {
        var removed = opened.Except(edited, comparer).ToHashSet(comparer);
        var list = now.Where(x => !removed.Contains(x)).Distinct(comparer).ToList();
        list.AddRange(edited.Except(opened, comparer).Where(x => !list.Contains(x, comparer)));
        return list;
    }

    /// <summary>The copy was saved: changes are counted from here (the page can stay open).</summary>
    public void Saved()
    {
        _written = Snapshot(_copy);
        _opened = _held ?? _written;
        _held = null;
    }

    private static Dictionary<string, string> Snapshot(CrewSettings s) => All.ToDictionary(p => p.Name, p => Text(p, s));

    private static string Text(PropertyInfo p, CrewSettings s) => JsonSerializer.Serialize(p.GetValue(s), p.PropertyType, SettingsStore.Json);
}
