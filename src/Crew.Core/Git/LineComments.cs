namespace Crew.Core.Git;

/// <summary>
/// A comment written on lines of a commit's diff in the Git tab: it isn't posted anywhere, it waits in Ask Claude's
/// thread until sent as a follow-up. <see cref="Old"/>: on the left side (the lines before the commit).
/// </summary>
public sealed record LineComment(string Commit, string Short, string Path, bool Old, int Start, int End, string Code, string Text)
{
    /// <summary>"FileRouter.cs:43" or "FileRouter.cs:12–19": the file's name and its lines, for a row in the queue.</summary>
    public string Where => $"{System.IO.Path.GetFileName(Path)}:{(Start == End ? Start.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{Start}\u2013{End}")}";
}

public static class LineComments
{
    /// <summary>The most lines of code quoted under one comment.</summary>
    public const int MostLines = 30;

    /// <summary>
    /// What's sent to Claude for comments on lines: each one with its file, lines and the code it's on, so Claude changes
    /// (or answers about) exactly that code. One comment reads as a request; several as a numbered list.
    /// </summary>
    public static string Prompt(IReadOnlyList<LineComment> comments)
    {
        if (comments.Count == 0) return "";
        var commits = comments.Select(c => c.Short).Distinct().ToList();
        var head = comments.Count == 1 ? "A comment on the code" : $"{comments.Count} comments on the code";
        var on = commits.Count == 1 ? $" (commit {commits[0]})" : "";
        var parts = comments.Select((c, i) =>
        {
            var lines = c.Start == c.End ? $"line {c.Start}" : $"lines {c.Start}\u2013{c.End}";
            var side = c.Old ? " (as it was before the commit)" : "";
            var where = commits.Count == 1 ? "" : $" in {c.Short}";
            var number = comments.Count == 1 ? "" : $"{i + 1}. ";
            return $"{number}{c.Path} {lines}{side}{where}:\n```\n{Quote(c.Code)}\n```\n{c.Text.Trim()}";
        });
        return $"{head}{on}:\n\n{string.Join("\n\n", parts)}";
    }

    /// <summary>Lines <paramref name="start"/>..<paramref name="end"/> of a text, at most <see cref="MostLines"/> of them.</summary>
    public static string Lines(string text, int start, int end)
    {
        var all = text.ReplaceLineEndings("\n").Split('\n');
        var from = Math.Clamp(start, 1, Math.Max(1, all.Length)) - 1;
        var count = Math.Clamp(end - start + 1, 0, MostLines);
        return string.Join("\n", all.Skip(from).Take(count));
    }

    // A fence in the code would end ours early.
    private static string Quote(string code) => code.Replace("```", "`\u200B``", StringComparison.Ordinal);
}
