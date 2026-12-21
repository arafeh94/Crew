namespace Crew.Core.Tests;

/// <summary>
/// The repository's folder (the one holding Crew.sln, or .git), found by walking up from the tests' bin folder: its
/// depth changes with the build (-p:Platform=x64 adds a level), so a fixed number of ".." finds the wrong folder.
/// </summary>
internal static class RepoRoot
{
    public static readonly string Folder = Find();

    /// <summary>A path under src/ (src/Crew.App/WidgetGallery …).</summary>
    public static string Src(params string[] parts) => Path.Combine([Folder, "src", .. parts]);

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git"); // a folder, or a file in a worktree
            if (File.Exists(Path.Combine(dir.FullName, "Crew.sln")) || Directory.Exists(git) || File.Exists(git)) return dir.FullName;
        }
        throw new DirectoryNotFoundException("No Crew.sln above " + AppContext.BaseDirectory);
    }
}
