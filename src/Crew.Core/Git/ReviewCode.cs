using System.Formats.Tar;

namespace Crew.Core.Git;

/// <summary>
/// The code a review reads besides the diff: the whole project at the reviewed commit, written into a folder of Crew's
/// own with <c>git archive</c> (read-only: the repo, its branches and its working tree are left as they are). Claude
/// works in that folder, so before a comment that depends on other code (a check in the service, a caller, a model) it
/// opens that code and looks, at the same version the diff shows.
/// </summary>
public static class ReviewCode
{
    /// <summary>
    /// Writes <paramref name="range"/>'s files at its branch into <paramref name="folder"/>: the folder, or null when it
    /// couldn't (the review then goes on without it).
    /// </summary>
    public static async Task<string?> SnapshotAsync(IGitRunner git, DiffRange range, string folder, CancellationToken ct, Action<string>? log = null)
    {
        var tar = folder + ".tar";
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(folder);
            await git.RunAsync(range.RepoPath, ["archive", "--format=tar", "-o", tar, range.Ref], ct);
            await using (var stream = File.OpenRead(tar)) Extract(stream, folder);
            return folder;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.Invoke($"review: no code to read for {range.Repo}: {ex.Message}");
            return null;
        }
        finally
        {
            try { File.Delete(tar); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Unpacks a tar's plain files into <paramref name="folder"/>. Links and anything that would land outside the folder
    /// are left out.
    /// </summary>
    public static int Extract(Stream tar, string folder)
    {
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var written = 0;
        using var reader = new TarReader(tar);
        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            var path = Path.GetFullPath(Path.Combine(root, entry.Name.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var to = File.Create(path);
            entry.DataStream?.CopyTo(to);
            written++;
        }
        return written;
    }

    /// <summary>Removes a review's code folders (when the review ends).</summary>
    public static void Remove(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
