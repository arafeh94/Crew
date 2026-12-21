namespace Crew.Core.Widgets;

/// <summary>
/// One place in the launcher, as Settings keeps it: a widget (<see cref="Id"/> only) or a folder (<see cref="Items"/>,
/// its widgets in order, and its <see cref="Name"/>).
/// </summary>
public sealed class LauncherEntry
{
    public string Id { get; set; } = "";
    public string? Name { get; set; }
    public List<string>? Items { get; set; }
}

/// <summary>
/// The owner's own arrangement of the widget launcher, as Launchpad's: the widgets and folders in the order they were
/// dragged to, a folder holding widgets in its own order. A folder never holds a folder; a folder left with one widget
/// becomes that widget again, in the folder's place; an empty one goes. Widgets installed since come last, by name;
/// uninstalled ones leave (<see cref="Sync"/>). The Marketplace isn't part of it: the launcher always shows it last.
/// </summary>
public sealed class LauncherLayout
{
    /// <summary>A folder's id starts with this: never a widget's (a widget id is a folder name on disk).</summary>
    public const string FolderPrefix = "\u0002folder:";

    public const string DefaultFolderName = "Folder";

    private sealed class Folder(string id, string name, List<string> items)
    {
        public string Id { get; } = id;
        public string Name { get; set; } = name;
        public List<string> Items { get; } = items;
    }

    /// <summary>The top level, in order: widget ids and folder ids.</summary>
    private readonly List<string> _top = [];
    private readonly Dictionary<string, Folder> _folders = new(StringComparer.Ordinal);

    /// <summary>The layout Settings kept (null or empty: none yet, every widget by name).</summary>
    public static LauncherLayout From(IEnumerable<LauncherEntry>? saved)
    {
        var layout = new LauncherLayout();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in saved ?? [])
        {
            if (e.Items is { } items)
            {
                if (!IsFolder(e.Id) || layout._folders.ContainsKey(e.Id)) continue;
                var kept = items.Where(i => i.Length > 0 && !IsFolder(i) && seen.Add(i)).ToList();
                layout._folders[e.Id] = new Folder(e.Id, Clean(e.Name) ?? DefaultFolderName, kept);
                layout._top.Add(e.Id);
            }
            else if (e.Id.Length > 0 && !IsFolder(e.Id) && seen.Add(e.Id)) layout._top.Add(e.Id);
        }
        layout.Tidy();
        return layout;
    }

    /// <summary>For Settings.</summary>
    public List<LauncherEntry> ToSettings() => _top
        .Select(id => _folders.TryGetValue(id, out var f)
            ? new LauncherEntry { Id = id, Name = f.Name, Items = [.. f.Items] }
            : new LauncherEntry { Id = id })
        .ToList();

    public static bool IsFolder(string id) => id.StartsWith(FolderPrefix, StringComparison.Ordinal);

    /// <summary>The top level in order: widgets and folders.</summary>
    public IReadOnlyList<string> Top => _top;

    /// <summary>A folder's widgets in order (empty for an id that isn't a folder).</summary>
    public IReadOnlyList<string> Items(string folder) => _folders.TryGetValue(folder, out var f) ? f.Items : [];

    public string NameOf(string folder) => _folders.TryGetValue(folder, out var f) ? f.Name : "";

    /// <summary>The folder a widget is in, or null when it's on the top level (or nowhere).</summary>
    public string? FolderOf(string widget) => _folders.Values.FirstOrDefault(f => f.Items.Contains(widget))?.Id;

    /// <summary>Every widget, in the order shown: the top level, each folder's in its place.</summary>
    public IEnumerable<string> Widgets => _top.SelectMany(id => _folders.TryGetValue(id, out var f) ? (IEnumerable<string>)f.Items : [id]);

    /// <summary>
    /// Follows what's installed (<paramref name="installed"/>: id and name): uninstalled widgets leave, new ones come
    /// last by name. True when it changed.
    /// </summary>
    public bool Sync(IEnumerable<(string Id, string Name)> installed)
    {
        var now = installed.DistinctBy(w => w.Id, StringComparer.Ordinal).ToList();
        var ids = now.Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        var changed = _top.RemoveAll(id => !IsFolder(id) && !ids.Contains(id)) > 0;
        foreach (var f in _folders.Values) changed |= f.Items.RemoveAll(id => !ids.Contains(id)) > 0;
        var placed = Widgets.ToHashSet(StringComparer.Ordinal);
        foreach (var (id, _) in now
                     .Where(w => !placed.Contains(w.Id))
                     .OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(w => w.Id, StringComparer.Ordinal))
        {
            _top.Add(id);
            changed = true;
        }
        return Tidy() | changed;
    }

    /// <summary>Puts <paramref name="id"/> (a widget or a folder on the top level) at <paramref name="to"/> of the top level.</summary>
    public bool Move(string id, int to)
    {
        var from = _top.IndexOf(id);
        if (from < 0) return false;
        to = Math.Clamp(to, 0, _top.Count - 1);
        if (to == from) return false;
        _top.RemoveAt(from);
        _top.Insert(to, id);
        return true;
    }

    /// <summary>
    /// Drops widget <paramref name="widget"/> (top level) on <paramref name="target"/>: into it when it's a folder (last),
    /// else a new folder of the two in the target's place. Returns the folder's id, or null when it can't be (a folder
    /// dragged, a widget on itself).
    /// </summary>
    public string? Merge(string widget, string target)
    {
        if (IsFolder(widget) || widget == target || !_top.Contains(widget) || !_top.Contains(target)) return null;
        if (_folders.TryGetValue(target, out var into))
        {
            _top.Remove(widget);
            into.Items.Add(widget);
            return into.Id;
        }
        var folder = new Folder(NewFolderId(), DefaultFolderName, [target, widget]);
        _folders[folder.Id] = folder;
        _top[_top.IndexOf(target)] = folder.Id;
        _top.Remove(widget);
        return folder.Id;
    }

    /// <summary>Puts a widget of <paramref name="folder"/> at <paramref name="to"/> in it.</summary>
    public bool MoveInFolder(string folder, string widget, int to)
    {
        if (!_folders.TryGetValue(folder, out var f)) return false;
        var from = f.Items.IndexOf(widget);
        if (from < 0) return false;
        to = Math.Clamp(to, 0, f.Items.Count - 1);
        if (to == from) return false;
        f.Items.RemoveAt(from);
        f.Items.Insert(to, widget);
        return true;
    }

    /// <summary>
    /// Takes a widget out of its folder onto the top level, just after the folder (or at <paramref name="to"/>). A folder
    /// left with one widget becomes it; an empty one goes.
    /// </summary>
    public bool TakeOut(string widget, int? to = null)
    {
        if (FolderOf(widget) is not { } id) return false;
        var f = _folders[id];
        f.Items.Remove(widget);
        var at = to is { } t ? Math.Clamp(t, 0, _top.Count) : _top.IndexOf(id) + 1;
        _top.Insert(at, widget);
        Tidy();
        return true;
    }

    /// <summary>Renames a folder (trimmed; empty or the same: nothing).</summary>
    public bool Rename(string folder, string name)
    {
        if (!_folders.TryGetValue(folder, out var f) || Clean(name) is not { } clean || clean == f.Name) return false;
        f.Name = clean;
        return true;
    }

    private const int NameMax = 40;

    private static string? Clean(string? name) =>
        name?.Trim() is { Length: > 0 } n ? (n.Length > NameMax ? n[..NameMax] : n) : null;

    private string NewFolderId()
    {
        var n = 1;
        while (_folders.ContainsKey(FolderPrefix + n)) n++;
        return FolderPrefix + n;
    }

    /// <summary>A folder of one becomes its widget in its place; an empty one goes. True when one did.</summary>
    private bool Tidy()
    {
        var changed = false;
        for (var i = _top.Count - 1; i >= 0; i--)
        {
            if (!_folders.TryGetValue(_top[i], out var f)) continue;
            if (f.Items.Count > 1) continue;
            _folders.Remove(f.Id);
            if (f.Items.Count == 1) _top[i] = f.Items[0];
            else _top.RemoveAt(i);
            changed = true;
        }
        return changed;
    }
}
