using System.Text;

namespace Crew.Core.Git;

/// <summary>
/// A file of the repo's folder, as the Git tab's Files lists it: its path from the top ("/"-separated) and its git
/// status letter, as the changed-file rows show them: M changed, A new (added or not tracked yet), R renamed, C in
/// conflict; "" unchanged. <see cref="Untracked"/>: git doesn't know it yet (the "Add to .gitignore" kind).
/// </summary>
public sealed record RepoFile(string Path, string Status)
{
    public bool Untracked { get; init; }

    /// <summary>In the folder but ignored by git (.env, .venv/): listed dimmed, never committed.</summary>
    public bool Ignored { get; init; }
}

/// <summary>The Files tab's listing of the folder: what git lists, the empty folders, and what git ignores.</summary>
public sealed record RepoFolder(IReadOnlyList<RepoFile> Files, IReadOnlyList<string> Folders, IReadOnlyList<RepoFile> IgnoredFiles, IReadOnlyList<string> IgnoredFolders);

/// <summary>
/// An uncommitted change, as Commit lists it: the path, its letter (M changed, A new, D deleted, R renamed, C in
/// conflict), the old path of a rename, and whether git doesn't track it yet.
/// </summary>
public sealed record WorkChange(string Path, string Status, string? From = null, bool Untracked = false);

/// <summary>A file's text as the Files tab edits it, the encoding to save it in, or why it can't be shown as text.</summary>
/// <param name="Binary">A zero byte near its start: a viewer may show it, the code view can't.</param>
public sealed record FileText(string? Text, string? Note, Encoding? Encoding, bool Binary, long Size);

/// <summary>The Git tab's Files: what the folder holds (from git), a file's text to show and edit, and saving it back.</summary>
public static class RepoFiles
{
    /// <summary>The largest file the code view opens; a bigger one gets a note instead.</summary>
    public const long MaxShown = 5 * 1024 * 1024;

    /// <summary>How far a file is looked into for a zero byte, the mark of a binary file (as git does).</summary>
    private const int BinaryProbe = 8000;

    /// <summary>
    /// The files from <c>git ls-files -z --cached --others --exclude-standard</c> (tracked, and new ones not ignored), each
    /// once, with its letter from <c>git status --porcelain=v1 -z --untracked-files=all</c>. A file deleted from the
    /// folder isn't listed: the folder doesn't have it (the branch's changes still show it).
    /// </summary>
    public static IReadOnlyList<RepoFile> Parse(string listed, string status)
    {
        var letters = Letters(status);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<RepoFile>();
        foreach (var path in listed.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!seen.Add(path)) continue;
            var (letter, untracked) = letters.GetValueOrDefault(path, ("", false));
            if (letter == "D") continue;
            files.Add(new RepoFile(path, letter) { Untracked = untracked });
        }
        return files;
    }

    /// <summary>
    /// The folders with nothing listed in them, from <c>git ls-files -z --others --exclude-standard --directory</c>
    /// (a folder of new files is one "dir/" entry there, and so is an empty one): those with no file of
    /// <paramref name="files"/> under them, and the folders inside those (<paramref name="inside"/>: a folder's
    /// subfolders, by path from the top), so a new folder made in Files shows before it has a file.
    /// </summary>
    public static IReadOnlyList<string> EmptyFolders(string directories, IReadOnlyList<RepoFile> files, Func<string, IEnumerable<string>> inside, int max = 500)
    {
        var holding = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in files)
            for (var slash = f.Path.IndexOf('/'); slash > 0; slash = f.Path.IndexOf('/', slash + 1)) holding.Add(f.Path[..slash]);
        var found = new List<string>();
        var queue = new Queue<string>();
        foreach (var entry in directories.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            if (entry.EndsWith('/') && entry.TrimEnd('/') is { Length: > 0 } dir && !holding.Contains(dir)) queue.Enqueue(dir);
        while (queue.Count > 0 && found.Count < max)
        {
            var dir = queue.Dequeue();
            found.Add(dir);
            foreach (var sub in inside(dir)) queue.Enqueue(sub);
        }
        return found;
    }

    /// <summary>
    /// What git ignores in the folder, from <c>git ls-files -z --others --ignored --exclude-standard --directory</c>: a
    /// folder git ignores whole is one "dir/" entry (what's in it is read from disk when it's opened, <see cref="Children"/>),
    /// so what's listed under it is left out here.
    /// </summary>
    public static (IReadOnlyList<RepoFile> Files, IReadOnlyList<string> Folders) Ignored(string listing)
    {
        var entries = listing.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var roots = new HashSet<string>(entries.Where(e => e.EndsWith('/')).Select(e => e.TrimEnd('/')).Where(e => e.Length > 0), StringComparer.Ordinal);
        bool Under(string path)
        {
            for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
                if (roots.Contains(path[..slash])) return true;
            return false;
        }
        var files = entries.Where(e => !e.EndsWith('/') && !Under(e)).Distinct(StringComparer.Ordinal)
            .Select(e => new RepoFile(e, "") { Ignored = true }).ToList();
        var folders = roots.Where(f => !Under(f)).Order(StringComparer.Ordinal).ToList();
        return (files, folders);
    }

    /// <summary>
    /// The listing without what Windows hides, as Explorer shows a folder: a file or folder with the Hidden attribute, and
    /// everything inside a hidden folder. <paramref name="hidden"/> says whether a path (relative, with "/") is hidden
    /// itself; each folder is asked once.
    /// </summary>
    public static RepoFolder WithoutHidden(RepoFolder folder, Func<string, bool> hidden)
    {
        var known = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Hidden(string rel)
        {
            if (known.TryGetValue(rel, out var was)) return was;
            var parent = RepoFileOps.Parent(rel);
            var now = (parent.Length > 0 && Hidden(parent)) || hidden(rel);
            known[rel] = now;
            return now;
        }
        return new RepoFolder(
            folder.Files.Where(f => !Hidden(f.Path)).ToList(),
            folder.Folders.Where(d => !Hidden(d)).ToList(),
            folder.IgnoredFiles.Where(f => !Hidden(f.Path)).ToList(),
            folder.IgnoredFolders.Where(d => !Hidden(d)).ToList());
    }

    /// <summary>
    /// What IDEs leave out of a project's tree by default, as PyCharm and IntelliJ do ("Ignored files and folders"):
    /// tool caches and other version controls' folders. Not every git-ignored file: .env and the like still show.
    /// </summary>
    private static readonly HashSet<string> IdeNames = new(StringComparer.OrdinalIgnoreCase)
        { "__pycache__", ".DS_Store", ".git", ".hg", ".svn", "_svn", "CVS", "vssver.scc", "vssver2.scc" };

    private static readonly string[] IdeEndings = [".pyc", ".pyo", ".rbc", ".yarb", "~"];

    /// <summary>A file or folder an IDE leaves out of the tree by its name (<see cref="IdeNames"/>, *.pyc, *~ …).</summary>
    public static bool IdeHidden(string rel)
    {
        var name = rel[(rel.LastIndexOf('/') + 1)..];
        return IdeNames.Contains(name) || IdeEndings.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The file or folder has Windows' Hidden attribute. One that isn't there (deleted) isn't hidden.</summary>
    public static bool HiddenOnDisk(string repo, string rel)
    {
        try { return (File.GetAttributes(RepoFileOps.Full(repo, rel)) & FileAttributes.Hidden) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// What an ignored folder holds, read from disk one level down (its files, and its folders to open in turn), at most
    /// <paramref name="max"/> entries. A folder that can't be read holds nothing.
    /// </summary>
    public static (IReadOnlyList<RepoFile> Files, IReadOnlyList<string> Folders) Children(string repo, string folder, int max = 5000)
    {
        var files = new List<RepoFile>();
        var folders = new List<string>();
        try
        {
            foreach (var entry in new DirectoryInfo(RepoFileOps.Full(repo, folder)).EnumerateFileSystemInfos())
            {
                if (files.Count + folders.Count >= max) break;
                if (IdeHidden(entry.Name)) continue; // __pycache__, .git, *.pyc: left out, as IDEs do
                if ((entry.Attributes & FileAttributes.Hidden) != 0) continue; // hidden by Windows: not shown, as in Explorer
                var rel = folder + "/" + entry.Name;
                if ((entry.Attributes & FileAttributes.Directory) != 0) folders.Add(rel);
                else files.Add(new RepoFile(rel, "") { Ignored = true });
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return (files.OrderBy(f => f.Path, StringComparer.Ordinal).ToList(), folders.Order(StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// The uncommitted changes from <c>git status --porcelain=v1 -z --untracked-files=all</c>, deleted files too, a
    /// rename with its old path, by path.
    /// </summary>
    public static IReadOnlyList<WorkChange> Changes(string status)
    {
        var changes = new List<WorkChange>();
        var entries = status.Split('\0');
        for (var i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.Length < 4) continue;
            var (x, y, path) = (e[0], e[1], e[3..]);
            string? from = null;
            if (x is 'R' or 'C' && i + 1 < entries.Length) from = entries[++i];
            changes.Add(new WorkChange(path, Letter(x, y), from, x == '?'));
        }
        return changes.OrderBy(c => c.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>Each changed path's letter, from porcelain v1 with -z: "XY path", a rename's old path as the next entry.</summary>
    private static Dictionary<string, (string Letter, bool Untracked)> Letters(string status)
    {
        var letters = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
        var entries = status.Split('\0');
        for (var i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.Length < 4) continue;
            var (x, y, path) = (e[0], e[1], e[3..]);
            if (x is 'R' or 'C') i++; // the old path follows: not a file of its own
            letters[path] = (Letter(x, y), x == '?');
        }
        return letters;
    }

    private static string Letter(char x, char y)
    {
        if (x == '?' && y == '?') return "A"; // not tracked yet: new, as far as the folder goes
        if (x == 'U' || y == 'U' || (x == y && x is 'A' or 'D')) return "C"; // unmerged
        if (x == 'D' || y == 'D') return "D"; // gone from the folder
        if (x == 'A') return "A"; // new, edited since or not
        if (x is 'R' or 'C') return "R"; // renamed (or copied), edited since or not
        return "M"; // M, T (type changed)
    }

    /// <summary>A file's text to show (null with a note when it can't be), as <see cref="Read"/> without the encoding.</summary>
    public static (string? Text, string? Note) ReadForView(string fullPath)
    {
        var read = Read(fullPath);
        return (read.Text, read.Note);
    }

    /// <summary>
    /// A file's text and the encoding it's in: UTF-8 (with or without a BOM), UTF-16 or UTF-32 with a BOM, or Latin-1
    /// when it isn't valid UTF-8, so saving it writes back the same bytes for what wasn't edited. A missing file, one
    /// over <see cref="MaxShown"/>, or a binary one (a zero byte near its start) gets a note.
    /// </summary>
    public static FileText Read(string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists) return new(null, "This file isn't in the folder now.", null, false, 0);
        byte[] bytes;
        if (info.Length > MaxShown)
        {
            // Only its start, to tell a binary file (a viewer may show it) from text too big for the code view.
            using var s = File.OpenRead(fullPath);
            bytes = new byte[BinaryProbe];
            bytes = bytes[..s.ReadAtLeast(bytes, BinaryProbe, throwOnEndOfStream: false)];
        }
        else bytes = File.ReadAllBytes(fullPath);
        var bom = Bom(bytes);
        if (bom is null && Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, BinaryProbe)) >= 0)
            return new(null, "A binary file.", null, true, info.Length);
        if (info.Length > MaxShown) return new(null, $"Too big to show here ({info.Length / (1024.0 * 1024.0):0.#} MB).", null, false, info.Length);
        if (bom is { Encoding: var encoding, Skip: var skip }) return new(encoding.GetString(bytes, skip, bytes.Length - skip), null, encoding, false, info.Length);
        try { return new(Strict.GetString(bytes), null, new UTF8Encoding(false), false, info.Length); }
        catch (DecoderFallbackException) { return new(Encoding.Latin1.GetString(bytes), null, Encoding.Latin1, false, info.Length); }
    }

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    private static (Encoding Encoding, int Skip)? Bom(byte[] b) => b switch
    {
        [0xEF, 0xBB, 0xBF, ..] => (new UTF8Encoding(true), 3),
        [0xFF, 0xFE, 0x00, 0x00, ..] => (new UTF32Encoding(false, true), 4),
        [0xFF, 0xFE, ..] => (new UnicodeEncoding(false, true), 2),
        [0xFE, 0xFF, ..] => (new UnicodeEncoding(true, true), 2),
        _ => null,
    };

    /// <summary>Writes the text back in the encoding it was read in (a BOM only if it had one).</summary>
    public static void Save(string fullPath, string text, Encoding encoding) => File.WriteAllText(fullPath, text, encoding);

    /// <summary>The encoding's name as the file view's foot shows it.</summary>
    public static string EncodingName(Encoding e) => e switch
    {
        UTF8Encoding u => u.GetPreamble().Length > 0 ? "UTF-8 BOM" : "UTF-8",
        UnicodeEncoding u => u.GetPreamble() is [0xFE, ..] ? "UTF-16 BE" : "UTF-16 LE",
        UTF32Encoding => "UTF-32",
        _ when e.CodePage == 28591 => "Latin-1",
        _ => e.WebName,
    };
}
