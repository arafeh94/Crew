using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Ask Claude over a linked project: one chat for all its repositories, which stays while the page goes from one to
/// another. The box's first chip narrows it to one of them, whose own threads show then. The project's threads are kept
/// with its first repository's (marked with <see cref="GitThread.Link"/>); Claude starts in that folder and reaches the others by path.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>The one repository picked for the chat in a linked project; null: all of them.</summary>
    private string? _chatOne;

    /// <summary>The chat on screen: its repository and project, so opening another repository of the project leaves it.</summary>
    private string? _chatShown;

    /// <summary>The linked project the chat is about, or null: one repository's chat.</summary>
    private LinkedProject? ChatLink => _link is { } l && l.Has(_repo) && (_chatOne is null || !l.Has(_chatOne)) ? l : null;

    /// <summary>The repository the chat's threads are kept with, and whose folder Claude starts in.</summary>
    private string ChatRepo => _link is { } l && l.Has(_repo) ? _chatOne is { } one && l.Has(one) ? one : l.Repos[0] : _repo;

    /// <summary>Whether what's picked on the page (a commit, an open file, a branch) is in what the chat is about.</summary>
    private bool ChatSeesPage => ChatLink is not null || ChatRepo == _repo;

    /// <summary>The branch the chat is about: the one picked on the page when that's its repository, else the one checked out there.</summary>
    private string ChatBranch => ChatRepo == _repo && ChatLink is null ? _selBranch ?? _current : BranchOf(ChatRepo);

    private string BranchOf(string repo) => repo == _repo ? _current : _parts.GetValueOrDefault(repo)?.Current ?? "";

    /// <summary>The chat's threads: the linked project's, or the repository's own (agents with the thread that started them).</summary>
    private IReadOnlyList<GitThread> ChatThreads()
    {
        var all = _host.GitThreads.All(ChatRepo);
        var link = ChatLink?.Id;
        // Those of a project that was unlinked show with the repository they are kept with.
        var links = link is null ? Links().Select(l => l.Id).ToHashSet() : [];
        var shown = all.Where(t => !t.IsAgent && (t.Link == link || link is null && !links.Contains(t.Link!))).Select(t => t.Id).ToHashSet();
        return all.Where(t => shown.Contains(t.ParentId ?? t.Id)).ToList();
    }

    /// <summary>The project's threads kept with a repository that was its first one before come to today's (<see cref="GitThreadStore.Gather"/>).</summary>
    private void GatherThreads(LinkedProject link)
    {
        var (home, repos) = (link.Repos[0], _host.Settings.GitRepos());
        foreach (var repo in repos.Where(r => !r.Equals(home, StringComparison.OrdinalIgnoreCase) && _host.GitThreads.All(r).Any(t => t.Link == link.Id && t.IsWorking)).ToList()) ThreadsReady(repo);
        var moved = _host.GitThreads.Gather(link.Id, repos, home);
        if (moved.Count == 0) return;
        Log.Write($"git ask: {moved.Count} thread(s) of {link.Name} moved to {Name(home)}");
        if (ChatRepo == home) foreach (var t in moved.Where(t => !t.IsAgent)) ThreadChanged(t);
    }

    /// <summary>The page on <paramref name="repo"/>, for a button of the chat that works on it; false when it can't go there.</summary>
    private async Task<bool> OnRepoAsync(string repo)
    {
        if (repo == _repo) return true;
        if (_link?.Has(repo) != true) return false;
        await OpenRepoLoggedAsync(repo);
        return repo == _repo;
    }

    /// <summary>What's picked on the page is asked about where the chat sees it: in a linked project it may be on another repository.</summary>
    private void ChatToPage()
    {
        if (!ChatSeesPage) ScopeChat(_repo);
    }

    /// <summary>In a linked project: the chat goes to one repository's own threads, for work that's only that one's (its pull request, its failed run).</summary>
    private void ScopeChat(string? repo)
    {
        if (_link is not { } link || repo is not null && !link.Has(repo) || _chatOne == repo) return;
        _chatOne = repo;
        ResetAssistant();
    }

    /// <summary>All repos, or one of them: the chip's menu.</summary>
    private void ChatScopeMenu(FrameworkElement at)
    {
        if (_link is not { } link) return;
        var menu = new MenuFlyout();
        void Add(string text, IconElement icon, string? repo)
        {
            var item = MenuItem(text, icon, () => ScopeChat(repo));
            if ((ChatLink is null ? ChatRepo : null) == repo) item.KeyboardAcceleratorTextOverride = "\u2713";
            menu.Items.Add(item);
        }
        Add("All repos", new FontIcon { Glyph = "\uE71B" }, null);
        foreach (var repo in link.Repos) Add(Name(repo), new FontIcon { Glyph = "\uE8B7" }, repo);
        menu.ShowAt(at);
    }

    /// <summary>A file as the chat names it: "shop_web/src/app.ts" in a linked project, repo-relative in one repository.</summary>
    private string ChatPath(string repo, string rel) => ChatLink is null ? rel : Name(repo) + "/" + rel;

    /// <summary>What Claude is told of the chat's repositories: the page's own state for one on screen, else as last read.</summary>
    private GitState ChatState()
    {
        if (ChatLink is { } link)
        {
            var parts = link.Repos.Select(r => new LinkedPart(Name(r), r, BranchOf(r),
                (r == _repo ? _changes.Count : _parts.GetValueOrDefault(r)?.Changes ?? 0) > 0)).ToList();
            return new GitState(link.Name, BranchOf(ChatRepo), parts[0].Dirty, [], [], SelectedCommit: AskCommit,
                CommitFiles: AskCommit is null ? null : _commitFiles, Linked: new LinkedChat(link.Name, parts), On: Name(_repo));
        }
        if (ChatRepo == _repo) return State();
        var part = _parts.GetValueOrDefault(ChatRepo);
        return new GitState(Name(ChatRepo), part?.Current ?? "", part?.Changes > 0, part?.Branches ?? [], part?.Stashes ?? []);
    }

    /// <summary>The file a place names in the chat's repositories: with its repository first ("shop_web/src/app.ts"), a full path, or one only one of them has.</summary>
    private (string Repo, string Rel)? ChatFile(CodeRef at, string home, string? link)
    {
        var repos = link is null ? [home] : Links().FirstOrDefault(l => l.Id == link)?.Repos ?? [home];
        var path = at.Path.Replace('\\', '/');
        foreach (var repo in repos)
            if (path.StartsWith(Name(repo) + "/", StringComparison.OrdinalIgnoreCase)
                && (at with { Path = path[(Name(repo).Length + 1)..] }).In(repo, null, File.Exists) is { } named) return (repo, named);
        foreach (var repo in repos.OrderByDescending(r => r == _repo))
            if (at.In(repo, NearFile(repo), File.Exists) is { } rel) return (repo, rel);
        return null;
    }

    // ---- What an answer changed -----------------------------------------------------------------------------------

    /// <summary>The turn under an answer that changed files in a linked project: Plan is "folder|path|path…", one a repository.</summary>
    private const string TouchedRole = "touched";

    private static ChatTurn TouchedTurn(IReadOnlyList<(string Repo, IReadOnlyList<string> Files)> touched) =>
        new(TouchedRole, $"Changed {string.Join(", ", touched.Select(t => $"{Files(t.Files.Count)} in {Name(t.Repo)}"))}", DateTimeOffset.Now,
            Plan: touched.Select(t => string.Join('|', t.Files.Prepend(t.Repo))).ToList());

    /// <summary>Each repository it changed, with its files and Diff; then Commit (every repository's, together) and Run all.</summary>
    private FrameworkElement TouchedCard(ChatTurn turn)
    {
        var p = P;
        var body = new StackPanel();
        foreach (var line in turn.Plan ?? [])
        {
            var bits = line.Split('|');
            var (repo, files) = (bits[0], bits[1..]);
            var diff = CrewButton("", "Diff");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(diff, "Diff of " + Name(repo));
            diff.Click += (_, _) => _ = InPartAsync(repo, () => { foreach (var f in files.Take(GitAgent.MaxOpen).Reverse()) _ = ShowChangesAsync(f); });
            diff.VerticalAlignment = VerticalAlignment.Center;
            var chip = BranchDropdown.Chip(MarkOf(repo));
            var words = new StackPanel
            {
                Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = Name(repo), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock
                    {
                        Text = $"{Files(files.Length)} · {string.Join(", ", files.Select(RepoFileOps.NameOf))}", FontSize = 12, Foreground = Theme.B(p.Text3),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                },
            };
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 10, 12, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(words, 1);
            Grid.SetColumn(diff, 2);
            row.Children.Add(chip);
            row.Children.Add(words);
            row.Children.Add(diff);
            body.Children.Add(row);
        }
        var commit = CrewButton("\uE73E", "Commit", primary: true);
        commit.Click += (_, _) =>
        {
            if (_link is not null) _ = OpenLinkedCommitAsync();
        };
        var run = CrewButton("\uE768", "Run all");
        run.Click += (_, _) => _ = RunAllAsync(everything: false);
        body.Children.Add(new Border
        {
            BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { commit, run } },
        });
        return new Border { Background = Theme.B(p.Card), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = body };
    }

    /// <summary>The working tree's changed files now, of each repository the question is about (null: git couldn't say for one).</summary>
    private async Task<Dictionary<string, WorkSnapshot>?> SnapshotsAsync(IReadOnlyList<string> repos)
    {
        var shots = await Task.WhenAll(repos.Select(Snapshot));
        if (shots.Any(s => s is null)) return null;
        return repos.Zip(shots).ToDictionary(x => x.First, x => x.Second!, StringComparer.OrdinalIgnoreCase);
    }

    private static List<(string Repo, IReadOnlyList<string> Files)> TouchedIn(Dictionary<string, WorkSnapshot> before, Dictionary<string, WorkSnapshot> after) =>
        before.Select(b => (Repo: b.Key, Files: WorkSnapshot.Changed(b.Value, after[b.Key]))).Where(t => t.Files.Count > 0).ToList();
}
