using System.Globalization;
using Crew.Core.Git;

namespace Crew.Core.Widgets;

public sealed record WidgetBranch(string Name, string Sha, DateTimeOffset At, string Author, string Subject);

/// <param name="Applied">The branch it was compared with has the same change under another commit (a cherry-pick).</param>
public sealed record WidgetCommit(string Sha, IReadOnlyList<string> Parents, DateTimeOffset At, string Author, string Subject, string Body, bool Applied);

/// <summary>
/// crew.git: what a widget may ask git, all of it reading, and only in the project folders set up in Crew. Branches are
/// the remote's, as last fetched. A branch is always passed as refs/remotes/…, so its name can't become a git option.
/// </summary>
public sealed class WidgetGit(IGitRunner git)
{
    public const int Most = 1000;
    private const char Field = '\u001f', Record = '\u001e';

    /// <summary>The configured folder the widget named, spelt as in the settings; throws for any other.</summary>
    public static string Repo(IEnumerable<string> configured, string asked) =>
        configured.FirstOrDefault(r => asked.Length > 0 && string.Equals(Trim(r), Trim(asked), StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException("crew.git reads only the project folders set up in Crew (crew.context().repos)");

    private static string Trim(string path) => path.Replace('/', '\\').TrimEnd('\\');

    /// <summary>A plain branch name: nothing git reads as a range, an ancestor or a pattern.</summary>
    public static bool IsBranch(string name) =>
        name.Length is > 0 and <= 200 && !name.Contains("..") && !name.Contains("@{") && name[0] is not ('-' or '/')
        && !name.Any(c => char.IsControl(c) || " ~^:?*[\\".Contains(c));

    public async Task<IReadOnlyList<WidgetBranch>> BranchesAsync(string repo, CancellationToken ct)
    {
        if (await new GitBranches(git).RemoteAsync(repo, ct) is not { } remote) return [];
        var text = await git.RunAsync(repo, ["for-each-ref", $"refs/remotes/{remote}", "--sort=-committerdate",
            "--format=%(refname)%1f%(objectname)%1f%(committerdate:iso-strict)%1f%(authorname)%1f%(contents:subject)"], ct);
        var prefix = $"refs/remotes/{remote}/";
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r').Split(Field))
            .Where(f => f.Length == 5 && f[0].StartsWith(prefix, StringComparison.Ordinal) && f[0] != prefix + "HEAD")
            .Select(f => new WidgetBranch(f[0][prefix.Length..], f[1], Date(f[2]), f[3], f[4])).ToList();
    }

    /// <summary>
    /// The newest commits on <paramref name="on"/>, or only those <paramref name="missingFrom"/> doesn't have. A commit
    /// that branch has under another id (a cherry-pick) comes marked <see cref="WidgetCommit.Applied"/>.
    /// </summary>
    public async Task<IReadOnlyList<WidgetCommit>> LogAsync(string repo, string on, string? missingFrom, int limit, CancellationToken ct)
    {
        foreach (var b in new[] { on, missingFrom })
            if (b is not null && !IsBranch(b)) throw new ArgumentException($"\"{b}\" isn't a branch name");
        var remote = await new GitBranches(git).RemoteAsync(repo, ct) ?? throw new ArgumentException("this project has no remote");
        List<string> args = ["log", $"--max-count={Math.Clamp(limit, 1, Most)}", "--format=%m%x1f%H%x1f%P%x1f%cI%x1f%an%x1f%s%x1f%b%x1e"];
        if (missingFrom is null) args.Add($"refs/remotes/{remote}/{on}");
        else args.AddRange(["--right-only", "--cherry-mark", $"refs/remotes/{remote}/{missingFrom}...refs/remotes/{remote}/{on}"]);
        args.Add("--");
        return Parse(await git.RunAsync(repo, args, ct));
    }

    public static IReadOnlyList<WidgetCommit> Parse(string text) =>
        text.Split(Record).Select(r => r.TrimStart('\r', '\n').Split(Field)).Where(f => f.Length == 7)
            .Select(f => new WidgetCommit(f[1], f[2].Split(' ', StringSplitOptions.RemoveEmptyEntries), Date(f[3]), f[4], f[5],
                f[6].Trim() is var body && body.Length > 8000 ? body[..8000] : body, f[0] == "=")).ToList();

    private static DateTimeOffset Date(string s) => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : default;
}
