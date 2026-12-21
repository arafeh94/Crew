using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Handlers;

/// <summary>
/// What a file viewer may write (crew-handler.js's saveBytes, writeSidecar and saveAs): its own file's new bytes
/// (FigCraft's comments, kept in the .figcraft), a file beside it named after it (a .fig's comments in
/// "plan.fig.comments.json") and an export saved where the user picks. The checks Crew makes first, and the write
/// itself: all or nothing, so FigCraft or git never reads half a file. A viewer writes only what its meta.json's
/// "writes" declares (<see cref="Allows"/>); an export (saveAs) goes through the user's own picker, so any viewer may.
/// </summary>
public static partial class ViewerWrites
{
    /// <summary>meta.json "writes": the viewer may replace its own open file (FigCraft's comments live in the file).</summary>
    public const string Self = "self";

    /// <summary>meta.json "writes": the viewer may write only the file beside its own, named after it (a .fig's comments).</summary>
    public const string Sidecar = "sidecar";

    /// <summary>What a meta.json's "writes" declares: <see cref="Self"/>, <see cref="Sidecar"/>, or null (absent or anything else: neither).</summary>
    public static string? KindOf(string? declared) => declared is Self or Sidecar ? declared : null;

    /// <summary>Whether the viewer may write anything at all (crew:file's "write", the page's CrewHandler.canWrite).</summary>
    public static bool CanWrite(FileHandler? viewer) => viewer is { IsViewer: true } && KindOf(viewer.Writes) is not null;

    /// <summary>
    /// Whether the viewer may make a write of this kind (<see cref="Self"/> for saveBytes, <see cref="Sidecar"/> for
    /// writeSidecar): only the kind its meta.json declares, so a sidecar viewer can't replace the file and the other way round.
    /// </summary>
    public static bool Allows(FileHandler? viewer, string kind) =>
        viewer is { IsViewer: true } && KindOf(kind) is { } k && KindOf(viewer.Writes) == k;

    /// <summary>What the page is told when a write isn't allowed.</summary>
    public static string Refused(string kind) =>
        kind == Sidecar ? "This viewer can't write files beside the one it shows." : "This viewer can't change the file it shows.";

    /// <summary>The crew.log line for a refused write: which viewer, what it tried and on which file; never the content.</summary>
    public static string RefusedLine(string? slug, string kind, string path)
    {
        var who = Line(slug is { Length: > 0 } ? slug : "?");
        var what = kind == Sidecar ? "write beside" : "replace";
        var why = KindOf(kind) is null ? "no such write" : "its meta.json doesn't declare \"writes\": \"" + kind + "\"";
        return $"viewer: {who} may not {what} {Line(path)}, refused: {why}";
    }

    /// <summary>
    /// The most a viewer writes in one go (a design file with its pictures): what the page can still send as base64 in
    /// one message (its strings stop near 512 M characters); viewerbridge.js's MAX_BYTES is the same.
    /// </summary>
    public const long MaxBytes = 256L * 1024 * 1024;

    /// <summary>A reply's code: the file changed since the page read it (another app saved it); the page writes again on the new one.</summary>
    public const string Changed = "changed";

    /// <summary>A reply's code: more than <see cref="MaxBytes"/>.</summary>
    public const string TooBig = "tooBig";

    /// <summary>What the page hears when the file changed since it read it.</summary>
    public const string ChangedText = "Saved elsewhere meanwhile.";

    /// <summary>
    /// The fingerprint of a file's bytes a viewer sends with its new bytes (crew-handler.js's saveBytes): SHA-256, lower
    /// case hex. Crew writes only when the file still has it, so a save made meanwhile (FigCraft's) isn't lost.
    /// </summary>
    public static string Fingerprint(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// Replaces a viewer's own file with <paramref name="bytes"/> when it's still the file the page changed (its
    /// <paramref name="fingerprint"/>, <see cref="Fingerprint"/>): otherwise <see cref="Changed"/>, and nothing written.
    /// Never throws: a failure is the result's error (and a log line without the content).
    /// </summary>
    public static ViewerWriteResult ReplaceOwn(string full, byte[] bytes, string? fingerprint)
    {
        try
        {
            if (Refuse(bytes.LongLength) is { } why) return new(false, why, TooBig);
            if (!File.Exists(full)) return new(false, $"{Path.GetFileName(full)} isn't in the folder any more.");
            if (fingerprint is not { Length: 64 } || fingerprint.Any(c => !char.IsAsciiHexDigitLower(c)))
                return new(false, "Crew can't tell which copy of the file this changes.");
            if (Fingerprint(File.ReadAllBytes(full)) != fingerprint) return new(false, ChangedText, Changed);
            WriteAtomic(full, bytes);
            return new(true);
        }
        catch (Exception ex) { return Failed(ex); }
    }

    /// <summary>Writes the file beside <paramref name="full"/> named with <paramref name="suffix"/>. Never throws (<see cref="Failed"/>).</summary>
    public static ViewerWriteResult WriteBeside(string full, string? suffix, string text)
    {
        try
        {
            if (text.Length > MaxSidecarChars) return new(false, "That's too big to save here.", TooBig);
            if (SidecarOf(full, suffix) is not { } side) return new(false, "Not a file name.");
            WriteAtomic(side, text);
            return new(true);
        }
        catch (Exception ex) { return Failed(ex); }
    }

    /// <summary>
    /// A write that failed: what the page hears (the system's reason for a file that can't be written, else only that it
    /// failed) and a crew.log line naming the exception's type, never its message or the content.
    /// </summary>
    public static ViewerWriteResult Failed(Exception ex)
    {
        var why = ex is IOException or UnauthorizedAccessException ? "Couldn't save: " + First(ex.Message) : "Couldn't save.";
        return new(false, why, Log: $"viewer: a write failed ({ex.GetType().Name})");
    }

    /// <summary>The first line of a system message (the reason, without its details).</summary>
    private static string First(string message) => Line(message.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? message);

    /// <summary>The most text a file beside the viewer's own takes (a .fig's comments).</summary>
    public const int MaxSidecarChars = 16 * 1024 * 1024;

    /// <summary>
    /// A suffix for a file beside the viewer's own: dots and plain words only (".comments.json"), at most 40
    /// characters. No folder, no "..", nothing Windows refuses: the file stays beside the one it's named after.
    /// </summary>
    public static bool IsSidecarSuffix(string? suffix) => suffix is { Length: >= 2 and <= 40 } && SuffixRegex().IsMatch(suffix);

    /// <summary>The file beside <paramref name="full"/> named after it ("plan.fig" + ".comments.json"); null for a suffix that isn't one.</summary>
    public static string? SidecarOf(string full, string? suffix) => IsSidecarSuffix(suffix) ? full + suffix : null;

    /// <summary>Why a viewer's write is refused (too big), or null when it can go.</summary>
    public static string? Refuse(long bytes) => bytes > MaxBytes ? "That's too big to save here." : null;

    /// <summary>
    /// A name for an export: what's after the last folder, without what Windows refuses in a name or at its end;
    /// "export" when nothing is left.
    /// </summary>
    public static string SafeName(string? name)
    {
        var s = (name ?? "").Replace('\\', '/');
        s = s[(s.LastIndexOf('/') + 1)..];
        s = BadRegex().Replace(s, "-").Trim().TrimEnd('.', ' ');
        if (s.Length > 120) s = s[..120].TrimEnd('.', ' ');
        return s.Length == 0 || s.Trim('-', '.').Length == 0 ? "export" : s;
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to <paramref name="full"/> whole: into a file beside it first, then moved over it,
    /// so a reader sees the old file or the new one, never half of one. The file beside it goes if anything fails.
    /// </summary>
    public static void WriteAtomic(string full, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) throw new DirectoryNotFoundException("Its folder isn't there.");
        var temp = Path.Combine(dir, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".crew-tmp");
        try
        {
            using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                f.Write(bytes);
                f.Flush(flushToDisk: true);
            }
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Writes text as UTF-8 without a BOM, whole (<see cref="WriteAtomic(string, byte[])"/>).</summary>
    public static void WriteAtomic(string full, string text) => WriteAtomic(full, new UTF8Encoding(false).GetBytes(text));

    /// <summary>A viewer's timing line for crew.log: one line, at most 300 characters.</summary>
    public static string Line(string? text)
    {
        var s = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        return s.Length > 300 ? s[..300] : s;
    }

    [GeneratedRegex(@"^(\.[a-z0-9][a-z0-9_-]*)+$")]
    private static partial Regex SuffixRegex();

    [GeneratedRegex(@"[<>:""|?*\x00-\x1f/]+")]
    private static partial Regex BadRegex();
}

/// <summary>
/// A viewer's write, done or not: the page's error, a code it acts on (<see cref="ViewerWrites.Changed"/>: write again on
/// the new file; <see cref="ViewerWrites.TooBig"/>) and a line for crew.log (an unexpected failure's type).
/// </summary>
public sealed record ViewerWriteResult(bool Ok, string? Error = null, string? Code = null, string? Log = null);
