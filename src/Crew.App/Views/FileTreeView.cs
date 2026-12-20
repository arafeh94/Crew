using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>What a changed file's row shows (<paramref name="Added"/> below 0: binary).</summary>
internal readonly record struct FileLook(string Path, string Status, int Added, int Removed);

/// <summary>
/// A changed file in a list: status letter, the file's type icon (<see cref="FileIcons"/>), name, +added −removed; the
/// picked one is tinted. The one row for changed files everywhere (the Diff tab, a commit's files, Ask Claude's
/// changes, the Git tab's Files), as is <see cref="Folder"/> for their folders.
/// </summary>
internal sealed class ChangedFileRow
{
    private const double Indent = 16;
    private readonly Border _mark = new() { Background = Theme.Soft(Theme.Current.Accent), CornerRadius = new CornerRadius(6), IsHitTestVisible = false };

    public Border Root { get; }
    /// <summary>A place before the counts (the Diff tab's comment count).</summary>
    public Border Badge { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
    public bool Selected { set { _selected = value; Paint(); } }
    /// <summary>Cut, waiting for a paste: drawn faded.</summary>
    public bool Dim { set => Root.Opacity = value ? 0.5 : 1; }
    /// <summary>Something dragged over it would be dropped in it: outlined.</summary>
    public bool Target { set { _target = value; Paint(); } }
    private bool _selected, _target;

    /// <param name="tintName">The name in its status's colour too (the Git tab's Files, as its tabs), not only the letter.</param>
    public ChangedFileRow(FileLook f, string name, int depth, bool selected, Action open, bool tintName = false)
    {
        var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(Left(depth), 5, 8, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FileIcons.Width) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = new TextBlock { Text = f.Status, FontWeight = FontWeights.Bold, FontSize = 12, Width = 12, Foreground = Theme.B(StatusColor(f.Status)), VerticalAlignment = VerticalAlignment.Center };
        var icon = FileIcons.Icon(f.Path);
        var label = new TextBlock { Text = name, FontSize = 13, Foreground = Theme.B(tintName && f.Status.Length > 0 ? StatusColor(f.Status) : Theme.Current.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (f.Status == "D") label.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        AutomationProperties.SetName(label, f.Path);
        var counts = Counts(f.Added, f.Removed, 11.5);
        counts.Children.Insert(0, Badge);
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(label, 2);
        Grid.SetColumn(counts, 3);
        grid.Children.Add(status);
        grid.Children.Add(icon);
        grid.Children.Add(label);
        grid.Children.Add(counts);
        Root = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(Theme.Current.Card, 0), Child = new Grid { Children = { _mark, grid } } }, open);
        Selected = selected;
    }

    private ChangedFileRow(string name, int depth, bool closed, Action toggle)
    {
        var p = Theme.Current;
        var line = new Grid { ColumnSpacing = 6, Padding = new Thickness(6 + depth * Indent, 5, 8, 5) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var chevron = new FontIcon { Glyph = closed ? "\uE76C" : "\uE70D", FontSize = 10, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var icon = new FontIcon { Glyph = closed ? "\uE8B7" : "\uE838", FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = name, FontSize = 12.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(label, name);
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(label, 2);
        line.Children.Add(chevron);
        line.Children.Add(icon);
        line.Children.Add(label);
        Root = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = new Grid { Children = { _mark, line } } }, toggle);
        Selected = false;
    }

    /// <summary>A folder's row: a click folds it, or opens it again.</summary>
    public static Border Folder(string name, int depth, bool closed, Action toggle) => ForFolder(name, depth, closed, toggle).Root;

    /// <summary>A folder's row that can be picked and dropped on (the Git tab's Files).</summary>
    public static ChangedFileRow ForFolder(string name, int depth, bool closed, Action toggle) => new(name, depth, closed, toggle);

    private void Paint()
    {
        _mark.Visibility = _selected || _target ? Visibility.Visible : Visibility.Collapsed;
        _mark.Background = _selected ? Theme.Soft(Theme.Current.Accent) : null;
        _mark.BorderBrush = _target ? Theme.B(Theme.Current.Accent) : null;
        _mark.BorderThickness = new Thickness(_target ? 1.5 : 0);
    }

    /// <summary>Where a file's status letter starts.</summary>
    public static double Left(int depth) => 6 + depth * Indent + (depth > 0 ? 4 : 0);

    public static StackPanel Counts(int added, int removed, double size)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (added < 0) { p.Children.Add(new TextBlock { Text = "binary", FontSize = size, Foreground = Theme.B(Theme.Current.Text3) }); return p; }
        if (added > 0) p.Children.Add(new TextBlock { Text = "+" + added, FontSize = size, Foreground = Theme.B(Theme.Current.SuccessText) });
        if (removed > 0) p.Children.Add(new TextBlock { Text = "−" + removed, FontSize = size, Foreground = Theme.B(Theme.Current.CriticalText) });
        return p;
    }

    public static string StatusColor(string status) => status switch
    {
        "A" => Theme.Current.SuccessText,
        "D" => Theme.Current.CriticalText,
        "R" => Theme.Current.InfoText,
        _ => Theme.Current.WarningText,
    };
}

/// <summary>
/// Files as folders that fold (<see cref="FileTree{T}"/>): a commit's files, Ask Claude's changes, the Git tab's Files.
/// Rows are built only where they are on screen, so a list of thousands of files costs no more than a small one. The
/// Files tab adds its explorer's parts through <see cref="Built"/> and <see cref="FolderClick"/>: rows picked several at
/// once, cut ones faded, the folder something is dragged over outlined.
/// </summary>
internal sealed class FileTreeView<T> where T : class
{
    private readonly Func<T, FileLook> _look;
    private readonly Action<T> _open;
    /// <summary>The rows on screen now, files and folders, by path.</summary>
    private readonly Dictionary<string, ChangedFileRow> _rows = new(StringComparer.Ordinal);
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dimmed = new(StringComparer.Ordinal);
    private string? _target;
    private FileTree<T> _tree;
    private IReadOnlyList<FileTree<T>.Row> _list = [];

    public ItemsRepeater Root { get; } = new() { Layout = new StackLayout { Spacing = 2 } };

    public FileTreeView(Func<T, FileLook> look, Action<T> open)
    {
        (_look, _open) = (look, open);
        _tree = new FileTree<T>([], f => look(f).Path);
        Root.ItemTemplate = new RowFactory(Row, release: true);
    }

    /// <summary>A folder was folded (true) or opened, by its path ("app/modules").</summary>
    public event Action<string, bool>? Folded;

    /// <summary>Each row as it's built (its element, path, and whether it's a folder): the Files tab's menus and drags.</summary>
    public Action<FrameworkElement, string, bool>? Built { get; set; }

    /// <summary>A folder row clicked: true when the click was taken (Ctrl or Shift picks it), false to fold it as usual.</summary>
    public Func<string, bool>? FolderClick { get; set; }

    /// <summary>Changed files' names in their status colour (the Git tab's Files); else only the letter is.</summary>
    public bool TintNames { get; init; }

    /// <summary>The lines in the order shown: each one's path and whether it's a folder (arrow keys, Shift+click).</summary>
    public IReadOnlyList<(string Path, bool Folder)> Order => _list.Select(r => (Key(r), r is FileTree<T>.FolderRow)).ToList();

    /// <summary>Every folder's path, folded ones too.</summary>
    public IReadOnlyList<string> FolderPaths() => _tree.FolderPaths();

    /// <summary>
    /// Other files, none picked: every folder open, or with <paramref name="closed"/> the folders it names by path folded
    /// (the Git tab's Files: closed until opened); <paramref name="folders"/> shows folders with no file in them.
    /// </summary>
    public void Show(IReadOnlyList<T> files, Func<string, bool>? closed = null, IEnumerable<string>? folders = null)
    {
        _selected.Clear();
        _tree = new FileTree<T>(files, f => _look(f).Path, folders);
        if (closed is not null) _tree.Fold(closed);
        List();
    }

    /// <summary>Marks a file as the one shown (null: none).</summary>
    public void Pick(T? file) => Select(file is null ? [] : [_look(file).Path]);

    /// <summary>The rows picked, by path (files and folders).</summary>
    public void Select(IEnumerable<string> paths)
    {
        var next = new HashSet<string>(paths, StringComparer.Ordinal);
        foreach (var path in _selected.Union(next).ToList())
            if (_rows.TryGetValue(path, out var row)) row.Selected = next.Contains(path);
        _selected.Clear();
        _selected.UnionWith(next);
    }

    /// <summary>The rows cut, waiting for a paste.</summary>
    public void Dim(IEnumerable<string> paths)
    {
        var next = new HashSet<string>(paths, StringComparer.Ordinal);
        foreach (var path in _dimmed.Union(next).ToList())
            if (_rows.TryGetValue(path, out var row)) row.Dim = next.Contains(path);
        _dimmed.Clear();
        _dimmed.UnionWith(next);
    }

    /// <summary>The folder something dragged would drop in (null: none; "" the top, which has no row).</summary>
    public void Target(string? folder)
    {
        if (_target == folder) return;
        if (_target is { } was && _rows.TryGetValue(was, out var before)) before.Target = false;
        _target = folder;
        if (folder is not null && _rows.TryGetValue(folder, out var now)) now.Target = true;
    }

    /// <summary>Scrolls a row to the middle of the list (Locate).</summary>
    public void BringIntoView(string path)
    {
        var at = _list.ToList().FindIndex(r => Key(r) == path);
        if (at < 0) return;
        Root.UpdateLayout();
        if (Root.GetOrCreateElement(at) is { } row) row.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
    }

    private string Key(FileTree<T>.Row r) => r switch
    {
        FileTree<T>.FolderRow d => d.Node.Path,
        FileTree<T>.FileRow f => _look(f.File).Path,
        _ => "",
    };

    private void List()
    {
        _rows.Clear();
        Root.ItemsSource = _list = _tree.Rows();
    }

    private UIElement Row(object item)
    {
        if (item is FileTree<T>.FolderRow d)
        {
            var folder = ChangedFileRow.ForFolder(d.Name, d.Depth, d.Node.Closed, () =>
            {
                if (FolderClick?.Invoke(d.Node.Path) == true) return;
                d.Node.Closed = !d.Node.Closed;
                Folded?.Invoke(d.Node.Path, d.Node.Closed);
                List();
            });
            return Keep(folder, d.Node.Path, true);
        }
        if (item is not FileTree<T>.FileRow f) return new Border();
        var path = _look(f.File).Path;
        return Keep(new ChangedFileRow(_look(f.File), f.Name, f.Depth, _selected.Contains(path), () => _open(f.File), TintNames), path, false);
    }

    private Border Keep(ChangedFileRow row, string path, bool folder)
    {
        row.Selected = _selected.Contains(path);
        row.Dim = _dimmed.Contains(path);
        row.Target = _target == path;
        _rows[path] = row;
        Built?.Invoke(row.Root, path, folder);
        return row.Root;
    }
}
