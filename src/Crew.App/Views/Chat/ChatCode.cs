using System.Collections.Concurrent;
using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Teams;

namespace Crew.App.Views;

/// <summary>
/// The repos a chat's "@repo.branch.file:line" names (Settings' projects that are git repos, by folder name), their
/// branches and files, read in the background once and kept a minute (<see cref="Read"/> says when one arrives), and
/// opening a shared place in the Git tab's Files.
/// </summary>
internal static class ChatCode
{
    private static readonly ProcessGitRunner Git = new();
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(1);
    private static readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<string>? List)> Lists = new();
    private static (DateTimeOffset At, IReadOnlyDictionary<string, string> Paths) _repos;

    /// <summary>A branch or file list came in: an open popup shows it.</summary>
    public static event Action? Read;

    /// <summary>Repo name → folder.</summary>
    public static IReadOnlyDictionary<string, string> Repos()
    {
        if (_repos.Paths is { } kept && DateTimeOffset.Now - _repos.At < Keep) return kept;
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in AppHost.Instance.Settings.GitRepos())
            paths.TryAdd(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), path);
        _repos = (DateTimeOffset.Now, paths);
        return paths;
    }

    public static IReadOnlyList<string> RepoNames() => [.. Repos().Keys];

    /// <summary>The repo's local branches, the most recently changed first; null while they're read.</summary>
    public static IReadOnlyList<string>? Branches(string repo) =>
        Repos().TryGetValue(repo, out var path)
            ? Kept("b|" + path, async () => (await Git.RunAsync(path, ["for-each-ref", "refs/heads", "--sort=-committerdate", "--format=%(refname:short)"], CancellationToken.None))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            : null;

    /// <summary>Every file on the branch (paths with /); null while they're read.</summary>
    public static IReadOnlyList<string>? Files(string repo, string branch) =>
        Repos().TryGetValue(repo, out var path)
            ? Kept($"f|{path}|{branch}", async () => (await Git.RunAsync(path, ["ls-tree", "-r", "--name-only", branch], CancellationToken.None))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            : null;

    private static IReadOnlyList<string>? Kept(string key, Func<Task<string[]>> read)
    {
        var now = DateTimeOffset.Now;
        if (Lists.TryGetValue(key, out var kept) && now - kept.At < Keep) return kept.List;
        // Kept (or empty) while it's read again: the popup doesn't blink.
        Lists[key] = (now, kept.List);
        _ = Task.Run(async () =>
        {
            IReadOnlyList<string> list;
            try { list = await read(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write("chat: @ code: " + ex.Message.Split('\n')[0]);
                list = [];
            }
            Lists[key] = (DateTimeOffset.Now, list);
            Read?.Invoke();
        });
        return kept.List;
    }

    /// <summary>Opens the place in the Git tab's Files, at its line; a repo this PC doesn't have says so.</summary>
    public static void Open(Microsoft.UI.Xaml.FrameworkElement at, ChatCodeRef code)
    {
        if (!Repos().TryGetValue(code.Repo, out var path))
        {
            WindowHelpers.Toast(at, $"{code.Repo} isn't a project on this PC", error: true);
            return;
        }
        App.ViewInFiles(path, code.Path, code.Branch, code.Line);
    }
}
