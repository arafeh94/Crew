namespace Crew.Core.Widgets;

/// <param name="Path">Relative to the picked folder, with "/".</param>
/// <param name="Folder">The first folder under the picked one ("" for files directly in it): the music widget's groups.</param>
public record WidgetFile(string Path, string Folder, string Name, long Size);

/// <summary>The files under a folder a widget picked (crew.listFiles).</summary>
public static class WidgetFiles
{
    public static IReadOnlyList<WidgetFile> List(string root, IReadOnlyCollection<string>? extensions)
    {
        if (!Directory.Exists(root)) return [];
        var wanted = extensions is { Count: > 0 } ? new HashSet<string>(extensions.Select(e => e.TrimStart('.')), StringComparer.OrdinalIgnoreCase) : null;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        return Directory.EnumerateFiles(root, "*", options)
            .Where(f => wanted is null || wanted.Contains(System.IO.Path.GetExtension(f).TrimStart('.')))
            .Select(f =>
            {
                var relative = System.IO.Path.GetRelativePath(root, f).Replace('\\', '/');
                var slash = relative.IndexOf('/');
                return new WidgetFile(relative, slash < 0 ? "" : relative[..slash], System.IO.Path.GetFileName(f), new FileInfo(f).Length);
            })
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
