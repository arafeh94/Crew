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
/// A changed file in a list: status letter, name, +added −removed; the picked one is tinted. The one row for changed
/// files everywhere (the Diff tab, a commit's files, Ask Claude's changes), as is <see cref="Folder"/> for their folders.
/// </summary>
internal sealed class ChangedFileRow
{
    private const double Indent = 16;
    private readonly Border _mark = new() { Background = Theme.Soft(Theme.Current.Accent), CornerRadius = new CornerRadius(6), IsHitTestVisible = false };

    public Border Root { get; }
    /// <summary>A place before the counts (the Diff tab's comment count).</summary>
    public Border Badge { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
    public bool Selected { set => _mark.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }

    public ChangedFileRow(FileLook f, string name, int depth, bool selected, Action open)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(Left(depth), 5, 8, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = new TextBlock { Text = f.Status, FontWeight = FontWeights.Bold, FontSize = 12, Width = 12, Foreground = Theme.B(StatusColor(f.Status)), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = name, FontSize = 13, Foreground = Theme.B(Theme.Current.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (f.Status == "D") label.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        AutomationProperties.SetName(label, f.Path);
        var counts = Counts(f.Added, f.Removed, 11.5);
        counts.Children.Insert(0, Badge);
        Grid.SetColumn(label, 1);
        Grid.SetColumn(counts, 2);
        grid.Children.Add(status);
        grid.Children.Add(label);
        grid.Children.Add(counts);
        Selected = selected;
        Root = Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(Theme.Current.Card, 0), Child = new Grid { Children = { _mark, grid } } }, open);
    }

    /// <summary>A folder's row: a click folds it, or opens it again.</summary>
    public static Border Folder(string name, int depth, bool closed, Action toggle)
    {
        var p = Theme.Current;
        var line = new Grid { ColumnSpacing = 6, Padding = new Thickness(6 + depth * Indent, 5, 8, 5) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var chevron = new FontIcon { Glyph = closed ? "\uE76C" : "\uE70D", FontSize = 10, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var icon = new FontIcon { Glyph = "\uE8B7", FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = name, FontSize = 12.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(label, 2);
        line.Children.Add(chevron);
        line.Children.Add(icon);
        line.Children.Add(label);
        return Pressable(new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = line }, toggle);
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
/// Changed files as folders that fold (<see cref="FileTree{T}"/>): a commit's files and Ask Claude's changes. Rows are
/// built only where they are on screen, so a commit of thousands of files costs no more than a small one.
/// </summary>
internal sealed class FileTreeView<T> where T : class
{
    private readonly Func<T, FileLook> _look;
    private readonly Action<T> _open;
    private readonly Dictionary<T, ChangedFileRow> _rows = [];
    private FileTree<T> _tree;
    private T? _picked;

    public ItemsRepeater Root { get; } = new() { Layout = new StackLayout { Spacing = 2 } };

    public FileTreeView(Func<T, FileLook> look, Action<T> open)
    {
        (_look, _open) = (look, open);
        _tree = new FileTree<T>([], f => look(f).Path);
        Root.ItemTemplate = new RowFactory(Row, release: true);
    }

    /// <summary>A folder was folded (true) or opened, by its path ("app/modules").</summary>
    public event Action<string, bool>? Folded;

    /// <summary>
    /// Other files, none picked: every folder open, or with <paramref name="closed"/> the folders it names by path folded
    /// (the Git tab's Files: closed until opened).
    /// </summary>
    public void Show(IReadOnlyList<T> files, Func<string, bool>? closed = null)
    {
        _picked = null;
        _tree = new FileTree<T>(files, f => _look(f).Path);
        if (closed is not null) _tree.Fold(closed);
        List();
    }

    /// <summary>Marks a file as the one shown (null: none).</summary>
    public void Pick(T? file)
    {
        if (_picked is { } was && _rows.TryGetValue(was, out var before)) before.Selected = false;
        _picked = file;
        if (file is not null && _rows.TryGetValue(file, out var now)) now.Selected = true;
    }

    private void List()
    {
        _rows.Clear();
        Root.ItemsSource = _tree.Rows();
    }

    private UIElement Row(object item)
    {
        if (item is FileTree<T>.FolderRow d)
            return ChangedFileRow.Folder(d.Name, d.Depth, d.Node.Closed, () => { d.Node.Closed = !d.Node.Closed; Folded?.Invoke(d.Node.Path, d.Node.Closed); List(); });
        if (item is not FileTree<T>.FileRow f) return new Border();
        var row = _rows[f.File] = new ChangedFileRow(_look(f.File), f.Name, f.Depth, f.File == _picked, () => _open(f.File));
        return row.Root;
    }
}
