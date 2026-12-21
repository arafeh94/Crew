using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Handlers;

/// <summary>
/// What a file viewer may write (crew-handler.js's saveBytes, writeSidecar and saveAs): its own file's new bytes
/// (FigCraft's comments, kept in the .figcraft), a file beside it named after it (a .fig's comments in
/// "plan.fig.comments.json") and an export saved where the user picks. The checks Crew makes first, and the write
/// itself: all or nothing, so FigCraft or git never reads half a file.
/// </summary>
public static partial class ViewerWrites
{
    /// <summary>The most a viewer writes in one go (a design file with its pictures).</summary>
    public const long MaxBytes = 512L * 1024 * 1024;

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
