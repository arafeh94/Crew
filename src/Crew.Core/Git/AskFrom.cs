namespace Crew.Core.Git;

/// <summary>
/// Asking from where you are (spec 4): what's on screen goes to Ask Claude's thread as a chip, with that exact context
/// (a selection in the editor or a diff, a commit from blame or the log). The text goes in <see cref="GitState.Context"/>
/// for the answer and with the request for a change.
/// </summary>
public static class AskFrom
{
    /// <summary>The most selected text sent.</summary>
    public const int MostSelection = 8000;

    /// <summary>The editor's actions that go to the thread: Ask leaves the box to finish, Fix and Test send at once.</summary>
    public const string Ask = "ask", Fix = "fix", Test = "test";

    /// <summary>What's attached: the chip's words and the text Claude is given.</summary>
    public sealed record Attached(string Label, string Text);

    /// <summary>Lines of a file, selected: "x.cs:12–18" on the chip, the code in a fence.</summary>
    public static Attached Selection(string path, int from, int to, string text, string? language)
    {
        if (to < from) (from, to) = (to, from);
        var name = path.Replace('\\', '/').Split('/')[^1];
        var lines = from == to ? $"line {from}" : $"lines {from}–{to}";
        var code = text.Length > MostSelection ? text[..MostSelection] + "\n… (cut: the selection is longer)" : text;
        var fence = code.Contains("```") ? "````" : "```";
        return new Attached(from == to ? $"{name}:{from}" : $"{name}:{from}–{to}",
            $"Selected in {path}, {lines}{(language is { Length: > 0 } and not "plaintext" ? $" ({language})" : "")}. \"This\" means it:\n{fence}\n{code.TrimEnd()}\n{fence}");
    }

    /// <summary>The request Fix this and Write a test send for a selection.</summary>
    public static string Request(string action) => action switch
    {
        Fix => "Fix this: find what's wrong in the selected code and correct it.",
        Test => "Write a test for this: cover the selected code where the project keeps its tests, in its test framework, and run it.",
        _ => "",
    };

    /// <summary>Why this change?: the commit, its whole message and its issue (a key in the message); from blame, the line.</summary>
    public static Attached Commit(LogCommit c, string message, string? path = null, int line = 0)
    {
        var issue = Crew.Core.Git.PullRequests.IssueKeyIn(c.Subject + "\n" + message);
        var where = path is { Length: > 0 } ? $" It last changed {path}{(line > 0 ? $" line {line}" : "")}." : "";
        var body = message.Trim();
        return new Attached(c.Short,
            $"Commit {c.Hash} by {c.Author}, {c.At:yyyy-MM-dd}.{where}{(issue is not null ? $" Its Jira issue: {issue}." : "")}\nIts message:\n{(body.Length > 0 ? body : c.Subject)}");
    }

    /// <summary>Why this change?'s question.</summary>
    public static string WhyQuestion(LogCommit c, string? path = null, int line = 0) =>
        path is { Length: > 0 } ? $"Why was {path.Replace('\\', '/').Split('/')[^1]}{(line > 0 ? $" line {line}" : "")} changed in {c.Short}?"
        : $"Why this change ({c.Short})?";

    /// <summary>The request with what's attached after it (what a change is told was asked).</summary>
    public static string With(string question, Attached? attached) => attached is null ? question : question + "\n\n" + attached.Text;
}
