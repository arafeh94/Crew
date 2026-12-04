namespace Crew.Core.Widgets;

/// <summary>A file in a widget's own storage. Name: its path in there, with "/" between folders ("attachments/10001/report.pdf").</summary>
public record StoredFile(string Name, long Size, DateTimeOffset Modified);

/// <summary>
/// crew.files: each widget's own folder of files (Widgets\&lt;id&gt;\files), next to its code but not in it, so the files
/// survive changes to the widget, Undo, reinstalls and restarts, and go when the widget is removed. A widget sees only
/// its own folder: names can't leave it. A file being written is "name.part" until it is whole, and isn't listed.
/// </summary>
public sealed class WidgetFileStore(WidgetStore widgets)
{
    public const string Partial = ".part";

    public string Dir(string id) => Path.Combine(widgets.Dir(id), "files");

    /// <summary>A name made into a path inside the widget's folder; throws on empty names, "..", drive letters and the like.</summary>
    public string PathOf(string id, string name)
    {
        var parts = (name ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
        var bad = Path.GetInvalidFileNameChars();
        if (parts.Count == 0 || parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(bad) >= 0 || p.EndsWith('.')))
            throw new ArgumentException($"not a file name: \"{name}\" (use letters, digits and / between folders)");
        if (parts[^1].EndsWith(Partial, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException($"names can't end in {Partial}");
        var root = Path.GetFullPath(Dir(id)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, Path.Combine([.. parts])));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException($"not a file name: \"{name}\"");
        return full;
    }

    /// <summary>The name as Crew keeps it ("a/b.txt"), for replies.</summary>
    public string NameOf(string id, string path) =>
        Path.GetRelativePath(Dir(id), path).Replace(Path.DirectorySeparatorChar, '/');

    public StoredFile? Get(string id, string name)
    {
        var path = PathOf(id, name);
        return File.Exists(path) ? Describe(id, path) : null;
    }

    public IReadOnlyList<StoredFile> List(string id, string? folder = null)
    {
        var root = string.IsNullOrWhiteSpace(folder) ? Dir(id) : PathOf(id, folder);
        if (!Directory.Exists(root)) return [];
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => !p.EndsWith(Partial, StringComparison.OrdinalIgnoreCase))
            .Select(p => Describe(id, p))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public StoredFile Save(string id, string name, byte[] bytes)
    {
        var path = PathOf(id, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + Partial;
        File.WriteAllBytes(part, bytes);
        File.Move(part, path, overwrite: true);
        return Describe(id, path);
    }

    /// <summary>Writes a file from a stream (a download): into name.part, which becomes the file only once it is whole.</summary>
    public async Task<StoredFile> SaveAsync(string id, string name, Func<Stream, Task> write)
    {
        var path = PathOf(id, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + Partial;
        try
        {
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await write(file);
            File.Move(part, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
        return Describe(id, path);
    }

    /// <summary>Removes a file, or a whole folder of them. False if there was nothing by that name.</summary>
    public bool Remove(string id, string name)
    {
        var path = PathOf(id, name);
        if (File.Exists(path)) { File.Delete(path); Prune(id, Path.GetDirectoryName(path)!); return true; }
        if (Directory.Exists(path)) { Directory.Delete(path, true); Prune(id, Path.GetDirectoryName(path)!); return true; }
        return false;
    }

    /// <summary>Every byte the widget keeps.</summary>
    public long Size(string id) =>
        Directory.Exists(Dir(id)) ? Directory.EnumerateFiles(Dir(id), "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length) : 0;

    private StoredFile Describe(string id, string path)
    {
        var f = new FileInfo(path);
        return new StoredFile(NameOf(id, path), f.Length, f.LastWriteTimeUtc);
    }

    /// <summary>Empty folders left by a removal go too, up to the widget's folder.</summary>
    private void Prune(string id, string dir)
    {
        var root = Path.GetFullPath(Dir(id)).TrimEnd(Path.DirectorySeparatorChar);
        while (Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar).Length > root.Length
               && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir)!;
        }
    }
}
