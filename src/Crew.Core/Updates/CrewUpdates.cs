using System.Text.Json;
using Crew.Core.Git;

namespace Crew.Core.Updates;

/// <summary>
/// Where the installed Crew was built from: the clone's folder and its commit. build\package.ps1 -Install writes it to
/// source.json in Crew's LocalState; without it Crew can't look for updates.
/// </summary>
public sealed record UpdateSource(string Repo, string Commit)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Reads source.json; null when it is missing or broken.</summary>
    public static UpdateSource? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var s = JsonSerializer.Deserialize<UpdateSource>(File.ReadAllText(path), Json);
            return s is { Repo.Length: > 0, Commit.Length: > 0 } ? s : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>What a check found.</summary>
/// <param name="Behind">Commits on origin/main that the installed build doesn't have.</param>
/// <param name="Latest">origin/main's commit: the notification is shown once per commit.</param>
/// <param name="Subject">That commit's first line.</param>
/// <param name="Blocker">Why Update can't run in this clone (another branch, local changes), or null.</param>
/// <param name="Version">For a release install: the latest release's version (Behind is then 1 when it is newer).</param>
public sealed record UpdateStatus(int Behind, string Latest, string Subject, string? Blocker, string? Version = null)
{
    /// <summary>There is something new and Update can install it.</summary>
    public bool Ready => Behind > 0 && Blocker is null;
}

/// <summary>
/// Compares the installed build with origin/main. Only runs `git fetch` (remote branches change, never the working
/// copy); pulling is build\update.ps1's job, started by the person's click.
/// </summary>
public sealed class UpdateChecker(IGitRunner git)
{
    public const string Branch = "main";
    private const string Remote = "origin/" + Branch;

    public async Task<UpdateStatus> CheckAsync(UpdateSource source, CancellationToken ct)
    {
        var repo = source.Repo;
        if (!Directory.Exists(repo)) throw new InvalidOperationException($"Crew's folder {repo} is gone.");
        await git.RunAsync(repo, ["fetch", "--quiet", "origin", Branch], ct);
        var latest = (await git.RunAsync(repo, ["rev-parse", Remote], ct)).Trim();
        var behind = Count(await git.RunAsync(repo, ["rev-list", "--count", source.Commit + ".." + Remote], ct));
        var subject = (await git.RunAsync(repo, ["log", "-1", "--format=%s", Remote], ct)).Trim();
        var head = (await git.RunAsync(repo, ["rev-parse", "--abbrev-ref", "HEAD"], ct)).Trim();
        var dirty = (await git.RunAsync(repo, ["status", "--porcelain", "--untracked-files=no"], ct)).Trim().Length > 0;
        var unpushed = head == Branch ? Count(await git.RunAsync(repo, ["rev-list", "--count", Remote + "..HEAD"], ct)) : 0;
        return new UpdateStatus(behind, latest, subject, Blocker(head, dirty, unpushed));
    }

    /// <summary>build\update.ps1 only fast-forwards a clean main; anything else is someone's work and stays as it is.</summary>
    public static string? Blocker(string head, bool dirty, int unpushed) =>
        head != Branch ? $"Crew's folder is on {head}, not {Branch}."
        : dirty ? "Crew's folder has local changes."
        : unpushed > 0 ? $"Crew's folder has {unpushed} commit{(unpushed == 1 ? "" : "s")} on {Branch} that aren't on GitHub."
        : null;

    private static int Count(string output) =>
        int.TryParse(output.Trim(), out var n) ? n : throw new InvalidOperationException("git gave no count: " + output.Trim());
}
