namespace Crew.Core.Widgets;

/// <summary>
/// Serving a file from a folder a widget picked, when Crew answers the request itself: WebView2 applies a folder
/// mapping added while a page is open only from that page's next load, so for folders picked meanwhile the
/// widget view serves them (see WidgetView). Byte ranges are supported so audio and video can stream and seek.
/// </summary>
public static class FolderServe
{
    /// <summary>The most bytes one ranged reply carries; the player asks again for the rest.</summary>
    public const long Chunk = 4 * 1024 * 1024;

    /// <summary>The file a URL path points at inside <paramref name="root"/>, or null if it leaves the folder or doesn't exist.</summary>
    public static string? Resolve(string root, string urlPath)
    {
        var rel = Uri.UnescapeDataString(urlPath.TrimStart('/')).Replace('/', Path.DirectorySeparatorChar);
        if (rel.Length == 0) return null;
        var full = Path.GetFullPath(Path.Combine(root, rel));
        var top = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(top, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
    }

    /// <summary>
    /// The bytes to send for a Range header ("bytes=start-end", "bytes=start-" or "bytes=-suffix"), at most
    /// <see cref="Chunk"/> long. Null when there is no usable range (send the whole file); empty when it can't be met (416).
    /// </summary>
    public static (long Start, long End)? Range(string? header, long length, out bool unsatisfiable)
    {
        unsatisfiable = false;
        if (string.IsNullOrWhiteSpace(header) || !header.Trim().StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
        var spec = header.Trim()[6..].Split(',')[0].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0) return null;
        long start, end;
        var a = spec[..dash].Trim();
        var b = spec[(dash + 1)..].Trim();
        if (a.Length == 0)
        {
            if (!long.TryParse(b, out var suffix) || suffix <= 0) return null;
            start = Math.Max(0, length - suffix);
            end = length - 1;
        }
        else
        {
            if (!long.TryParse(a, out start)) return null;
            end = b.Length == 0 ? length - 1 : long.TryParse(b, out var e) ? Math.Min(e, length - 1) : -1;
            if (end < 0 && b.Length > 0) return null;
        }
        if (start >= length || start > end) { unsatisfiable = true; return null; }
        return (start, Math.Min(end, start + Chunk - 1));
    }

    public static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg",
        ".m4a" or ".mp4a" => "audio/mp4",
        ".aac" => "audio/aac",
        ".flac" => "audio/flac",
        ".wav" => "audio/wav",
        ".ogg" or ".oga" or ".opus" => "audio/ogg",
        ".weba" => "audio/webm",
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".txt" or ".md" => "text/plain; charset=utf-8",
        ".json" => "application/json",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream",
    };
}
