namespace Crew.Core.Git;

/// <summary>
/// Changed files as a folder tree, as in PyCharm's changes view: each level under its parent, a chain of folders with
/// nothing else in them on one line ("app/modules"), folders before files, both by name. The Diff tab, a commit's files
/// and Ask Claude's changes all list their files with it.
/// </summary>
public sealed class FileTree<T>
{
    /// <summary>A line of the list: a folder (with its <see cref="Folder"/>) or a file.</summary>
    public abstract record Row(int Depth);
    public sealed record FolderRow(Folder Node, string Name, int Depth) : Row(Depth);
    public sealed record FileRow(T File, string Name, int Depth) : Row(Depth);

    public sealed class Folder
    {
        internal readonly SortedDictionary<string, Folder> Folders = new(StringComparer.OrdinalIgnoreCase);
        internal readonly List<(string Name, T File)> Files = [];
        /// <summary>Folded: its insides aren't in <see cref="Rows"/>.</summary>
        public bool Closed { get; set; }
        /// <summary>Where it is from the top ("app/modules"); "" for the top itself.</summary>
        public string Path { get; internal init; } = "";
    }

    private readonly Folder _root = new();

    /// <param name="folders">Folders to show even with no file in them (the Files tab's new empty folder), by path.</param>
    public FileTree(IEnumerable<T> files, Func<T, string> path, IEnumerable<string>? folders = null)
    {
        foreach (var f in files)
        {
            var parts = path(f).Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            At(parts[..^1]).Files.Add((parts[^1], f));
        }
        foreach (var folder in folders ?? []) At(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The folder at these parts from the top, made on the way when missing.</summary>
    private Folder At(IEnumerable<string> parts)
    {
        var node = _root;
        foreach (var part in parts)
        {
            if (!node.Folders.TryGetValue(part, out var child))
                node.Folders[part] = child = new Folder { Path = node.Path.Length == 0 ? part : node.Path + "/" + part };
            node = child;
        }
        return node;
    }

    /// <summary>Every folder's path, inside folded ones too (Expand all).</summary>
    public IReadOnlyList<string> FolderPaths()
    {
        var paths = new List<string>();
        void Walk(Folder f)
        {
            foreach (var sub in f.Folders.Values) { paths.Add(sub.Path); Walk(sub); }
        }
        Walk(_root);
        return paths;
    }

    /// <summary>
    /// Folds every folder <paramref name="closed"/> says by its path, opens the others (the Files tab: folders closed
    /// until opened, and the ones opened stay open when the list is read again).
    /// </summary>
    public void Fold(Func<string, bool> closed) => Fold(_root, closed);

    private static void Fold(Folder folder, Func<string, bool> closed)
    {
        foreach (var sub in folder.Folders.Values)
        {
            sub.Closed = closed(sub.Path);
            Fold(sub, closed);
        }
    }

    /// <summary>The lines as they show now, without what's in folded folders.</summary>
    public IReadOnlyList<Row> Rows()
    {
        var rows = new List<Row>();
        Walk(_root, 0, rows, all: false);
        return rows;
    }

    /// <summary>
    /// The lines one level inside a folder's line, as they show once it's opened (folded or not now): the Files tab
    /// builds them before it is opened, so opening it doesn't wait.
    /// </summary>
    public IReadOnlyList<Row> Inside(FolderRow folder)
    {
        var rows = new List<Row>();
        Walk(folder.Node, folder.Depth + 1, rows, all: false, deep: false);
        return rows;
    }

    /// <summary>Every file in the order listed, folded or not (previous / next file).</summary>
    public IReadOnlyList<T> Files()
    {
        var rows = new List<Row>();
        Walk(_root, 0, rows, all: true);
        return rows.OfType<FileRow>().Select(r => r.File).ToList();
    }

    private static void Walk(Folder folder, int depth, List<Row> rows, bool all, bool deep = true)
    {
        foreach (var (first, sub) in folder.Folders)
        {
            var (name, node) = (first, sub);
            while (node.Files.Count == 0 && node.Folders.Count == 1)
            {
                (var next, node) = node.Folders.First();
                name += "/" + next;
            }
            rows.Add(new FolderRow(node, name, depth));
            if (deep && (all || !node.Closed)) Walk(node, depth + 1, rows, all);
        }
        foreach (var (name, file) in folder.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)) rows.Add(new FileRow(file, name, depth));
    }
}
