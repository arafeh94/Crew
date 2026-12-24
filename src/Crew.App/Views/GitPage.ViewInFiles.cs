using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

internal sealed partial class GitPage
{
    /// <summary>
    /// A file from a commit or a pull request, opened in Files: the folder as it is, on the branch checked out. When
    /// <paramref name="branch"/> isn't the one checked out it opens on that one, and a toast says so: nothing is checked
    /// out for it.
    /// </summary>
    public async Task ViewInFilesAsync(string repo, string rel, string? branch, int line = 0)
    {
        if (repo != _repo) await OpenRepoLoggedAsync(repo);
        if (repo != _repo) return;
        if (!File.Exists(FullOf(rel)))
        {
            Toast(_root, $"{RepoFileOps.NameOf(rel)} isn't in {Name(repo)} on {_current}", error: true);
            return;
        }
        ShowCode(rel, line);
        Log.Write($"git: view {rel}{(line > 0 ? ":" + line : "")} in Files ({branch ?? _current}, on {_current})");
        if (branch is { Length: > 0 } b && b != _current) Toast(_root, $"Opened on {_current}: {b} isn't checked out");
    }

    /// <summary>
    /// A branch in Files, to look through (a pull request's, clicked in its header): its repo opened, origin fetched, the
    /// branch checked out (made here first when it's only on origin) and, when origin only has newer commits, pulled.
    /// Uncommitted changes in the way ask as any switch does; a branch with commits of its own is never merged here.
    /// </summary>
    public async Task OpenBranchFilesAsync(string repo, string branch)
    {
        try
        {
            if (_prShown is not null) ClosePrView(); // clicked in the pull request shown here: Files takes its place
            if (_leftPanel.Visibility != Visibility.Visible) FoldBranches(false);
            if (!FilesShown)
            {
                _tabs.Select(FilesTab);
                ShowLeft();
            }
            if (repo != _repo) await OpenRepoLoggedAsync(repo);
            if (repo != _repo) return; // another repo was picked meanwhile
            if (_busy)
            {
                Toast(_root, $"Git is still working in {Name(repo)}: try again in a moment", error: true);
                return;
            }
            ShowSwitching(branch);
            var offline = false;
            try { await Task.Run(() => _host.Git.FetchIfOlderAsync(repo, TimeSpan.Zero, "", CancellationToken.None)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                offline = true;
                Log.Write($"git: fetch {Name(repo)} failed: {First(ex.Message)}");
            }
            if (repo != _repo) return;
            await RefreshAsync();
            if (repo != _repo) return;
            if (branch != _current)
            {
                if (_branches.Any(b => b.Name == branch)) await SwitchAsync(branch);
                else if ((_remotes.FirstOrDefault(r => r.Name == "origin/" + branch) ?? _remotes.FirstOrDefault(r => r.Branch == branch)) is { } remote)
                    await CheckOutAsync(remote.Name);
                else
                {
                    Toast(_root, offline ? $"Couldn't reach origin to get {branch}" : $"{branch} isn't on this PC or on origin", error: true);
                    return;
                }
            }
            if (repo != _repo || branch != _current) return; // cancelled, or git refused (its toast said why)
            if (offline)
            {
                Toast(_root, $"Couldn't reach origin: {branch} may be behind", error: true);
                return;
            }
            if (_branches.FirstOrDefault(b => b.Name == branch) is not { Behind: > 0, UpstreamGone: false } mine) return;
            if (mine.Ahead == 0) await PullAsync();
            else Toast(_root, $"Not pulled: {branch} has {mine.Ahead} commit{(mine.Ahead == 1 ? "" : "s")} of its own, and origin has {mine.Behind} more");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git open branch " + branch, ex);
            Toast(_root, $"Couldn't open {branch}: {First(ex.Message)}", error: true);
        }
        finally { if (_switching) ShowSwitching(null); }
    }

    /// <summary>
    /// A changed file's right-click menu (a commit's files here, a pull request's in the Diff tab): View in Files, Copy
    /// path. One menu for both lists.
    /// </summary>
    internal static void ShowChangedFileMenu(FrameworkElement at, Windows.Foundation.Point where, string rel, Action viewInFiles)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("View in Files", "\uE8A5", viewInFiles));
        menu.Items.Add(MenuItem("Copy path", "\uE8C8", () =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(rel);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        }));
        menu.ShowAt(at, new FlyoutShowOptions { Position = where });
    }
}
