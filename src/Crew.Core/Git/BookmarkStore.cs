using System.Text.Json;

namespace Crew.Core.Git;

/// <summary>A bookmarked line: the file from the repo's top ("app/x.py") and its 1-based line.</summary>
public sealed record Bookmark(string Path, int Line);

/// <summary>
/// The Git tab's Files bookmarks (F11 marks the cursor's line, Ctrl+F11 lists them), each repo's kept in one JSON file:
/// <c>{ "C:\\repo": { "app/x.py": [12, 40] } }</c>. A file's lines move with its edits while it's open (the page
/// sends them back); a renamed file takes its bookmarks along.
/// </summary>
public sealed class BookmarkStore(string file)
{
    private Dictionary<string, Dictionary<string, List<int>>>? _all;
    private readonly object _gate = new();

    private Dictionary<string, Dictionary<string, List<int>>> All()
    {
        if (_all is not null) return _all;
        _all = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, List<int>>>>(File.ReadAllText(file)) is { } read)
                foreach (var (repo, files) in read)
                    _all[repo] = new Dictionary<string, List<int>>(files.Where(f => f.Value.Count > 0), StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return _all;
    }

    /// <summary>A file's bookmarked lines, in order.</summary>
    public IReadOnlyList<int> Lines(string repo, string path)
    {
        lock (_gate) return All().TryGetValue(repo, out var files) && files.TryGetValue(path, out var lines) ? lines.ToList() : [];
    }

    /// <summary>A repo's bookmarks, by file then line.</summary>
    public IReadOnlyList<Bookmark> List(string repo)
    {
        lock (_gate)
        {
            if (!All().TryGetValue(repo, out var files)) return [];
            return files.OrderBy(f => f.Key, StringComparer.Ordinal).SelectMany(f => f.Value.Select(l => new Bookmark(f.Key, l))).ToList();
        }
    }

    /// <summary>A file's bookmarked lines now (none: it has no bookmark left); false when nothing changed.</summary>
    public bool Set(string repo, string path, IEnumerable<int> lines)
    {
        var next = lines.Where(l => l > 0).Distinct().Order().ToList();
        lock (_gate)
        {
            var all = All();
            if (!all.TryGetValue(repo, out var files)) all[repo] = files = new(StringComparer.Ordinal);
            var was = files.TryGetValue(path, out var old) ? old : [];
            if (was.SequenceEqual(next)) return false;
            if (next.Count == 0) files.Remove(path);
            else files[path] = next;
            if (files.Count == 0) all.Remove(repo);
            Save();
            return true;
        }
    }

    /// <summary>A file or folder renamed or moved: the bookmarks of the files in it follow.</summary>
    public void Move(string repo, string from, string to)
    {
        lock (_gate)
        {
            if (!All().TryGetValue(repo, out var files)) return;
            var moved = files.Keys.Where(p => p == from || p.StartsWith(from + "/", StringComparison.Ordinal)).ToList();
            if (moved.Count == 0) return;
            foreach (var p in moved)
            {
                var lines = files[p];
                files.Remove(p);
                files[to + p[from.Length..]] = lines;
            }
            Save();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_all));
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
