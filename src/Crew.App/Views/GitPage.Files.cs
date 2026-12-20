using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's Files (the left column's third tab): the repo's folder as it is on disk, as a tree (tracked files and
/// new ones git doesn't ignore, each with its git status letter), folders closed until opened. A picked file shows over
/// the middle column, read only, until its ×, Branches or PRs takes it away; Ask Claude sees it as the file on screen.
/// The list is read when the tab shows and after the repo is read again, and drawn again only when it changed.
/// </summary>
internal sealed partial class GitPage
{
    private readonly TextBox _dirFilter = new() { PlaceholderText = "Filter files", Padding = new Thickness(0, 6, 8, 6) };
    private FrameworkElement _dirFilterBox = null!;
    private FileTreeView<RepoFile> _dirTree = null!;
    private readonly ScrollViewer _dirScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly StackPanel _dirSkeleton = new() { Spacing = 14, Margin = new Thickness(12, 8, 12, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _dirEmpty = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 16, 12, 0), Visibility = Visibility.Collapsed };
    private readonly Grid _dirFoot = new() { Visibility = Visibility.Collapsed };

    /// <summary>The folder's files as last read, for the repo in <see cref="_dirRepo"/>.</summary>
    private IReadOnlyList<RepoFile> _dirFiles = [];
    private string _dirRepo = "";
    private int _dirLoad;
    /// <summary>The folders opened by hand, by path: still open when the list is read again.</summary>
    private readonly HashSet<string> _openDirs = new(StringComparer.Ordinal);

    // The picked file, over the middle column.
    private readonly Grid _fileView = new() { Visibility = Visibility.Collapsed };
    private readonly MonacoDiffView _fileCode = new();
    private readonly TextBlock _fileNote = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16), Visibility = Visibility.Collapsed };
    private readonly TextBlock _fileName = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _fileWhere = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    /// <summary>The file on screen (null: none), and the text it shows (read again only if the folder's copy changed).</summary>
    private RepoFile? _dirShown;
    private string? _dirShownText;
    private int _fileLoad;

    private const int FilesTab = 2;

    /// <summary>The Files tab's filter, list and foot (Open folder), put in the left column's cells.</summary>
    private void DirColumn(Grid col)
    {
        var p = P;
        _dirTree = new FileTreeView<RepoFile>(f => new FileLook(f.Path, f.Status, 0, 0), f => _ = OpenDirFileAsync(f));
        _dirTree.Folded += (path, closed) =>
        {
            if (_dirFilter.Text.Trim().Length > 0) return; // a filter opens every folder for a moment: not kept
            if (closed) _openDirs.Remove(path);
            else _openDirs.Add(path);
        };
        _dirEmpty.Foreground = Theme.B(p.Text3);
        for (var i = 0; i < 6; i++) _dirSkeleton.Children.Add(SkeletonLines(1));
        _dirFilterBox = SearchField(_dirFilter);
        _dirFilterBox.Margin = new Thickness(12, 0, 12, 8);
        _dirFilterBox.Visibility = Visibility.Collapsed;
        _dirFilter.TextChanged += (_, _) => ShowDir();
        _dirScroll.Content = new StackPanel { Padding = new Thickness(8, 0, 8, 12), Children = { _dirSkeleton, _dirTree.Root, _dirEmpty } };
        var open = CrewButton("\uE838", "Open folder");
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Click += (_, _) => Reveal(_repo, select: false);
        _dirFoot.Padding = new Thickness(16, 12, 16, 14);
        _dirFoot.BorderBrush = Theme.B(p.Border);
        _dirFoot.BorderThickness = new Thickness(0, 1, 0, 0);
        _dirFoot.Children.Add(open);
        Grid.SetRow(_dirFilterBox, 1);
        Grid.SetRow(_dirScroll, 2);
        Grid.SetRow(_dirFoot, 3);
        col.Children.Add(_dirFilterBox);
        col.Children.Add(_dirScroll);
        col.Children.Add(_dirFoot);
    }

    /// <summary>The middle column's cover for a picked file (over the branch's header, graph and commit), as the PR's.</summary>
    private void FileViewIn(Grid middle)
    {
        var p = P;
        _fileName.Foreground = Theme.B(p.Text1);
        _fileWhere.Foreground = Theme.B(p.Text2);
        _fileWhere.FontFamily = SettingsKit.Mono;
        _fileNote.Foreground = Theme.B(p.Text3);
        var icon = new FontIcon { Glyph = "\uE8A5", FontSize = 16, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _fileName, _fileWhere } };
        var reveal = IconButton("\uE838", "Show in Explorer");
        reveal.Click += (_, _) => { if (_dirShown is { } f) Reveal(FullPath(f), select: true); };
        var close = IconButton("\uE711", "Close file");
        close.Click += (_, _) => CloseFileView();
        var head = new Grid { ColumnSpacing = 10, Padding = new Thickness(20, 14, 12, 10) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1);
        Grid.SetColumn(reveal, 2);
        Grid.SetColumn(close, 3);
        head.Children.Add(icon);
        head.Children.Add(words);
        head.Children.Add(reveal);
        head.Children.Add(close);
        var body = new Grid
        {
            Margin = new Thickness(12, 0, 12, 12),
            CornerRadius = new CornerRadius(8),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            Children = { _fileCode.Root, _fileNote },
        };
        _fileView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _fileView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        _fileView.Children.Add(head);
        _fileView.Children.Add(body);
        _fileView.Background = Theme.B(p.Page);
        Grid.SetRowSpan(_fileView, 3);
        middle.Children.Add(_fileView);
    }

    /// <summary>
    /// Another repo: its files aren't these. The list and the open file go; Files reads the new one when it shows, or
    /// after the repo is read (which follows a switch).
    /// </summary>
    private void ResetDir(string repo)
    {
        if (repo == _dirRepo) return;
        _dirRepo = repo;
        _dirLoad++;
        _dirFiles = [];
        _openDirs.Clear();
        _dirFilter.Text = "";
        _dirTree?.Show([]);
        _dirEmpty.Visibility = Visibility.Collapsed;
        CloseFileView();
    }

    /// <summary>
    /// Reads the folder's files (skeletons only the first time) and draws the list only if it changed; a file on screen
    /// is read again too, and redrawn only if its text changed.
    /// </summary>
    private async Task LoadDirAsync()
    {
        var repo = _repo;
        if (repo != _dirRepo) ResetDir(repo);
        if (repo.Length == 0)
        {
            DirNote("No repository: add a project in Settings.");
            return;
        }
        var load = ++_dirLoad;
        if (_dirFiles.Count == 0) { _dirSkeleton.Visibility = Visibility.Visible; _dirEmpty.Visibility = Visibility.Collapsed; }
        try
        {
            var watch = Stopwatch.StartNew();
            var files = await Task.Run(() => _git.FilesOnDiskAsync(repo, CancellationToken.None));
            if (load != _dirLoad || repo != _repo) return;
            _dirSkeleton.Visibility = Visibility.Collapsed;
            if (!files.SequenceEqual(_dirFiles))
            {
                _dirFiles = files;
                ShowDir();
                Log.Write($"timing: git files of {Name(repo)}: {files.Count} listed in {watch.ElapsedMilliseconds} ms");
            }
            else if (files.Count == 0) ShowDir();
            if (_dirShown is { } shown) await ShowDirFileAsync(_dirFiles.FirstOrDefault(f => f.Path == shown.Path) ?? shown);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (load != _dirLoad) return;
            _dirSkeleton.Visibility = Visibility.Collapsed;
            Log.Write($"git: {Name(repo)} files: {First(ex.Message)}");
            if (_dirFiles.Count == 0) DirNote("Couldn't list the files: " + First(ex.Message));
        }
    }

    /// <summary>The list for the filter: every folder open while filtering, else the ones opened by hand.</summary>
    private void ShowDir()
    {
        var q = _dirFilter.Text.Trim();
        var shown = q.Length == 0 ? _dirFiles : _dirFiles.Where(f => f.Path.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        _dirTree.Show(shown, q.Length == 0 ? path => !_openDirs.Contains(path) : _ => false);
        _dirTree.Pick(_dirShown is { } on ? shown.FirstOrDefault(f => f.Path == on.Path) : null);
        if (_dirFiles.Count == 0 && _dirRepo.Length > 0) DirNote("No files in this folder yet.");
        else if (shown.Count == 0) DirNote("No file matches.");
        else _dirEmpty.Visibility = Visibility.Collapsed;
    }

    private void DirNote(string text)
    {
        _dirEmpty.Text = text;
        _dirEmpty.Visibility = Visibility.Visible;
    }

    private string FullPath(RepoFile f) => System.IO.Path.Combine(_repo, f.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));

    /// <summary>A file picked in the list: its name and folder over the middle column, then its text (or why it can't show).</summary>
    private async Task OpenDirFileAsync(RepoFile f)
    {
        using var _ui = UiWatch.Doing("git files: open");
        var changed = _dirShown?.Path != f.Path;
        _dirShown = f;
        _dirTree.Pick(f);
        var slash = f.Path.LastIndexOf('/');
        _fileName.Text = slash < 0 ? f.Path : f.Path[(slash + 1)..];
        _fileWhere.Text = slash < 0 ? Name(_repo) : Name(_repo) + "/" + f.Path[..slash];
        _fileView.Visibility = Visibility.Visible;
        if (changed) { _dirShownText = null; ShowAskContext(); }
        await ShowDirFileAsync(f);
    }

    /// <summary>Reads the file from the folder and shows it, unless the same text is already on screen.</summary>
    private async Task ShowDirFileAsync(RepoFile f)
    {
        var load = ++_fileLoad;
        var full = FullPath(f);
        (string? Text, string? Note) read;
        try { read = await Task.Run(() => RepoFiles.ReadForView(full)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { read = (null, "Couldn't read this file: " + First(ex.Message)); }
        if (load != _fileLoad || _dirShown?.Path != f.Path) return;
        if (read.Text is not { } text)
        {
            _dirShownText = null;
            _fileNote.Text = read.Note ?? "";
            _fileNote.Visibility = Visibility.Visible;
            _fileCode.Root.Visibility = Visibility.Collapsed;
            return;
        }
        _fileNote.Visibility = Visibility.Collapsed;
        _fileCode.Root.Visibility = Visibility.Visible;
        if (text == _dirShownText) return; // read again, unchanged: the view (and where it's scrolled) stays
        _dirShownText = text;
        _fileCode.ShowOne(f.Path, text);
    }

    /// <summary>The file's ×, Branches or PRs: the middle shows the branch again.</summary>
    private void CloseFileView()
    {
        if (_dirShown is null && _fileView.Visibility == Visibility.Collapsed) return;
        _dirShown = null;
        _dirShownText = null;
        _fileLoad++;
        _fileView.Visibility = Visibility.Collapsed;
        _dirTree?.Pick(null);
        ShowAskContext();
    }

    /// <summary>Opens Explorer on a folder, or on the folder of a file with the file picked.</summary>
    private void Reveal(string path, bool select)
    {
        if (path.Length == 0) return;
        try { Process.Start("explorer.exe", select ? $"/select,\"{path}\"" : $"\"{path}\""); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Toast(_root, "Couldn't open Explorer: " + First(ex.Message), error: true);
        }
    }
}
