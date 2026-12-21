using Crew.Core.Settings;

namespace Crew.Core.Git;

/// <summary>
/// Where an issue's work is, for Start plan to open the Git tab on: the branch Crew made for the issue (Create git
/// branch, Plan with Claude), else the newest unmerged branch naming it that the Git card found in a local repo. It picks
/// from what's known (<see cref="GitFacts"/>, the remembered <see cref="IssueBranch"/>): it reads no git itself.
/// </summary>
public static class IssueWork
{
    /// <param name="made">The branch Crew made for the issue (Settings' issue branches), or null.</param>
    /// <param name="facts">The Git card's read of the issue, or null while it's coming. Jira's (no local repo knows the
    /// issue) is left out: its branches may not be on this PC.</param>
    /// <param name="repos">The project folders that are git repos; the repo returned is one of them, as written there.</param>
    /// <returns>The repo's folder and the branch, or null when no local repo has a branch for the issue.</returns>
    public static (string Repo, string Branch)? Where(IssueBranch? made, GitFacts? facts, IReadOnlyList<string> repos)
    {
        static string Trim(string path) => path.Trim().TrimEnd('\\', '/');
        if (made is not null && repos.FirstOrDefault(r => string.Equals(Trim(r), Trim(made.Project), StringComparison.OrdinalIgnoreCase)) is { } mine)
            return (mine, made.Branch);
        if (facts is null || facts.FromJira) return null;
        // The Git card names a branch's repo by its folder: the first project folder of that name.
        foreach (var b in facts.Branches.Where(b => !b.Merged).OrderByDescending(b => b.LastCommit))
            if (repos.FirstOrDefault(r => string.Equals(Path.GetFileName(Trim(r)), b.Repo, StringComparison.OrdinalIgnoreCase)) is { } repo)
                return (repo, b.Name);
        return null;
    }
}
