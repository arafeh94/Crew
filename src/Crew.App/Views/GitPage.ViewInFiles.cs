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
