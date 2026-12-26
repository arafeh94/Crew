using System.Text.Json;

namespace Crew.Core.Git;

/// <summary>
/// Where the Git tab was left, kept between runs (a small JSON file in LocalState): the repo, the left tab (Branches,
/// PRs, Files), Hide ignored, and for each repo the folders open in Files and its open files (the one in front, each
/// at its line). Opening the tab again shows all of it, as an IDE reopens a project.
/// </summary>
public sealed class GitPlace
{
    /// <summary>Files kept per repo at most (the first ones in the strip).</summary>
    public const int MaxTabs = 40;

    public string? Repo { get; set; }
    /// <summary>The linked project shown (its id), when <see cref="Repo"/> was open as part of one.</summary>
    public string? Link { get; set; }
    /// <summary>The left tab: 0 Branches, 1 PRs, 2 Files.</summary>
    public int Left { get; set; }
    public bool HideIgnored { get; set; }
    public Dictionary<string, RepoPlace> Repos { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The repo's place (made when it has none yet).</summary>
    public RepoPlace For(string repo) => Repos.TryGetValue(repo, out var p) ? p : Repos[repo] = new RepoPlace();

    /// <summary>The repo's place, or null when nothing was kept for it.</summary>
    public RepoPlace? Find(string repo) => Repos.GetValueOrDefault(repo);

    /// <summary>The place in a file's text; a missing or broken file is a fresh start.</summary>
    public static GitPlace Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new GitPlace();
        try
        {
            var p = JsonSerializer.Deserialize<GitPlace>(json, Options) ?? new GitPlace();
            p.Repos = new Dictionary<string, RepoPlace>(p.Repos ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var r in p.Repos.Values)
            {
                r.Open ??= [];
                r.Hidden ??= [];
                r.Tabs = (r.Tabs ?? []).Where(t => !string.IsNullOrEmpty(t?.Path)).ToList();
            }
            return p;
        }
        catch (JsonException) { return new GitPlace(); }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);
}

/// <summary>A repo's part of <see cref="GitPlace"/>.</summary>
public sealed class RepoPlace
{
    /// <summary>The folders open in Files, from the repo's top ("app/auth").</summary>
    public List<string> Open { get; set; } = [];
    /// <summary>The files open in tabs, in the strip's order.</summary>
    public List<TabPlace> Tabs { get; set; } = [];
    /// <summary>The file in front.</summary>
    public string? Active { get; set; }
    /// <summary>Files and folders hidden from Files by hand (right-click → Hide), from the repo's top.</summary>
    public List<string> Hidden { get; set; } = [];
}

/// <summary>An open file and where its cursor was (0: not known).</summary>
public sealed record TabPlace(string Path, int Line = 0, int Col = 0);
