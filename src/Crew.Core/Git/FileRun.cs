using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// A file to run: the title of its terminal and the command (cmd syntax), run in the repo's folder (or
/// <see cref="Folder"/>), with <see cref="Env"/> added to its environment (a run configuration's .env files and variables).
/// </summary>
public sealed record FileRun(string Title, string Command)
{
    /// <summary>The folder it runs in (null: the repo's).</summary>
    public string? Folder { get; init; }
    /// <summary>Variables for the process's environment (null: none).</summary>
    public IReadOnlyDictionary<string, string>? Env { get; init; }
}

/// <summary>
/// Run on a file in the Git tab's Files (its menu, Ctrl+Shift+F10 in the editor): the command its type runs with, as
/// PyCharm does. Python runs with the project's virtual environment (.venv, venv or env): its python, its Scripts first
/// on PATH (so a script that starts "python" itself gets the same one), and on PYTHONPATH the repo and the folders
/// PyCharm marks as source roots (so `import app` works from a file in a subfolder, as when PyCharm runs it); a test
/// file runs through pytest. Then node, tsx, PowerShell, cmd, bash, go run. A file's run configurations
/// (<see cref="Runs.RunConfig"/>) change any of it; this is what Run does for a file that has none.
/// </summary>
public static partial class FileRuns
{
    [GeneratedRegex(@"<sourceFolder\s+url=""file://\$MODULE_DIR\$/?(?<dir>[^""]*)""")]
    private static partial Regex SourceFolder();

    [GeneratedRegex(@"<option\s+value=""\$PROJECT_DIR\$/?(?<dir>[^""]*)""")]
    private static partial Regex DetectedFolder();

    /// <summary>
    /// The folders PyCharm puts on PYTHONPATH when it runs a file, as full paths: the source roots marked in the
    /// project's .idea/*.iml files (<paramref name="imls"/>, their text), then the ones it found by itself
    /// (<paramref name="detected"/>: .idea/pySourceRootDetection.xml, say "app" for `from auth.services import …` with
    /// the code in app/auth). The repo itself is left out.
    /// </summary>
    public static IReadOnlyList<string> SourceRoots(string repo, IEnumerable<string> imls, string? detected = null) =>
        imls.SelectMany(t => SourceFolder().Matches(t))
            .Concat(detected is null ? [] : DetectedFolder().Matches(detected))
            .Select(m => m.Groups["dir"].Value.Trim('/'))
            .Where(d => d.Length > 0 && !d.Split('/').Contains(".."))
            .Select(d => Path.Combine(repo, d.Replace('/', Path.DirectorySeparatorChar)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// How <paramref name="rel"/> (repo-relative, "/") runs in <paramref name="repo"/>, or null when its type doesn't
    /// run. <paramref name="exists"/> says whether a file exists, <paramref name="onPath"/> finds a program on PATH.
    /// </summary>
    /// <param name="sourceRoots">More folders for PYTHONPATH after the repo (<see cref="SourceRoots"/>).</param>
    /// <param name="project">The repo's Project settings: its Python or node runner, working folder and source folders.</param>
    public static FileRun? For(string repo, string rel, Func<string, bool> exists, Func<string, string?> onPath, IReadOnlyList<string>? sourceRoots = null,
        Projects.ProjectSettings? project = null)
    {
        // What a file with no run configuration runs with: the one made from the project (Projects.ProjectRuns.Detect).
        if (Projects.ProjectRuns.Detect(repo, rel, exists, onPath, project) is not { } detected || Runs.RunConfigs.Missing(detected, null) is not null) return null;
        return Projects.ProjectRuns.Command(repo, detected, project, _ => null, sourceRoots ?? [], _ => null).Run;
    }

    /// <summary>A pytest file: test_*.py or *_test.py (conftest.py isn't one).</summary>
    public static bool IsTest(string name) =>
        name.StartsWith("test_", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_test.py", StringComparison.OrdinalIgnoreCase);

}
