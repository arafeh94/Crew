using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The uncommitted changes, as PyCharm's commit window shows them: the Commit panel's Diff opens a view over the
/// middle with the changed files as folders (the shared <see cref="FileTreeView{T}"/>) beside the picked one's diff
/// against the last commit (<see cref="MonacoDiffView"/>, built the first time). It follows the changes while open (a
/// file edited, committed or new) and closes with its ✕, Esc, or when something else takes the middle.
/// </summary>
internal sealed partial class GitPage
{
    private readonly Grid _workView = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _workCount = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _workNote = new() { FontSize = 13, Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Grid _workDiffHost = new();
    private FileTreeView<WorkChange> _workTree = null!;
    private MonacoDiffView? _workDiff;
    private WorkChange? _workPicked;
    private (string Old, string New)? _workShown;
    private int _workRead;

    private bool WorkViewOpen => _workView.Visibility == Visibility.Visible;

    /// <summary>The view's place over the middle (built once, hidden until the Commit panel's Diff).</summary>
    private void WorkViewIn(Grid middle)
    {
        var p = P;
        _workView.Background = Theme.B(p.Page);
        _workCount.Foreground = Theme.B(p.Text3);
        _workNote.Foreground = Theme.B(p.Text3);
        var title = new TextBlock { Text = "Changes", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center };
        var close = IconButton(new FontIcon { Glyph = "\uE711", FontSize = 11 }, "Close (Esc)");
        close.Width = close.Height = 28;
        close.CornerRadius = new CornerRadius(6);
        close.Click += (_, _) => CloseWorkView();
        var head = new Grid { ColumnSpacing = 10, Padding = new Thickness(20, 12, 12, 8) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_workCount, 1);
        Grid.SetColumn(close, 2);
        head.Children.Add(title);
        head.Children.Add(_workCount);
        head.Children.Add(close);

        _workTree = new FileTreeView<WorkChange>(c => new FileLook(c.Path, c.Untracked ? "A" : c.Status, 0, 0), c => _ = ShowWorkFileAsync(c));
        var filesScroll = new ScrollViewer { Content = new StackPanel { Padding = new Thickness(12, 0, 8, 8), Children = { _workTree.Root } }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalAnchorRatio = double.NaN };
        _workDiffHost.Children.Add(_workNote);
        var diffHost = new Grid { Margin = new Thickness(0, 0, 12, 12), CornerRadius = new CornerRadius(8), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), Children = { _workDiffHost } };
        var body = new Grid();
        var filesCol = new ColumnDefinition { Width = ResizeGrip.ColumnWidth(FilesWidth, 230, 130, 520) };
        body.ColumnDefinitions.Add(filesCol);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(diffHost, 1);
        body.Children.Add(filesScroll);
        body.Children.Add(diffHost);
        ResizeGrip.LeftColumn(body, () => filesCol, FilesWidth, 130, 520, 240, "Resize files"); // the same width as a commit's files

        _workView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _workView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        _workView.Children.Add(head);
        _workView.Children.Add(body);
        _workView.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            e.Handled = true;
            CloseWorkView();
        };
        Grid.SetRowSpan(_workView, 3);
        middle.Children.Add(_workView);
    }

    /// <summary>The Commit panel's Diff: the view opens on the first changed file (or the one picked last).</summary>
    private void OpenWorkView()
    {
        _commitFlyout.Hide();
        if (_changes.Count == 0) { Toast(_root, "No changes to show"); return; }
        _workView.Visibility = Visibility.Visible;
        ShowWorkChanges();
    }

    private void CloseWorkView()
    {
        if (!WorkViewOpen) return;
        _workView.Visibility = Visibility.Collapsed;
        _workPicked = null;
        _workShown = null;
    }

    /// <summary>The changes were read again (or the view opened): the tree takes them, and the picked file's diff too.</summary>
    private void ShowWorkChanges()
    {
        if (!WorkViewOpen) return;
        _workCount.Text = _changes.Count == 1 ? "1 file" : $"{_changes.Count} files";
        _workTree.Show(_changes);
        if (_changes.Count == 0) { CloseWorkView(); return; } // all committed
        var pick = _workPicked is { } was ? _changes.FirstOrDefault(c => c.Path == was.Path) ?? _changes[0] : _changes[0];
        _ = ShowWorkFileAsync(pick);
    }

    /// <summary>A changed file's diff: the last commit's (its old name's, when renamed) beside the folder's.</summary>
    private async Task ShowWorkFileAsync(WorkChange c)
    {
        var repo = _repo;
        var read = ++_workRead;
        if (_workPicked?.Path != c.Path) _workShown = null;
        _workPicked = c;
        _workTree.Pick(c);
        try
        {
            var (old, now) = await Task.Run(async () =>
            {
                var before = c.Untracked || c.Status == "A" ? null : await _git.AtHeadAsync(repo, c.From ?? c.Path, CancellationToken.None);
                var after = c.Status == "D" ? new FileText("", null, null, false, 0) : RepoFiles.Read(RepoFileOps.Full(repo, c.Path));
                return (before, after);
            });
            if (read != _workRead || repo != _repo || !WorkViewOpen) return;
            if (c.Status != "D" && now.Text is null)
            {
                ShowWorkNote(now.Note ?? "This file can't be compared.");
                return;
            }
            var sides = (old ?? "", now.Text ?? "");
            if (_workShown == sides) return; // the same as on screen: left as it is (its scroll too)
            _workShown = sides;
            var diff = WorkDiff();
            _workNote.Visibility = Visibility.Collapsed;
            diff.Root.Visibility = Visibility.Visible;
            diff.Place = left => Task.FromResult<CodePlace?>(left ? new CodePlace(repo, "HEAD", "the last commit", _ => false) : new CodePlace(repo, "", "the folder", _ => false));
            diff.Show(c.Path, c.From is { } from && from != c.Path ? $"{from} · last commit" : "Last commit", "Working copy", sides.Item1, sides.Item2, false, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitException)
        {
            if (read == _workRead) ShowWorkNote("Couldn't read the changes: " + First(ex.Message));
        }
    }

    private void ShowWorkNote(string text)
    {
        _workShown = null;
        _workNote.Text = text;
        _workNote.Visibility = Visibility.Visible;
        if (_workDiff is not null) _workDiff.Root.Visibility = Visibility.Collapsed;
    }

    /// <summary>The view's diff, built the first time it shows (a browser of its own). Ctrl+click opens a file in a tab.</summary>
    private MonacoDiffView WorkDiff()
    {
        if (_workDiff is not null) return _workDiff;
        _workDiff = new MonacoDiffView();
        _workDiff.OpenFile += (path, line) =>
        {
            CloseWorkView();
            ShowCode(path, line, 1);
        };
        _workDiffHost.Children.Insert(0, _workDiff.Root);
        return _workDiff;
    }
}
