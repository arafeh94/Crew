using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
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
    /// <summary>One level: a child's chevron (or status letter) sits under its parent's icon.</summary>
    private const double Indent = 18;
    /// <summary>The chevron's column in a folder's row and the status letter's in a file's: the icons and names line up level by level.</summary>
    private const double Lead = 12;
    /// <summary>Something dragged over the row would drop in it: an accent outline (built the first time).</summary>
    private Border? _mark;
    /// <summary>The picked row: the shared tint and bar (built the first time: one row in hundreds is ever picked).</summary>
    private Grid? _picked;
    /// <summary>The row's layers: the picked tint, the level guides, the drop outline, then its line.</summary>
    private readonly Grid _layers;
    private readonly Action _click;

    public Border Root { get; }
    /// <summary>The name shown: where a rename in place opens (<see cref="InlineRename"/>).</summary>
    public TextBlock Label { get; }
    /// <summary>A place before the counts (the Diff tab's comment count).</summary>
    public Border Badge { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
    public bool Selected { set { _selected = value; Paint(); } }
    /// <summary>Cut, waiting for a paste: drawn faded.</summary>
    public bool Dim { set => Root.Opacity = value ? 0.5 : 1; }
    /// <summary>Something dragged over it would be dropped in it: outlined.</summary>
    public bool Target { set { _target = value; Paint(); } }
    private bool _selected, _target;

    /// <param name="tintName">The name in its status's colour too (the Git tab's Files, as its tabs), not only the letter.</param>
    /// <param name="pressable">Its own hover and click (<see cref="Pressable"/>); false in <see cref="FileTreeView{T}"/>,
    /// which takes the pointer once for all its rows (<see cref="Hover"/>, <see cref="Press"/>, <see cref="Click"/>):
    /// eight event hookups a row made long lists stutter while they built.</param>
    public ChangedFileRow(FileLook f, string name, int depth, bool selected, Action open, bool tintName = false, bool pressable = true)
    {
        var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(Left(depth), 6, 8, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FileIcons.Width) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = new TextBlock { Text = f.Status, FontWeight = FontWeights.Bold, FontSize = 12.5, Width = Lead, Foreground = Theme.B(StatusColor(f.Status)), VerticalAlignment = VerticalAlignment.Center };
        var icon = FileIcons.Icon(f.Path, 14);
        var label = Label = new TextBlock { Text = name, FontSize = 14, Foreground = Theme.B(tintName && f.Status.Length > 0 ? StatusColor(f.Status) : Theme.Current.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (f.Status == "D") label.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        AutomationProperties.SetName(label, f.Path);
        // No counts (a file that only is, in Files): the badge's place alone, without a panel around it.
        FrameworkElement counts = f.Added == 0 && f.Removed == 0 ? Badge : Counts(f.Added, f.Removed, 11.5, Badge);
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(label, 2);
        Grid.SetColumn(counts, 3);
        grid.Children.Add(status);
        grid.Children.Add(icon);
        grid.Children.Add(label);
        grid.Children.Add(counts);
        _click = open;
        _layers = Layers(depth, grid);
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(Theme.Current.Card, 0), Child = _layers };
        Root = pressable ? Pressable(card, open) : card;
        Selected = selected;
    }

    private ChangedFileRow(string name, int depth, bool closed, Action toggle, bool pressable)
    {
        var p = Theme.Current;
        var line = new Grid { ColumnSpacing = 6, Padding = new Thickness(Left(depth), 6, 8, 6) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var chevron = new FontIcon { Glyph = closed ? "\uE76C" : "\uE70D", FontSize = 10, Width = Lead, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        // As wide as a file's icon column, so a folder's name starts where its sibling files' names do.
        var icon = FolderIcon(closed);
        var label = Label = new TextBlock { Text = name, FontSize = 14, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(label, name);
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(label, 2);
        line.Children.Add(chevron);
        line.Children.Add(icon);
        line.Children.Add(label);
        _click = toggle;
        _layers = Layers(depth, line);
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = _layers };
        Root = pressable ? Pressable(card, toggle) : card;
        Selected = false;
    }

    private static Grid Layers(int depth, UIElement line)
    {
        var g = new Grid();
        if (depth > 0) g.Children.Add(Guides(depth));
        g.Children.Add(line);
        return g;
    }

    /// <summary>The pointer over it (a list that takes the pointer for its rows): <see cref="Pressable"/>'s hover look.</summary>
    public void Hover(bool on) => Root.Background = Theme.B(on ? Theme.Current.Card2 : Theme.Current.Card, on ? (byte)255 : (byte)0);

    /// <summary>Held down: <see cref="Pressable"/>'s pressed look; let go, the hover look again.</summary>
    public void Press(bool on) => Root.Background = on ? Theme.B(Theme.Current.Border) : Theme.B(Theme.Current.Card2);

    /// <summary>A click on it (a list that takes the pointer for its rows): opens the file, folds the folder.</summary>
    public void Click() => _click();

    /// <summary>A folder: filled in the theme's warm colour while folded; open, its open shape in the accent over a faint fill.</summary>
    private static FrameworkElement FolderIcon(bool closed)
    {
        var p = Theme.Current;
        if (closed)
            return new FontIcon { Glyph = "\uE8D5", FontSize = 14, Width = FileIcons.Width, Foreground = Theme.B(p.Warning), Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center };
        return new Grid
        {
            Width = FileIcons.Width,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE8D5", FontSize = 14, Foreground = Theme.B(p.AccentText), Opacity = 0.4 },
                new FontIcon { Glyph = "\uE838", FontSize = 14, Foreground = Theme.B(p.AccentText) },
            },
        };
    }

    /// <summary>A line down each level the row sits in, under its parent's chevron: deep paths read as columns.</summary>
    private static UIElement Guides(int depth)
    {
        var lines = new Grid { IsHitTestVisible = false };
        for (var level = 0; level < depth; level++)
            lines.Children.Add(new Border
            {
                Width = 1,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(Left(level) + Lead / 2, 0, 0, 0),
                Background = Theme.B(Theme.Current.Border),
            });
        return lines;
    }

    /// <summary>A folder's row: a click folds it, or opens it again.</summary>
    public static Border Folder(string name, int depth, bool closed, Action toggle) => ForFolder(name, depth, closed, toggle).Root;

    /// <summary>A folder's row that can be picked and dropped on (the Git tab's Files).</summary>
    public static ChangedFileRow ForFolder(string name, int depth, bool closed, Action toggle, bool pressable = true) => new(name, depth, closed, toggle, pressable);

    private void Paint()
    {
        if (_selected && _picked is null) _layers.Children.Insert(0, _picked = PickedMark(inset: 7));
        if (_picked is not null) _picked.Visibility = _selected ? Visibility.Visible : Visibility.Collapsed;
        if (_target && _mark is null)
        {
            _mark = new Border { CornerRadius = new CornerRadius(6), IsHitTestVisible = false, BorderThickness = new Thickness(1.5) };
            _layers.Children.Insert(_layers.Children.Count - 1, _mark); // under the line, over the tint and guides
        }
        if (_mark is not null)
        {
            _mark.Visibility = _target ? Visibility.Visible : Visibility.Collapsed;
            _mark.BorderBrush = _target ? Theme.B(Theme.Current.Accent) : null;
        }
    }

    /// <summary>Where a row's first column starts (a file's status letter, a folder's chevron): the same for both at a depth.</summary>
    public static double Left(int depth) => 6 + depth * Indent;

    public static StackPanel Counts(int added, int removed, double size, UIElement? first = null)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (first is not null) p.Children.Add(first);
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
/// Rows are built only where they come on screen, once: each is kept by its path and shown again as it scrolls back,
/// and a fresh list (the folder changed, a folder folded) keeps every row whose file or folder looks the same. Building
/// rows as they scrolled in, and again for every look at the folder, made scrolling the Files tab stutter. The
/// Files tab adds its explorer's parts through <see cref="Built"/> and <see cref="FolderClick"/>: rows picked several at
/// once, cut ones faded, the folder something is dragged over outlined, a row renamed in place (<see cref="Rename"/>).
/// </summary>
internal sealed class FileTreeView<T> where T : class
{
    private readonly Func<T, FileLook> _look;
    private readonly Action<T> _open;
    /// <summary>The rows built, files and folders, by path: kept while their path is in the list.</summary>
    private readonly Dictionary<string, ChangedFileRow> _rows = new(StringComparer.Ordinal);
    /// <summary>What each kept row shows (<see cref="Look"/>): one that looks different is built again.</summary>
    private readonly Dictionary<string, string> _shows = new(StringComparer.Ordinal);
    /// <summary>The list's files and folders now, by path: a kept row's click acts on the current one.</summary>
    private readonly Dictionary<string, FileTree<T>.Row> _now = new(StringComparer.Ordinal);
    /// <summary>The folder last opened or folded, and when: a second click on it within a double-click is no fold.</summary>
    private (string Path, long At) _lastToggle = ("", 0);
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dimmed = new(StringComparer.Ordinal);
    private string? _target;
    private FileTree<T> _tree;
    private IReadOnlyList<FileTree<T>.Row> _list = [];
    /// <summary>The row being renamed in place, and its path: the list waits while it's open (<see cref="List"/>).</summary>
    private InlineRename? _edit;
    private string? _editPath;
    private bool _listWaiting;

    /// <summary>Rows touch (their padding keeps them apart) so the level guides run unbroken.</summary>
    public ItemsRepeater Root { get; } = new() { Layout = new StackLayout { Spacing = 0 } };

    public FileTreeView(Func<T, FileLook> look, Action<T> open)
    {
        (_look, _open) = (look, open);
        _tree = new FileTree<T>([], f => look(f).Path);
        Root.ItemTemplate = new KeptRowFactory(Row);
        TakePointer();
    }

    /// <summary>A row's right-click: the row, its path, whether it's a folder, and where in the row.</summary>
    public Action<FrameworkElement, string, bool, Windows.Foundation.Point>? RowRightTapped { get; set; }

    /// <summary>A row's double-click: its path and whether it's a folder.</summary>
    public Action<string, bool>? RowDoubleTapped { get; set; }

    /// <summary>The pointer pressed and moved on a row (the Git tab's Files starts a drag from these).</summary>
    public Action<FrameworkElement, string, PointerRoutedEventArgs>? RowPointerPressed { get; set; }
    public Action<FrameworkElement, string, PointerRoutedEventArgs>? RowPointerMoved { get; set; }

    /// <summary>What each row's element is: its path, whether it's a folder, and the row (on the element's Tag).</summary>
    private sealed record RowTag(string Path, bool Folder, ChangedFileRow Row);

    /// <summary>The row an event came from (a pointer's, a drag's OriginalSource), or null over no row.</summary>
    public (string Path, bool Folder, FrameworkElement Element)? RowAt(object? source)
    {
        var tag = TagAt(source);
        return tag is null ? null : (tag.Path, tag.Folder, tag.Row.Root);
    }

    private RowTag? TagAt(object? source)
    {
        for (var at = source as DependencyObject; at is not null && at != Root; at = VisualTreeHelper.GetParent(at))
            if (at is FrameworkElement { Tag: RowTag t }) return t;
        return null;
    }

    private ChangedFileRow? _hover;
    private ChangedFileRow? _down;
    private object? _lastSource;
    private RowTag? _lastTag;

    /// <summary>
    /// The pointer for every row at once: hover, press and click as <see cref="WindowHelpers.Pressable"/> does them, and
    /// the pages' right-click, double-click and drag start. One set of handlers on the list instead of a dozen on each
    /// row: subscribing a WinUI event costs, and a trace of a scroll showed those hookups as a third of building a row.
    /// </summary>
    private void TakePointer()
    {
        Root.PointerMoved += (_, e) =>
        {
            // A move inside the same element is the same row: no walk up the tree each time.
            if (!ReferenceEquals(e.OriginalSource, _lastSource)) (_lastSource, _lastTag) = (e.OriginalSource, TagAt(e.OriginalSource));
            var tag = _lastTag;
            HoverOn(tag?.Row);
            if (tag is not null) RowPointerMoved?.Invoke(tag.Row.Root, tag.Path, e);
        };
        // Out of the list: nothing lit, and a press held out of it is no click (the list doesn't capture the pointer: the
        // Files tab's drag starts from a row's own moves).
        Root.PointerExited += (_, e) =>
        {
            if (StillOver(Root, e)) return;
            if (_down is { } d) { _down = null; d.Hover(false); }
            HoverOn(null);
            _lastSource = null;
        };
        Root.PointerCanceled += (_, _) => { _down = null; HoverOn(null); };
        Root.PointerCaptureLost += (_, _) => { if (_down is { } d) { _down = null; d.Hover(d == _hover); } };
        Root.PointerPressed += (_, e) =>
        {
            if (TagAt(e.OriginalSource) is not { } tag) return;
            RowPointerPressed?.Invoke(tag.Row.Root, tag.Path, e);
            if (!e.GetCurrentPoint(Root).Properties.IsLeftButtonPressed) return;
            _down = tag.Row;
            tag.Row.Press(true);
        };
        Root.PointerReleased += (_, e) =>
        {
            var down = _down;
            _down = null;
            if (down is null) return;
            var tag = TagAt(e.OriginalSource);
            down.Hover(tag?.Row == down);
            // After the pointer event: a click that rebuilds the list (a folder folded) mustn't pull the row out mid-event.
            if (tag?.Row == down) AfterPointerEvent(down.Click);
        };
        Root.RightTapped += (_, e) =>
        {
            if (RowRightTapped is null || TagAt(e.OriginalSource) is not { } tag) return;
            e.Handled = true;
            RowRightTapped(tag.Row.Root, tag.Path, tag.Folder, e.GetPosition(tag.Row.Root));
        };
        Root.DoubleTapped += (_, e) =>
        {
            if (RowDoubleTapped is null || TagAt(e.OriginalSource) is not { } tag) return;
            RowDoubleTapped(tag.Path, tag.Folder);
        };
    }

    private void HoverOn(ChangedFileRow? row)
    {
        if (row == _hover) return;
        if (_hover is { } old && old != _down) old.Hover(false);
        _hover = row;
        if (row is null) { HoverWatch.Left(Root); return; }
        if (row != _down) row.Hover(true);
        HoverWatch.Enter(Root, () => HoverOn(null)); // the pointer left without an exit: put out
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

    /// <summary>Scrolls a row to the middle of the list (Locate), or with <paramref name="center"/> false only as far as it takes to show it.</summary>
    public void BringIntoView(string path, bool center = true)
    {
        var at = _list.ToList().FindIndex(r => Key(r) == path);
        if (at < 0) return;
        Root.UpdateLayout();
        if (Root.GetOrCreateElement(at) is { } row)
            row.StartBringIntoView(center ? new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false } : new BringIntoViewOptions { AnimationDesired = false });
    }

    /// <summary>
    /// Renames a row in place: it's scrolled into view and its name turns into a box (<see cref="InlineRename"/>).
    /// <paramref name="commit"/> renames (true: done, false: it couldn't and said why). False when the row isn't in the
    /// list (filtered out, or in a folded folder). While the box is open the list waits (the folder read again, the file
    /// watcher), so its row and box stay; it's set once the box closes, or at once when the row's file is gone.
    /// </summary>
    public bool Rename(string path, Func<string, Task<bool>> commit, Func<string, string?>? problem, Control? focusAfter)
    {
        _edit?.Cancel();
        var at = _list.ToList().FindIndex(r => Key(r) == path);
        if (at < 0) return false;
        BringIntoView(path, center: false);
        if (!_rows.TryGetValue(path, out var row)) return false;
        var edit = InlineRename.Start(row.Label, commit, keepExtension: _list[at] is FileTree<T>.FileRow, problem, focusAfter, name: RepoFileOps.NameOf(path));
        if (edit is null) return false;
        (_edit, _editPath) = (edit, path);
        edit.Ended += () =>
        {
            if (_edit != edit) return;
            (_edit, _editPath) = (null, null);
            if (!_listWaiting) return;
            _listWaiting = false;
            List();
        };
        return true;
    }

    private string Key(FileTree<T>.Row r) => r switch
    {
        FileTree<T>.FolderRow d => d.Node.Path,
        FileTree<T>.FileRow f => _look(f.File).Path,
        _ => "",
    };

    /// <summary>
    /// The list as the tree is now. The same lines looking the same (the folder looked at again, nothing changed) leave
    /// it as it is; otherwise it's set again, and the rows that look the same are the kept ones (nothing is built).
    /// A row being renamed in place holds it until the box closes: setting the list takes the rows off the page and puts
    /// them back, and the box would lose its focus (and the name typed so far) to a read of the folder.
    /// </summary>
    private void List()
    {
        using var _ui = UiWatch.Doing("file tree list");
        var rows = _tree.Rows();
        if (_edit is { } edit)
        {
            if (rows.Any(r => Key(r) == _editPath)) { _listWaiting = true; return; }
            _listWaiting = false;
            edit.Cancel(); // its file is gone (deleted, another repo): nothing left to rename
        }
        // What the folded folders in the list hold, one level down: built ahead (Prepare), kept with the rest.
        var ahead = rows.OfType<FileTree<T>.FolderRow>().Where(d => d.Node.Closed).SelectMany(_tree.Inside).ToList();
        _now.Clear();
        foreach (var r in ahead) _now[Key(r)] = r;
        foreach (var r in rows) _now[Key(r)] = r;
        foreach (var gone in _rows.Keys.Where(k => !_now.ContainsKey(k)).ToList())
        {
            _rows.Remove(gone);
            _shows.Remove(gone);
        }
        var same = rows.Count == _list.Count && Root.ItemsSource is not null;
        for (var i = 0; same && i < rows.Count; i++) same = Key(rows[i]) == Key(_list[i]) && Look(rows[i]) == Look(_list[i]);
        _list = rows;
        if (!same) Root.ItemsSource = rows;
        Prepare(ahead);
    }

    /// <summary>The rows <see cref="Prepare"/> still has to build; a newer list replaces them.</summary>
    private Queue<FileTree<T>.Row> _ahead = new();
    private bool _preparing;

    /// <summary>
    /// Builds the rows inside the folded folders in the list, a few at a time while nothing else waits (low priority),
    /// so a folder opened shows rows that already exist instead of building them then (it felt stuck).
    /// </summary>
    private void Prepare(IReadOnlyList<FileTree<T>.Row> ahead)
    {
        _ahead = new Queue<FileTree<T>.Row>(ahead.Where(r => !_rows.TryGetValue(Key(r), out _) || _shows.GetValueOrDefault(Key(r)) != Look(r)).Take(MaxAhead));
        if (_preparing || _ahead.Count == 0) return;
        _preparing = true;
        if (_aheadTimer is null)
        {
            _aheadTimer = Root.DispatcherQueue.CreateTimer();
            _aheadTimer.Interval = AheadRest;
            _aheadTimer.IsRepeating = true;
            _aheadTimer.Tick += (_, _) => PrepareSome();
        }
        _aheadTimer.Start();
    }

    /// <summary>
    /// How long one go of building ahead may hold the UI thread: a scroll or a click waits at most this long. It was ten
    /// rows a go, but a row can take 2 to 12 ms (after the first load most), so a go took up to 120 ms: the tree stuttered.
    /// </summary>
    private const double AheadMs = 6;

    /// <summary>
    /// The rest between two goes. Queued one after another, even at low priority, the goes ran back to back for 300 to
    /// 500 ms (a trace of a scroll): the window's input and drawing came only after. A timer leaves the thread free between.
    /// </summary>
    private static readonly TimeSpan AheadRest = TimeSpan.FromMilliseconds(24);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _aheadTimer;
    /// <summary>Rows built ahead for one list at most (a folder of thousands is built as it shows).</summary>
    private const int MaxAhead = 600;

    private void PrepareSome()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (_ahead.Count > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds < AheadMs)
            Row(_ahead.Dequeue());
        if (_ahead.Count > 0) return;
        _aheadTimer?.Stop();
        _preparing = false;
    }

    /// <summary>What a line shows: a kept row is used again only while this is the same.</summary>
    private string Look(FileTree<T>.Row r) => r switch
    {
        FileTree<T>.FolderRow d => $"D|{d.Name}|{d.Depth}|{d.Node.Closed}",
        FileTree<T>.FileRow f when _look(f.File) is var l => $"F|{f.Name}|{f.Depth}|{l.Status}|{l.Added}|{l.Removed}",
        _ => "",
    };

    private UIElement Row(object item)
    {
        if (item is not FileTree<T>.Row r) return new Border();
        var path = Key(r);
        var look = Look(r);
        if (!_rows.TryGetValue(path, out var row) || _shows.GetValueOrDefault(path) != look)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            row = r switch
            {
                // The click finds the folder and the file in the list as it is then: the row may outlive this one.
                FileTree<T>.FolderRow d => ChangedFileRow.ForFolder(d.Name, d.Depth, d.Node.Closed, () => Toggle(path), pressable: false),
                FileTree<T>.FileRow f => new ChangedFileRow(_look(f.File), f.Name, f.Depth, _selected.Contains(path),
                    () => { if (_now.GetValueOrDefault(path) is FileTree<T>.FileRow now) _open(now.File); }, TintNames, pressable: false),
                _ => null,
            };
            if (row is null) return new Border();
            row.Root.Tag = new RowTag(path, r is FileTree<T>.FolderRow, row);
            _rows[path] = row;
            _shows[path] = look;
            Built?.Invoke(row.Root, path, r is FileTree<T>.FolderRow);
            Count(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        row.Selected = _selected.Contains(path);
        row.Dim = _dimmed.Contains(path);
        row.Target = _target == path;
        return row.Root;
    }

    // Rows built while scrolling or opening a folder, summed and logged once things settle: a scroll that builds many
    // rows at once is the one that stutters.
    private int _builtRows;
    private double _builtMs;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _builtLog;

    private void Count(double ms)
    {
        _builtRows++;
        _builtMs += ms;
        if (_builtLog is null)
        {
            _builtLog = Root.DispatcherQueue.CreateTimer();
            _builtLog.Interval = TimeSpan.FromMilliseconds(400);
            _builtLog.IsRepeating = false;
            _builtLog.Tick += (_, _) =>
            {
                if (_builtMs >= 30) Log.Write($"timing: file tree built {_builtRows} rows in {_builtMs:0} ms ({_builtMs / _builtRows:0.0} ms each)");
                (_builtRows, _builtMs) = (0, 0);
            };
        }
        _builtLog.Stop();
        _builtLog.Start();
    }

    /// <summary>A folder's row clicked: folded, or opened again (unless the page took the click).</summary>
    private void Toggle(string path)
    {
        if (FolderClick?.Invoke(path) == true || _now.GetValueOrDefault(path) is not FileTree<T>.FolderRow d) return;
        // A double-click (or a touchpad tap read twice) came as two clicks: it opened the folder and folded it again at
        // once. The second click of one is taken as nothing.
        var now = Environment.TickCount64;
        if (_lastToggle.Path == path && now - _lastToggle.At < WindowHelpers.DoubleClickTime.TotalMilliseconds) return;
        _lastToggle = (path, now);
        d.Node.Closed = !d.Node.Closed;
        Folded?.Invoke(path, d.Node.Closed);
        List();
    }
}
