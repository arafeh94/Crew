using System.Globalization;

namespace Crew.Core.Git;

/// <summary>
/// One change the Files tab made to the folder, to undo it: <see cref="From"/> null means it was made there (a new
/// file or folder, a copy, a paste), so undoing removes <see cref="To"/>; otherwise it was moved or renamed from
/// <see cref="From"/>, and undoing moves it back. Full paths (a paste can come from outside the repo).
/// </summary>
public sealed record FileChange(string? From, string To);

/// <summary>
/// The Git tab's Files: the changes it makes to a repo's folder, each on the user's click (new file or folder, rename,
/// move, copy, paste, delete, add to .gitignore). Paths in and out are "/"-separated from the repo's top, unless named
/// full; nothing is written outside the repo. Git itself is never run here: the folder changes, git sees it as usual.
/// </summary>
public static class RepoFileOps
{
    private static readonly char[] Bad = ['<', '>', ':', '"', '|', '?', '*', '\\'];
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Why a typed name can't be used (null when it can). "/" makes folders on the way ("src/app/main.cs"), so each part
    /// is checked: not empty, not "." or "..", none of &lt; &gt; : " | ? * \, no name Windows keeps (CON, NUL, COM1…),
    /// not ending in a dot or space.
    /// </summary>
    public static string? NameProblem(string typed)
    {
        var name = typed.Trim();
        if (name.Length == 0) return "Type a name.";
        if (name.StartsWith('/')) return "Start with a name, not /.";
        foreach (var part in name.Split('/'))
        {
            if (part.Length == 0) return "Two slashes in a row.";
            if (part is "." or "..") return "No . or .. parts.";
            if (part.IndexOfAny(Bad) >= 0 || part.Any(c => c < 32)) return "No < > : \" | ? * or \\ in a name.";
            if (part.EndsWith('.') || part.EndsWith(' ')) return "A name can't end in a dot or space.";
            var stem = part.Split('.')[0];
            if (Reserved.Contains(stem)) return $"Windows keeps the name {stem}.";
            if (part.Length > 255) return "That name is too long.";
        }
        return null;
    }

    /// <summary>The full path of a path from the repo's top ("" is the top itself).</summary>
    public static string Full(string repo, string rel) =>
        rel.Length == 0 ? Path.GetFullPath(repo) : Path.GetFullPath(Path.Combine(repo, rel.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>
    /// A path a setting keeps (an .env file, a source or working folder) as a full path: one with a drive ("C:\…") or a
    /// share ("\\server\…") as it is; any other from the repo's top, with or without "/" or "\" first ("/config/.env"
    /// is the repo's, not the drive's). Null for one that can't be a path (<see cref="PathProblem"/>: "C:x", "NUL").
    /// Run configurations and Project settings read their paths through this one.
    /// </summary>
    public static string? FromTop(string repo, string path)
    {
        var p = path.Trim();
        if (PathProblem(p) is not null) return null;
        if (HasRoot(p)) return Path.TrimEndingDirectorySeparator(p);
        var rel = p.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(rel.Length == 0 ? repo : Path.Join(repo, rel)));
    }

    /// <summary>
    /// Why a path a setting keeps can't be one (null: it can): a ':' anywhere but after a drive letter ("C:x" is a
    /// drive's current folder, "x:y" a file's hidden stream), or a Windows device name as a part of it (CON, PRN, AUX,
    /// NUL, COM1–9, LPT1–9, with or without an extension: "nul.env" is the NUL device too).
    /// </summary>
    public static string? PathProblem(string path)
    {
        var p = path.Trim();
        if (p.Length == 0) return null;
        var afterDrive = HasRoot(p) && p[1] == ':' ? p[2..] : p;
        if (afterDrive.Contains(':')) return $"{p}: a ':' goes only after a drive letter (C:\\…)";
        foreach (var part in p.Split('/', '\\'))
            if (IsDevice(part)) return $"{part.Trim()} is a Windows device name, not a file or folder";
        return null;
    }

    private static bool IsDevice(string part)
    {
        var name = part.Trim();
        var dot = name.IndexOf('.');
        if (dot >= 0) name = name[..dot];
        name = name.TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL"
            || (name.Length == 4 && name[..3] is "COM" or "LPT" && name[3] is >= '1' and <= '9');
    }

    /// <summary>
    /// A path with a drive or a share of its own ("C:\x", "C:/x", "\\server\share"), not one from the repo's top. A drive
    /// takes its separator: "C:" and "C:app.env" (the drive's current folder, whatever that is) are not rooted here.
    /// </summary>
    public static bool HasRoot(string path) =>
        (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/')
        || (path.Length >= 2 && path[0] is '\\' or '/' && path[1] is '\\' or '/');

    /// <summary>A path picked (Browse) as a setting keeps it: from the repo's top with "/" when it's in the repo, else in full.</summary>
    public static string Setting(string repo, string full) => Rel(repo, full) is { Length: > 0 } rel ? rel : full;

    /// <summary>A full path as a path from the repo's top, or null when it's outside the repo (or the top itself: "").</summary>
    public static string? Rel(string repo, string full)
    {
        var top = Path.GetFullPath(repo).TrimEnd(Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(full).TrimEnd(Path.DirectorySeparatorChar);
        if (path.Equals(top, StringComparison.OrdinalIgnoreCase)) return "";
        if (!path.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        return path[(top.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>The folder a path is in ("" for the top).</summary>
    public static string Parent(string rel) => rel.LastIndexOf('/') is var slash and > 0 ? rel[..slash] : "";

    public static string NameOf(string rel) => rel[(rel.LastIndexOf('/') + 1)..];

    public static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    /// <summary>The path is the folder or something in it.</summary>
    public static bool Within(string rel, string folder) =>
        folder.Length == 0 || rel.Equals(folder, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The name New file makes: what was typed, as it is (trimmed; "notes" stays without an extension), or, with nothing
    /// typed, the local time as a .txt ("2026-12-21_14-32-05.txt", no character Windows refuses), with -2, -3… before
    /// the .txt while <paramref name="taken"/> says the folder has that name.
    /// </summary>
    public static string NewFileName(string typed, DateTime now, Func<string, bool> taken)
    {
        var name = typed.Trim().Trim('/');
        if (name.Length > 0) return name;
        var stem = now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        name = stem + ".txt";
        for (var i = 2; taken(name); i++) name = $"{stem}-{i}.txt";
        return name;
    }

    /// <summary>A new folder's name before it's named, as Windows gives it: "New folder", then "New folder (2)" …</summary>
    public static string NewFolderName(Func<string, bool> taken)
    {
        var name = "New folder";
        for (var i = 2; taken(name); i++) name = $"New folder ({i})";
        return name;
    }

    /// <summary>Makes an empty file (and the folders on the way); refuses a name that's there already.</summary>
    public static FileChange NewFile(string repo, string rel)
    {
        var full = Inside(repo, rel);
        if (File.Exists(full) || Directory.Exists(full)) throw new IOException($"{NameOf(rel)} is there already.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using (File.Create(full)) { }
        return new(null, full);
    }

    /// <summary>Makes a folder (and the folders on the way); refuses a name that's there already.</summary>
    public static FileChange NewFolder(string repo, string rel)
    {
        var full = Inside(repo, rel);
        if (File.Exists(full) || Directory.Exists(full)) throw new IOException($"{NameOf(rel)} is there already.");
        Directory.CreateDirectory(full);
        return new(null, full);
    }

    /// <summary>Gives a file or folder another name in the same folder; a change of case only works too.</summary>
    public static FileChange Rename(string repo, string rel, string newName)
    {
        if (NameProblem(newName) is { } why) throw new ArgumentException(why);
        if (newName.Contains('/')) throw new ArgumentException("A new name has no /: move it instead.");
        var from = Inside(repo, rel);
        var to = Inside(repo, Join(Parent(rel), newName.Trim()));
        if (from == to) return new(from, to);
        var caseOnly = from.Equals(to, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(to) || Directory.Exists(to))) throw new IOException($"{newName.Trim()} is there already.");
        MoveExact(from, to, caseOnly);
        return new(from, to);
    }

    /// <summary>
    /// Moves a file or folder (from the repo or outside it) into a folder of the repo, keeping its name. Null when it's
    /// in that folder already. A name taken there is an <see cref="IOException"/>, unless <paramref name="replace"/>:
    /// then <paramref name="remove"/> takes the one there first (to the Recycle Bin, in the app).
    /// </summary>
    public static FileChange? Move(string repo, string sourceFull, string folderRel, bool replace = false, Action<string>? remove = null)
    {
        var source = Path.GetFullPath(sourceFull).TrimEnd(Path.DirectorySeparatorChar);
        var folder = Inside(repo, folderRel);
        var to = Path.Combine(folder, Path.GetFileName(source));
        if (to.Equals(source, StringComparison.OrdinalIgnoreCase)) return null;
        if (Directory.Exists(source) && (folder + Path.DirectorySeparatorChar).StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A folder can't go into itself.");
        if (File.Exists(to) || Directory.Exists(to))
        {
            if (!replace || remove is null) throw new IOException($"{Path.GetFileName(to)} is there already.");
            remove(to);
        }
        MoveExact(source, to, caseOnly: false);
        return new(source, to);
    }

    /// <summary>
    /// Copies a file or folder (from the repo or outside it) into a folder of the repo. A name taken there gets " copy"
    /// (then " copy 2"…), as Explorer and VS Code do: Duplicate is a copy into its own folder.
    /// </summary>
    public static FileChange Copy(string repo, string sourceFull, string folderRel)
    {
        var source = Path.GetFullPath(sourceFull).TrimEnd(Path.DirectorySeparatorChar);
        var folder = Inside(repo, folderRel);
        if (Directory.Exists(source) && (folder + Path.DirectorySeparatorChar).StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !folder.Equals(Path.GetDirectoryName(source), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A folder can't be copied into itself.");
        var to = Path.Combine(folder, FreeName(folder, Path.GetFileName(source)));
        if (Directory.Exists(source)) CopyFolder(source, to);
        else if (File.Exists(source)) File.Copy(source, to);
        else throw new FileNotFoundException($"{Path.GetFileName(source)} isn't there any more.");
        return new(null, to);
    }

    /// <summary>The name itself if nothing in the folder has it, else "name copy.ext", "name copy 2.ext"…</summary>
    public static string FreeName(string folderFull, string name)
    {
        bool Taken(string n) => File.Exists(Path.Combine(folderFull, n)) || Directory.Exists(Path.Combine(folderFull, n));
        if (!Taken(name)) return name;
        var dot = name.LastIndexOf('.');
        var (stem, ext) = dot > 0 ? (name[..dot], name[dot..]) : (name, "");
        for (var i = 1; ; i++)
        {
            var next = stem + (i == 1 ? " copy" : $" copy {i}") + ext;
            if (!Taken(next)) return next;
        }
    }

    /// <summary>Undoes a change: moves it back, or removes what was made (by <paramref name="remove"/>).</summary>
    public static void Undo(FileChange change, Action<string> remove)
    {
        if (change.From is null) { if (File.Exists(change.To) || Directory.Exists(change.To)) remove(change.To); return; }
        if (change.From == change.To) return;
        if (!File.Exists(change.To) && !Directory.Exists(change.To)) throw new FileNotFoundException($"{Path.GetFileName(change.To)} isn't there any more.");
        var caseOnly = change.From.Equals(change.To, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(change.From) || Directory.Exists(change.From))) throw new IOException($"{Path.GetFileName(change.From)} is back there already.");
        Directory.CreateDirectory(Path.GetDirectoryName(change.From)!);
        MoveExact(change.To, change.From, caseOnly);
    }

    /// <summary>
    /// Adds lines to the repo's top .gitignore for these paths, anchored to the top ("/docs/notes.md", a folder as
    /// "/build/"), skipping lines it has; makes the file if there's none. Returns how many lines it added.
    /// </summary>
    public static int AddToGitignore(string repo, IEnumerable<(string Rel, bool Folder)> paths)
    {
        var file = Path.Combine(repo, ".gitignore");
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        var have = new HashSet<string>(text.Split('\n').Select(l => l.Trim()), StringComparer.Ordinal);
        var lines = paths.Select(p => "/" + p.Rel.Trim('/') + (p.Folder ? "/" : "")).Where(l => l.Length > 1 && have.Add(l)).ToList();
        if (lines.Count == 0) return 0;
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var add = (text.Length > 0 && !text.EndsWith('\n') ? nl : "") + string.Join(nl, lines) + nl;
        File.AppendAllText(file, add);
        return lines.Count;
    }

    /// <summary>The full path of a path that has to be in the repo (no climbing out with "..").</summary>
    private static string Inside(string repo, string rel)
    {
        var full = Full(repo, rel);
        if (Rel(repo, full) is null) throw new InvalidOperationException("That's outside the repo.");
        return full;
    }

    private static void MoveExact(string from, string to, bool caseOnly)
    {
        if (caseOnly)
        {
            // Windows sees "a.txt" and "A.txt" as one name: a step through another name changes only the case.
            var step = from + ".crew-rename-" + Guid.NewGuid().ToString("N")[..6];
            MoveExact(from, step, false);
            MoveExact(step, to, false);
            return;
        }
        if (File.Exists(from)) { File.Move(from, to); return; }
        if (!Directory.Exists(from)) throw new FileNotFoundException($"{Path.GetFileName(from)} isn't there any more.");
        if (string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) Directory.Move(from, to);
        else
        {
            // Another drive: Directory.Move can't, so copy, then take the original away (a cut and paste does that).
            CopyFolder(from, to);
            Directory.Delete(from, recursive: true);
        }
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var dir in Directory.GetDirectories(from)) CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
