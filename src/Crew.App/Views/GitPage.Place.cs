using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Dispatching;

namespace Crew.App.Views;

/// <summary>
/// Where the tab was left (<see cref="GitPlace"/>), kept between runs: the repo, the left tab, Hide ignored, each repo's
/// open folders and files. Opening the Git tab shows it again; a change is written a second later (a burst of cursor
/// moves is one write, and nothing is written when nothing changed).
/// </summary>
internal sealed partial class GitPage
{
    private static GitPlace? _place;
    private static GitPlace LeftAt => _place ??= GitPlace.Parse(ReadPlace());
    private static string PlacePath => System.IO.Path.Combine(Paths.LocalState, "git-place.json");
    private DispatcherQueueTimer? _placeTimer;
    private static string? _placeWritten;

    private static string? ReadPlace()
    {
        try { return File.Exists(PlacePath) ? _placeWritten = File.ReadAllText(PlacePath) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Something the place holds changed: written in a second.</summary>
    private void PlaceChanged()
    {
        if (_placeTimer is null)
        {
            _placeTimer = _root.DispatcherQueue.CreateTimer();
            _placeTimer.Interval = TimeSpan.FromSeconds(1);
            _placeTimer.IsRepeating = false;
            _placeTimer.Tick += (_, _) => WritePlace();
        }
        _placeTimer.Stop();
        _placeTimer.Start();
    }

    private void WritePlace()
    {
        var p = LeftAt;
        if (_repo.Length > 0) p.Repo = _repo;
        p.Link = _link?.Id;
        p.Left = _tabs.Selected;
        p.HideIgnored = _hideIgnored;
        if (_dirRepo.Length > 0)
        {
            p.For(_dirRepo).Open = [.. _openDirs.Order(StringComparer.Ordinal)];
            p.For(_dirRepo).Hidden = [.. _hidden.Order(StringComparer.Ordinal)];
        }
        foreach (var (repo, tabs) in _repoTabs.SelectMany(l => l.Value.Repos.Where(r => l.Key == r || !_repoTabs.ContainsKey(r)).Select(r => (r, l.Value))))
        {
            if (repo.Length == 0) continue;
            var r = p.For(repo);
            r.Tabs = tabs.Tabs.Where(t => t.IsFile && t.Repo == repo).Take(GitPlace.MaxTabs)
                .Select(t => t.Cursor.Line > 0 ? new TabPlace(t.Path, t.Cursor.Line, t.Cursor.Col) : new TabPlace(t.Path, t.Resume?.Line ?? 0, t.Resume?.Col ?? 0))
                .ToList();
            if (tabs.Active is null || tabs.Active.Repo == repo) r.Active = tabs.Active is { IsFile: true } a ? a.Path : null; // another repo's in front: this one's last stays
        }
        var json = p.ToJson();
        if (json == _placeWritten) return;
        try
        {
            Directory.CreateDirectory(Paths.LocalState);
            File.WriteAllText(PlacePath, json);
            _placeWritten = json;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("git place: " + e.Message); }
    }

    /// <summary>The repo's files as they were left open (the ones still there), the one in front picked; each opens at its line.</summary>
    private RepoTabs RestoreTabs(string repo)
    {
        var tabs = new RepoTabs();
        if (repo.Length == 0 || LeftAt.Find(repo) is not { } saved) return tabs;
        foreach (var s in saved.Tabs)
        {
            if (tabs.Tabs.Any(t => t.Path == s.Path) || !File.Exists(RepoFileOps.Full(repo, s.Path))) continue;
            var t = new FileTab { Repo = repo, Path = s.Path, Resume = s.Line > 0 ? (s.Line, Math.Max(1, s.Col)) : null };
            BuildTab(t);
            tabs.Tabs.Add(t);
        }
        tabs.Active = tabs.Tabs.FirstOrDefault(t => t.Path == saved.Active) ?? tabs.Tabs.FirstOrDefault();
        return tabs;
    }
}
