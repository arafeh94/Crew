using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Runs;

/// <summary>A place in a file a run's output names (a stack trace's frame, a compiler's error).</summary>
public sealed record StackRef(string Path, int Line);

/// <summary>
/// A run that failed (a run configuration or the tests exited non-zero), read for Ask Claude's Fix: the end of its
/// output, the files of the repository its stack traces name, the tests that failed by name, and the request.
/// </summary>
public static partial class RunFailure
{
    /// <summary>The most output sent: its end, where the error is.</summary>
    public const int MostTail = 6000;

    /// <summary>The most files named in the request.</summary>
    public const int MostRefs = 12;

    // .NET: "at Ns.Type.Method() in C:\src\File.cs:line 42".
    [GeneratedRegex(@" in (?<path>.+?):line (?<line>\d+)")]
    private static partial Regex DotNet();

    // Python: File "app/x.py", line 12, in run.
    [GeneratedRegex(@"File ""(?<path>[^""]+)"", line (?<line>\d+)")]
    private static partial Regex Python();

    // node and most compilers / linters / pytest: "(C:\src\x.js:12:5)", "src/x.ts:12:5", "tests/test_x.py:12: AssertionError",
    // "src\File.cs(42,13): error" (MSBuild).
    [GeneratedRegex(@"(?<path>(?:[A-Za-z]:[\\/]|file:///|\.{0,2}[\\/])?[\w.\-@+ \\/]*?[\w\-@+]+\.[A-Za-z0-9]{1,6})(?::(?<line>\d+)(?::\d+)?|\((?<line>\d+)(?:,\d+)?\))")]
    private static partial Regex PathLine();

    /// <summary>
    /// The files of the repository the output names, with their line, in the order named (each file once, at its first
    /// line). Paths outside <paramref name="repo"/>, and the ones of packages (node_modules, site-packages, a framework's
    /// own frames), are left out; <paramref name="exists"/> says whether a repo-relative path is a file.
    /// </summary>
    public static IReadOnlyList<StackRef> Refs(string output, string repo, Func<string, bool> exists)
    {
        var found = new List<StackRef>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = repo.Replace('\\', '/').TrimEnd('/') + "/";
        foreach (var line in output.Replace("\r\n", "\n").Split('\n'))
        {
            foreach (var m in DotNet().Matches(line).Concat(Python().Matches(line)).Concat(PathLine().Matches(line)))
            {
                if (!int.TryParse(m.Groups["line"].Value, out var at) || at <= 0) continue;
                var rel = Relative(m.Groups["path"].Value.Trim(), root);
                if (rel is null || Package(rel) || !seen.Add(rel) || !exists(rel)) continue;
                found.Add(new StackRef(rel, at));
                if (found.Count == MostRefs) return found;
            }
        }
        return found;
    }

    /// <summary>A path as the repo names it ("src/x.py"), or null when it's somewhere else.</summary>
    private static string? Relative(string path, string root)
    {
        var p = path.Replace('\\', '/');
        if (p.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) p = Uri.UnescapeDataString(p[8..]);
        if (p.Length > 1 && p[1] == ':' || p.StartsWith('/'))
            return p.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? p[root.Length..] : null;
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p.StartsWith("../", StringComparison.Ordinal) || p.Length == 0 ? null : p;
    }

    private static bool Package(string rel) =>
        rel.Split('/').Any(part => part is "node_modules" or "site-packages" or "dist-packages" or ".venv" or "venv" or "bin" or "obj" or "internal");

    // dotnet test: "  Failed Crew.Tests.X.Does_it [12 ms]"; pytest: "FAILED tests/test_x.py::test_y - AssertionError";
    // node --test (TAP): "not ok 3 - adds"; node --test (spec): "✖ adds (1.2ms)"; jest / vitest: "● Suite › adds", "× adds".
    [GeneratedRegex(@"^\s*(?:Failed (?<name>\S+) \[|FAILED (?<name>\S+?)(?: - |$)|not ok \d+ - (?<name>.+?)\s*$|[✖×] (?<name>.+?)(?: \([\d.]+m?s\))?\s*$|● (?<name>.+? › .+?)\s*$)")]
    private static partial Regex FailedTest();

    /// <summary>The tests the output reports failed, by name, each once, in order (none: it isn't a test run, or names none).</summary>
    public static IReadOnlyList<string> FailedTests(string output)
    {
        var names = new List<string>();
        foreach (var line in output.Replace("\r\n", "\n").Split('\n'))
        {
            if (FailedTest().Match(line) is not { Success: true } m) continue;
            var name = m.Groups["name"].Value.Trim();
            // node's spec reporter ends with a summary ("✖ failing tests:") that names them again.
            if (name.Length == 0 || name.EndsWith(':') || names.Contains(name)) continue;
            names.Add(name);
        }
        return names;
    }

    /// <summary>Why a run failed, in one line: the last line of its output that names an error, else its last line.</summary>
    public static string Reason(string output)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("[exited with code", StringComparison.Ordinal)).ToList();
        string[] words = ["error", "exception", "in use", "failed", "not found", "not recognized"];
        return lines.LastOrDefault(l => words.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))) ?? lines.LastOrDefault() ?? "";
    }

    /// <summary>The end of the output, cut at a line, at most <paramref name="max"/> characters.</summary>
    public static string Tail(string output, int max = MostTail)
    {
        var text = output.Replace("\r\n", "\n").TrimEnd();
        if (text.Length <= max) return text;
        var cut = text[^max..];
        var nl = cut.IndexOf('\n');
        return nl >= 0 && nl < cut.Length - 1 ? cut[(nl + 1)..] : cut;
    }

    /// <summary>
    /// The request Fix sends: what ran, how it ended, the files its traces name and the end of its output. With
    /// <paramref name="test"/>, only that failed test.
    /// </summary>
    public static string Request(string title, string command, int? exitCode, string tail, IReadOnlyList<StackRef> refs,
        IReadOnlyList<string> tests, string? test = null)
    {
        var b = new StringBuilder();
        b.AppendLine(test is not null ? $"The test {test} fails. Fix it." : tests.Count > 0 ? $"{tests.Count} test{(tests.Count == 1 ? "" : "s")} fail{(tests.Count == 1 ? "s" : "")}. Fix them." : $"{title} failed. Fix it.");
        b.AppendLine("Fix the code, not the test, unless the test itself is wrong; say which. Run it again to check.");
        b.AppendLine();
        b.AppendLine($"Ran: {title}{(command.Length > 0 && command != title ? $" ({command})" : "")}, exit code {exitCode?.ToString() ?? "unknown"}.");
        if (test is null && tests.Count > 0) b.AppendLine("Failed: " + string.Join(", ", tests.Take(20)) + (tests.Count > 20 ? $", and {tests.Count - 20} more" : ""));
        if (refs.Count > 0) b.AppendLine("Files its output names: " + string.Join(", ", refs.Select(r => $"{r.Path}:{r.Line}")));
        b.AppendLine("The end of its output:");
        b.AppendLine("```");
        b.AppendLine(tail);
        b.Append("```");
        return b.ToString();
    }
}
