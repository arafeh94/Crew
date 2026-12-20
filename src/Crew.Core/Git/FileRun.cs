using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>A file to run: the title of its terminal and the command (cmd syntax), run in the repo's folder.</summary>
public sealed record FileRun(string Title, string Command);

/// <summary>
/// Run on a file in the Git tab's Files (its menu, Ctrl+Shift+F10 in the editor): the command its type runs with, as
/// PyCharm does. Python runs with the project's virtual environment (.venv, venv or env): its python, its Scripts first
/// on PATH (so a script that starts "python" itself gets the same one), and on PYTHONPATH the repo and the folders
/// PyCharm marks as source roots (so `import app` works from a file in a subfolder, as when PyCharm runs it); a test
/// file runs through pytest. Then node, tsx, PowerShell, cmd, bash, go run.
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
    public static FileRun? For(string repo, string rel, Func<string, bool> exists, Func<string, string?> onPath, IReadOnlyList<string>? sourceRoots = null)
    {
        var name = rel[(rel.LastIndexOf('/') + 1)..];
        var file = Quote(rel.Replace('/', '\\'));
        var title = "Run " + name;
        switch (Path.GetExtension(name).ToLowerInvariant())
        {
            case ".py":
                var venv = new[] { ".venv", "venv", "env" }.Select(v => Path.Combine(repo, v))
                    .FirstOrDefault(v => exists(Path.Combine(v, "Scripts", "python.exe")));
                var python = venv is null ? "python" : Quote(Path.Combine(venv, "Scripts", "python.exe"));
                var setup = (venv is null ? "" : $"set \"VIRTUAL_ENV={venv}\" && set \"PATH={Path.Combine(venv, "Scripts")};%PATH%\" && ")
                    + $"set \"PYTHONPATH={string.Join(";", [repo, .. sourceRoots ?? []])}\" && set \"PYTHONIOENCODING=utf-8\" && ";
                return IsTest(name)
                    ? new FileRun("Test " + name, setup + $"{python} -m pytest {file}")
                    : new FileRun(title, setup + $"{python} {file}");
            case ".js" or ".mjs" or ".cjs":
                return new FileRun(title, $"node {file}");
            case ".ts" or ".mts" or ".cts":
                return new FileRun(title, $"npx --yes tsx {file}");
            case ".ps1":
                return new FileRun(title, $"powershell -NoLogo -NoProfile -ExecutionPolicy Bypass -File {file}");
            case ".bat" or ".cmd":
                return new FileRun(title, $"call {file}");
            case ".sh":
                return onPath("bash") is { } bash ? new FileRun(title, $"{Quote(bash)} {Quote(rel)}") : null;
            case ".go":
                return new FileRun(title, $"go run {file}");
            default:
                return null;
        }
    }

    /// <summary>A pytest file: test_*.py or *_test.py (conftest.py isn't one).</summary>
    public static bool IsTest(string name) =>
        name.StartsWith("test_", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_test.py", StringComparison.OrdinalIgnoreCase);

    private static string Quote(string s) => s.Contains(' ') || s.Contains('&') || s.Contains('(') ? $"\"{s}\"" : s;
}
