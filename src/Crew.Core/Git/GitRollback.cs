using System.Globalization;
using System.Text.Json;

namespace Crew.Core.Git;

/// <summary>
/// One path as it was before a rollback, to put it back: whether it was in the folder (its bytes are kept in the
/// backup's "disk" folder), and its index entry (<paramref name="Mode"/> and <paramref name="Sha"/>; null when git
/// didn't have it staged), the staged content kept in the backup's "index" folder when it wasn't the last commit's.
/// </summary>
public sealed record RollbackEntry(string Path, bool OnDisk, string? Mode, string? Sha, bool IndexKept);

/// <summary>
/// What a rollback kept before it changed anything (<see cref="GitRollback.UndoAsync"/> puts it back): the changed
/// files it rolled back (<paramref name="Files"/>), and each path they touch as it was (a rename's both sides).
/// </summary>
public sealed record RollbackBackup(string Repo, string Folder, DateTimeOffset At, IReadOnlyList<string> Files, IReadOnlyList<RollbackEntry> Entries);

/// <summary>What a rollback did: the changes it rolled back, the files it took out of the folder, and the ones it left (and why).</summary>
public sealed record RollbackResult(RollbackBackup? Backup, IReadOnlyList<WorkChange> RolledBack, IReadOnlyList<string> Removed, IReadOnlyList<(string Path, string Why)> Left);

/// <summary>
/// The Git tab's Rollback (PyCharm's): uncommitted changes to files go, each file back to the last commit, on the
/// user's click. A changed file (staged, unstaged or both) and a deleted one come back as HEAD has them; a rename's
/// both sides go back; a new file (staged or not tracked) is unstaged and taken out of the folder (by the caller's
/// <c>remove</c>: the Recycle Bin in the app). A file in conflict (mid-merge), a submodule and a repo inside the repo
/// are left as they are. Before anything changes, every path is kept (its bytes, and its index entry with the staged
/// content) in a backup folder, so <see cref="UndoAsync"/> puts the folder and the index back as they were.
/// </summary>
public sealed class GitRollback(IGitRunner git)
{
    private const string Submodule = "160000";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>
    /// The changes a pick covers: a picked file, or every change under a picked folder ("" is the whole repo). A rename
    /// is covered by either of its names.
    /// </summary>
    public static IReadOnlyList<WorkChange> Covered(IReadOnlyList<WorkChange> changes, IEnumerable<string> picked)
    {
        var picks = picked.Select(p => p.Trim('/')).Distinct(StringComparer.Ordinal).ToList();
        bool Under(string path) => picks.Any(p => RepoFileOps.Within(path.TrimEnd('/'), p));
        return changes.Where(c => Under(c.Path) || (c.From is { } from && Under(from))).ToList();
    }

    /// <summary>
    /// Rolls back the changes the pick covers (<see cref="Covered"/>, read from git now, not from a list on screen),
    /// keeping a backup under <paramref name="backupRoot"/> first. <paramref name="remove"/> takes a file out of the
    /// folder (a new file rolled back).
    /// </summary>
    public async Task<RollbackResult> RollbackAsync(string repo, IReadOnlyList<string> picked, string backupRoot, Action<string> remove, CancellationToken ct)
    {
        var changes = RepoFiles.Changes(await git.RunAsync(repo, ["status", "--porcelain=v1", "-z", "--untracked-files=all"], ct));
        var covered = Covered(changes, picked);
        var left = new List<(string Path, string Why)>();
        var going = new List<WorkChange>();
        foreach (var c in covered)
        {
            if (c.Status == "C") left.Add((c.Path, "in conflict"));
            else if (c.Path.EndsWith('/')) left.Add((c.Path.TrimEnd('/'), "a repo of its own"));
            else going.Add(c);
        }
        if (going.Count == 0) return new RollbackResult(null, [], [], left);

        // Every path the changes touch: the file, and a rename's old name (a copy's source stays: it's still in the index).
        var paths = going.Select(c => c.Path).ToList();
        var index = await IndexAsync(repo, [.. paths, .. going.Where(c => c.From is not null).Select(c => c.From!)], ct);
        foreach (var c in going)
            if (c.From is { } from && !index.ContainsKey(from) && !paths.Contains(from)) paths.Add(from);
        var head = await HeadAsync(repo, paths, ct);
        var submodules = paths.Where(p => index.GetValueOrDefault(p).Mode == Submodule || head.GetValueOrDefault(p).Mode == Submodule).ToHashSet(StringComparer.Ordinal);
        foreach (var c in going.Where(c => submodules.Contains(c.Path)).ToList())
        {
            going.Remove(c);
            left.Add((c.Path, "a submodule"));
        }
        paths.RemoveAll(submodules.Contains);
        if (going.Count == 0) return new RollbackResult(null, [], [], left);

        var backup = await KeepAsync(repo, going.Select(c => c.Path).ToList(), paths, index, head, backupRoot, ct);

        var back = paths.Where(head.ContainsKey).ToList();
        var gone = paths.Where(p => !head.ContainsKey(p)).ToList();
        if (back.Count > 0) await WithPathsAsync(repo, back, list => ["--literal-pathspecs", "restore", "--source=HEAD", "--staged", "--worktree", list, "--pathspec-file-nul"], ct);
        var staged = gone.Where(index.ContainsKey).ToList();
        if (staged.Count > 0) await WithPathsAsync(repo, staged, list => ["--literal-pathspecs", "rm", "--cached", "-f", "-q", "--ignore-unmatch", list, "--pathspec-file-nul"], ct);
        var removed = new List<string>();
        foreach (var p in gone)
        {
            var full = RepoFileOps.Full(repo, p);
            if (!File.Exists(full)) continue;
            remove(full);
            removed.Add(p);
            DropEmptyFolders(repo, RepoFileOps.Parent(p));
        }
        return new RollbackResult(backup, going, removed, left);
    }

    /// <summary>
    /// Puts back what a rollback changed, as the backup has it: each file's bytes (one that wasn't there is taken away
    /// again by <paramref name="remove"/>), and its index entry (staged or not, as it was).
    /// </summary>
    public async Task UndoAsync(RollbackBackup backup, Action<string> remove, CancellationToken ct)
    {
        if (!Directory.Exists(backup.Folder)) throw new IOException("The rollback's backup isn't there any more.");
        var repo = backup.Repo;
        foreach (var e in backup.Entries)
        {
            var full = RepoFileOps.Full(repo, e.Path);
            if (e.OnDisk)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.Copy(Kept(backup.Folder, "disk", e.Path), full, overwrite: true);
            }
            else if (File.Exists(full)) remove(full);
        }
        foreach (var e in backup.Entries)
        {
            if (e.Sha is null || e.Mode is null)
            {
                await git.RunAsync(repo, ["update-index", "--force-remove", "--", e.Path], ct);
                continue;
            }
            var sha = e.Sha;
            if (!await HasObjectAsync(repo, sha, ct))
            {
                // Pruned since (a gc): the kept staged content becomes that object again.
                if (!e.IndexKept) throw new IOException($"The staged version of {RepoFileOps.NameOf(e.Path)} isn't in the repo any more.");
                sha = (await git.RunAsync(repo, ["hash-object", "-w", "--path=" + e.Path, Kept(backup.Folder, "index", e.Path)], ct)).Trim();
            }
            await git.RunAsync(repo, ["update-index", "--add", "--cacheinfo", $"{e.Mode},{sha},{e.Path}"], ct);
        }
    }

    /// <summary>The backup a rollback wrote, read again (null when it isn't there or can't be read).</summary>
    public static RollbackBackup? Read(string folder)
    {
        try { return JsonSerializer.Deserialize<RollbackBackup>(File.ReadAllText(Path.Combine(folder, "rollback.json")), Json); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Deletes the backups older than <paramref name="age"/> under <paramref name="backupRoot"/> (each rollback's folder).</summary>
    public static void Prune(string backupRoot, TimeSpan age, DateTimeOffset now)
    {
        if (!Directory.Exists(backupRoot)) return;
        foreach (var dir in Directory.EnumerateDirectories(backupRoot))
        {
            try { if (now - Directory.GetCreationTimeUtc(dir) > age) Directory.Delete(dir, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // held: next time
        }
    }

    // ---- Keeping, before anything changes -----------------------------------------------------------------------------

    private async Task<RollbackBackup> KeepAsync(string repo, IReadOnlyList<string> files, IReadOnlyList<string> paths,
        IReadOnlyDictionary<string, (string Mode, string Sha)> index, IReadOnlyDictionary<string, (string Mode, string Sha)> head, string backupRoot, CancellationToken ct)
    {
        var at = DateTimeOffset.Now;
        var folder = Path.Combine(backupRoot, at.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(folder);
        var entries = new List<RollbackEntry>();
        var staged = new List<string>();
        foreach (var p in paths)
        {
            var full = RepoFileOps.Full(repo, p);
            var onDisk = File.Exists(full);
            if (onDisk)
            {
                var copy = Kept(folder, "disk", p);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(full, copy);
            }
            string? mode = null, sha = null;
            if (index.TryGetValue(p, out var i)) (mode, sha) = i;
            // Staged content that isn't the last commit's: kept too, in case git prunes the object before an undo.
            var keepIndex = sha is not null && (!head.TryGetValue(p, out var h) || h.Sha != sha);
            if (keepIndex) staged.Add(p);
            entries.Add(new RollbackEntry(p, onDisk, mode, sha, keepIndex));
        }
        var prefix = Path.Combine(folder, "index").Replace('\\', '/') + "/";
        foreach (var chunk in Chunks(staged)) await git.RunAsync(repo, ["checkout-index", "-f", "--prefix=" + prefix, "--", .. chunk], ct);
        var backup = new RollbackBackup(repo, folder, at, files, entries);
        await File.WriteAllTextAsync(Path.Combine(folder, "rollback.json"), JsonSerializer.Serialize(backup, Json), ct);
        return backup;
    }

    private static string Kept(string folder, string part, string rel) => Path.Combine(folder, part, rel.Replace('/', Path.DirectorySeparatorChar));

    // ---- Reading git ---------------------------------------------------------------------------------------------------

    /// <summary>The paths' index entries (stage 0), by path.</summary>
    private async Task<Dictionary<string, (string Mode, string Sha)>> IndexAsync(string repo, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var found = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var wanted = paths.ToHashSet(StringComparer.Ordinal);
        foreach (var chunk in Chunks(paths.Distinct().ToList()))
            foreach (var line in (await git.RunAsync(repo, ["--literal-pathspecs", "ls-files", "-s", "-z", "--", .. chunk], ct)).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                // "100644 <sha> 0\tpath"
                var tab = line.IndexOf('\t');
                if (tab < 0) continue;
                var meta = line[..tab].Split(' ');
                var path = line[(tab + 1)..];
                if (meta.Length == 3 && meta[2] == "0" && wanted.Contains(path)) found[path] = (meta[0], meta[1]);
            }
        return found;
    }

    /// <summary>The paths as the last commit has them (none at all before the first commit), by path.</summary>
    private async Task<Dictionary<string, (string Mode, string Sha)>> HeadAsync(string repo, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var found = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var wanted = paths.ToHashSet(StringComparer.Ordinal);
        try
        {
            foreach (var chunk in Chunks(paths.Distinct().ToList()))
                foreach (var line in (await git.RunAsync(repo, ["--literal-pathspecs", "ls-tree", "-z", "--full-tree", "HEAD", "--", .. chunk], ct)).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    // "100644 blob <sha>\tpath"
                    var tab = line.IndexOf('\t');
                    if (tab < 0) continue;
                    var meta = line[..tab].Split(' ');
                    var path = line[(tab + 1)..];
                    if (meta.Length == 3 && wanted.Contains(path)) found[path] = (meta[0], meta[2]);
                }
        }
        catch (GitException)
        {
            if (await HasObjectAsync(repo, "HEAD", ct)) throw;
            // No commit yet: nothing to go back to.
        }
        return found;
    }

    private async Task<bool> HasObjectAsync(string repo, string rev, CancellationToken ct)
    {
        try { await git.RunAsync(repo, ["cat-file", "-e", rev], ct); return true; }
        catch (GitException) { return false; }
    }

    /// <summary>Runs a command with the paths in a file (a long list is past what a command line holds).</summary>
    private async Task WithPathsAsync(string repo, IReadOnlyList<string> paths, Func<string, IReadOnlyList<string>> args, CancellationToken ct)
    {
        var list = Path.Combine(Path.GetTempPath(), "crew-rollback-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await File.WriteAllTextAsync(list, string.Join('\0', paths), ct);
            await git.RunAsync(repo, args("--pathspec-from-file=" + list), ct);
        }
        finally { try { File.Delete(list); } catch (IOException) { } }
    }

    /// <summary>Paths in groups that fit on a command line.</summary>
    private static IEnumerable<List<string>> Chunks(IReadOnlyList<string> paths)
    {
        var chunk = new List<string>();
        var length = 0;
        foreach (var p in paths)
        {
            if (chunk.Count > 0 && length + p.Length > 20000) { yield return chunk; chunk = []; length = 0; }
            chunk.Add(p);
            length += p.Length + 3;
        }
        if (chunk.Count > 0) yield return chunk;
    }

    /// <summary>The folders a removed file leaves empty go too (up to the repo's top); one with anything else in it stays.</summary>
    private static void DropEmptyFolders(string repo, string rel)
    {
        for (var at = rel; at.Length > 0; at = RepoFileOps.Parent(at))
        {
            var full = RepoFileOps.Full(repo, at);
            try
            {
                if (!Directory.Exists(full) || Directory.EnumerateFileSystemEntries(full).Any()) return;
                Directory.Delete(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        }
    }
}
