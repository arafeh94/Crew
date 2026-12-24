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
/// <param name="Version">For a release install: the latest release's version (Behind is then 1 when it is newer).</param>
public sealed record UpdateStatus(int Behind, string Latest, string Subject, string? Version = null)
{
    /// <summary>Relay's newer release ("v0.3.0"), which Update installs too; null when Relay is up to date or isn't here.</summary>
    public string? Relay { get; init; }

    /// <summary>There is something new to install.</summary>
    public bool Ready => Behind > 0 || Relay is not null;
}

/// <summary>
/// Compares the installed build with origin/main. Only runs `git fetch` (remote branches change, never the working
/// copy). Taking main is build\update.ps1's job, started by the person's click: it does so whatever the clone holds
/// (another branch, local changes), and keeps that work (build\take-main.ps1).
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
        return new UpdateStatus(behind, latest, subject);
    }

    private static int Count(string output) =>
        int.TryParse(output.Trim(), out var n) ? n : throw new InvalidOperationException("git gave no count: " + output.Trim());
}
