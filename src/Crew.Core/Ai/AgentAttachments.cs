namespace Crew.Core.Ai;

/// <summary>
/// Files a user attached to a request for an agent: the app saves each one and lists its path under
/// <see cref="Heading"/> after the words. One format for every agent page (the widget builder, Self heal, Idea!).
/// </summary>
public static class AgentAttachments
{
    public const string Heading = "Attached files (open and read each one; images are screenshots from the user):";

    private static readonly string[] Images = [".png", ".jpg", ".jpeg", ".gif", ".webp"];

    /// <summary>The attached files' full paths, in order (none when the request has no list).</summary>
    public static IReadOnlyList<string> Paths(string request)
    {
        var at = request.IndexOf(Heading, StringComparison.Ordinal);
        if (at < 0) return [];
        return [.. request[(at + Heading.Length)..].Split('\n')
            .Select(l => l.Trim()).Where(l => l.StartsWith("- ")).Select(l => l[2..].Trim()).Where(l => l.Length > 0)];
    }

    /// <summary>The request's own words: what comes before its list of attached files.</summary>
    public static string Words(string request)
    {
        var at = request.IndexOf(Heading, StringComparison.Ordinal);
        return (at < 0 ? request : request[..at]).Trim();
    }

    public static bool IsImage(string path) => Images.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>
    /// The ones a model can be handed through Relay: images (shown to it) and small text files (put in its prompt).
    /// Anything else (a PDF, a zip) can't be, and would fail the whole ask, so it is left out.
    /// </summary>
    public static IReadOnlyList<string> ForModel(IEnumerable<string> paths) =>
        [.. paths.Where(File.Exists).Where(p => IsImage(p) || IsSmallText(p))];

    private static bool IsSmallText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length == 0 || info.Length > 200 * 1024) return false;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Contains((byte)0)) return false;
            _ = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
}
