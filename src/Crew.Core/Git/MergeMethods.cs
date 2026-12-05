using System.Text.RegularExpressions;
using Crew.Core.Settings;

namespace Crew.Core.Git;

/// <summary>
/// What the merge button offers for a pull request: GitHub's methods the repo allows, then the project's commands
/// ticked "Merge" in Settings → Repositories → Commands. A command runs with the pull request filled into its placeholders:
/// {pr}, {title}, {head}, {base}, {url}, {repo} (owner/name) and {issue} (the Jira key, or empty), in any case. Other
/// "{…}" are asked like any project command's (<see cref="CommandInputs"/>).
/// </summary>
public static partial class MergeMethods
{
    /// <summary>One choice on the merge button. Command is null for GitHub's methods.</summary>
    public record Option(string Id, string Label, ProjectCommand? Command);

    private static readonly string[] PrKeys = ["pr", "title", "head", "base", "url", "repo", "issue"];

    [GeneratedRegex(@"\{([^{}\r\n]+)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^https?://github\.com/([^/]+/[^/]+)/pull/", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubPull();

    /// <summary>The id the button remembers for a command (Settings' MergeMethod).</summary>
    public static string Id(ProjectCommand c) => "cmd:" + c.Project + "|" + c.Title;

    /// <summary>The commands ticked as merge methods for the project in <paramref name="repo"/> (its own, and the
    /// "Current project" ones), in Settings order.</summary>
    public static IReadOnlyList<ProjectCommand> For(CrewSettings s, string repo) =>
        s.ProjectCommands.Where(c => c.Merge && !string.IsNullOrWhiteSpace(c.Command) && (c.ForCurrentProject || SameFolder(c.Project, repo))).ToList();

    public static IReadOnlyList<Option> Options(IReadOnlySet<string> allowed, IReadOnlyList<ProjectCommand> commands) =>
    [
        .. PullRequests.Methods.Where(m => allowed.Contains(m.Id)).Select(m => new Option(m.Id, m.Label, null)),
        .. commands.Select(c => new Option(Id(c), string.IsNullOrWhiteSpace(c.Title) ? c.Command : c.Title, c)),
    ];

    /// <summary>The remembered choice when it's offered, else the first one offered.</summary>
    public static string Chosen(string remembered, IReadOnlyList<Option> options) =>
        options.Any(o => o.Id == remembered) ? remembered : options.FirstOrDefault()?.Id ?? "merge";

    /// <summary>What to ask before the command runs: its inputs, without the ones the pull request fills.</summary>
    public static IReadOnlyList<CommandInputs.Input> Inputs(string command) =>
        CommandInputs.Parse(command).Where(i => !IsPrKey(i.Token)).ToList();

    /// <summary>The command with the pull request and the typed inputs put in, in one pass (values aren't read again).</summary>
    public static string Fill(string command, PullRequest pr, IReadOnlyDictionary<string, string> typed) =>
        Placeholder().Replace(command, m =>
        {
            var key = m.Groups[1].Value.Trim().ToLowerInvariant();
            if (IsPrKey(m.Value)) return PrValue(key, pr);
            return typed.TryGetValue(m.Value, out var v) ? v : m.Value;
        });

    private static bool IsPrKey(string token) => PrKeys.Contains(token.Trim('{', '}').Trim().ToLowerInvariant());

    private static string PrValue(string key, PullRequest pr) => key switch
    {
        "pr" => pr.Number.ToString(),
        "title" => pr.Title,
        "head" => pr.Head,
        "base" => pr.Base,
        "url" => pr.Url,
        "repo" => GitHubPull().Match(pr.Url) is { Success: true } m ? m.Groups[1].Value : "",
        _ => PullRequests.IssueKeyOf(pr) ?? "",
    };

    private static bool SameFolder(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
