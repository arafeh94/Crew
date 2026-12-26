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
/// changes, the Git tab's Files), as is <see cref="Folder"/> for their folders. One row can show any file or folder
/// again (<see cref="ShowFile"/>, <see cref="ShowFolder"/>): <see cref="FileTreeView{T}"/> keeps a screenful of them
/// and fills them as the list scrolls or a folder opens, the way an editor's file tree does, instead of building a row
/// for every line (about ten elements each: building them as they scrolled in made the tree stutter).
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
    private readonly Grid _layers = new();
    /// <summary>Status letter or chevron · icon · name · counts.</summary>
    private readonly Grid _line = new() { ColumnSpacing = 6 };
    private readonly Grid _icon = new() { Width = FileIcons.Width, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _counts = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock? _status, _added, _removed, _binary;
    private FontIcon? _chevron;
    private Grid? _guides;
    private string? _iconKey;
    /// <summary>
    /// The icons this row has shown, by key, all kept in its icon cell (the one shown visible): a row filled again with
    /// another type of file shows the one it has instead of making a new element. New elements on every refill were
    /// WinUI objects .NET holds, and WinUI asked .NET for a full garbage collection every few seconds of scrolling.
    /// </summary>
    private readonly Dictionary<string, FrameworkElement> _icons = new(StringComparer.Ordinal);
    private Palette? _iconsIn;
    private Action _click;

    public Border Root { get; }
    /// <summary>The name shown: where a rename in place opens (<see cref="InlineRename"/>).</summary>
    public TextBlock Label { get; } = new() { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>A place before the counts (the Diff tab's comment count).</summary>
    public Border Badge { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
    public bool Selected { set { _selected = value; Paint(); } }
    /// <summary>Cut, waiting for a paste: drawn faded.</summary>
    public bool Dim { set => Root.Opacity = value ? 0.5 : 1; }
    /// <summary>Something dragged over it would be dropped in it: outlined.</summary>
    public bool Target { set { _target = value; Paint(); } }
    /// <summary>What a click on it does (the list's rows are filled again with other files: it changes with them).</summary>
    public Action OnClick { set => _click = value; }
    private bool _selected, _target;

    /// <param name="tintName">The name in its status's colour too (the Git tab's Files, as its tabs), not only the letter.</param>
    /// <param name="pressable">Its own hover and click (<see cref="Pressable"/>); false in <see cref="FileTreeView{T}"/>,
    /// which takes the pointer once for all its rows (<see cref="Hover"/>, <see cref="Press"/>, <see cref="Click"/>).</param>
    public ChangedFileRow(FileLook f, string name, int depth, bool selected, Action open, bool tintName = false, bool pressable = true)
        : this(open, pressable)
    {
        ShowFile(f, name, depth, tintName);
        Selected = selected;
    }

    private ChangedFileRow(string name, int depth, bool closed, Action toggle, bool pressable) : this(toggle, pressable)
    {
        ShowFolder(name, depth, closed);
        Selected = false;
    }

    private ChangedFileRow(Action click, bool pressable)
    {
        _click = click;
        _line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FileIcons.Width) });
        _line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _counts.Children.Add(Badge);
        Grid.SetColumn(_icon, 1);
        Grid.SetColumn(Label, 2);
        Grid.SetColumn(_counts, 3);
        _line.Children.Add(_icon);
        _line.Children.Add(Label);
        _line.Children.Add(_counts);
        _layers.Children.Add(_line);
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.Shared(Theme.Current.Card, 0), Child = _layers };
        Root = pressable ? Pressable(card, () => _click()) : card;
    }

    /// <summary>An empty row for a list that fills its rows (<see cref="FileTreeView{T}"/>): the list takes the pointer.</summary>
    public static ChangedFileRow ForList() => new(() => { }, pressable: false);

    /// <summary>Shows a file: its status letter, icon, name (struck through when deleted) and counts.</summary>
    public void ShowFile(FileLook f, string name, int depth, bool tintName = false)
    {
        Level(depth);
        if (_chevron is not null) _chevron.Visibility = Visibility.Collapsed;
        if (_status is null)
        {
            _status = new TextBlock { FontWeight = FontWeights.Bold, FontSize = 12.5, Width = Lead, VerticalAlignment = VerticalAlignment.Center };
            _line.Children.Add(_status);
        }
        _status.Visibility = Visibility.Visible;
        _status.Text = f.Status;
        _status.Foreground = Theme.Shared(StatusColor(f.Status));
        var key = FileIcons.KeyOf(f.Path);
        if (key != _iconKey) Icon(key, () => FileIcons.Icon(f.Path, 14));
        Name(name, f.Path, Theme.Shared(tintName && f.Status.Length > 0 ? StatusColor(f.Status) : Theme.Current.Text1), f.Status == "D");
        Count(ref _binary, f.Added < 0 ? "binary" : null, Theme.Current.Text3);
        Count(ref _added, f.Added > 0 ? "+" + f.Added : null, Theme.Current.SuccessText);
        Count(ref _removed, f.Removed > 0 && f.Added >= 0 ? "−" + f.Removed : null, Theme.Current.CriticalText);
    }

    /// <summary>Shows a folder: its chevron, folder icon (open or folded) and name.</summary>
    public void ShowFolder(string name, int depth, bool closed)
    {
        Level(depth);
        if (_status is not null) _status.Visibility = Visibility.Collapsed;
        if (_chevron is null)
        {
            _chevron = new FontIcon { FontSize = 10, Width = Lead, Foreground = Theme.Shared(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Center };
            _line.Children.Add(_chevron);
        }
        _chevron.Visibility = Visibility.Visible;
        _chevron.Glyph = closed ? "\uE76C" : "\uE70D";
        var key = closed ? "folder|closed" : "folder|open";
        if (key != _iconKey) Icon(key, () => FolderIcon(closed));
        Name(name, name, Theme.Shared(Theme.Current.Text1), struck: false);
        Count(ref _binary, null, "");
        Count(ref _added, null, "");
        Count(ref _removed, null, "");
    }

    private void Icon(string key, Func<FrameworkElement> make)
    {
        if (!ReferenceEquals(_iconsIn, Theme.Current)) { _icons.Clear(); _icon.Children.Clear(); _iconsIn = Theme.Current; } // the theme's colours
        if (_iconKey is { } was && _icons.TryGetValue(was, out var shown)) shown.Visibility = Visibility.Collapsed;
        if (_unkept is not null) { _icon.Children.Remove(_unkept); _unkept = null; }
        _iconKey = key;
        if (_icons.TryGetValue(key, out var kept)) { kept.Visibility = Visibility.Visible; return; }
        var icon = make();
        // A language's mark not yet taken as a picture is drawn (a Viewbox of shapes): not kept, so the picture shows
        // the next time; everything else (pictures, glyphs, badges, folders) is kept.
        _icon.Children.Add(icon);
        if (icon is Grid { Children: [Viewbox] }) { _iconKey = null; _unkept = icon; return; }
        _icons[key] = icon;
    }

    /// <summary>A drawn mark shown once: taken out again when the row shows another icon (<see cref="Icon"/>).</summary>
    private FrameworkElement? _unkept;

    private void Name(string name, string spoken, Microsoft.UI.Xaml.Media.Brush colour, bool struck)
    {
        Label.Text = name;
        Label.Foreground = colour;
        Label.TextDecorations = struck ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None;
        AutomationProperties.SetName(Label, spoken);
    }

    /// <summary>One of the counts: shown with its text, hidden without (built the first time it shows).</summary>
    private void Count(ref TextBlock? block, string? text, string colour)
    {
        if (text is null) { if (block is not null) block.Visibility = Visibility.Collapsed; return; }
        if (block is null)
        {
            block = new TextBlock { FontSize = 11.5 };
            _counts.Children.Add(block);
        }
        block.Text = text;
        block.Foreground = Theme.Shared(colour);
        block.Visibility = Visibility.Visible;
    }

    /// <summary>The row's depth: its indent, and a line down each level it sits in, under its parent's chevron.</summary>
    private void Level(int depth)
    {
        _line.Padding = new Thickness(Left(depth), 6, 8, 6);
        Root.Background = Theme.Shared(Theme.Current.Card, 0); // filled again: not lit for the line it showed before
        if (depth == 0 && _guides is null) return;
        if (_guides is null)
        {
            _guides = new Grid { IsHitTestVisible = false };
            _layers.Children.Insert(0, _guides);
        }
        for (var level = _guides.Children.Count; level < depth; level++)
            _guides.Children.Add(new Border
            {
                Width = 1,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(Left(level) + Lead / 2, 0, 0, 0),
                Background = Theme.Shared(Theme.Current.Border),
            });
        for (var level = 0; level < _guides.Children.Count; level++)
            _guides.Children[level].Visibility = level < depth ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A folder: filled in the theme's warm colour while folded; open, its open shape in the accent over a faint fill.</summary>
    private static FrameworkElement FolderIcon(bool closed)
    {
        var p = Theme.Current;
        if (closed)
            return new FontIcon { Glyph = "\uE8D5", FontSize = 14, Width = FileIcons.Width, Foreground = Theme.Shared(p.Warning), Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center };
        return new Grid
        {
            Width = FileIcons.Width,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE8D5", FontSize = 14, Foreground = Theme.Shared(p.AccentText), Opacity = 0.4 },
                new FontIcon { Glyph = "\uE838", FontSize = 14, Foreground = Theme.Shared(p.AccentText) },
            },
        };
    }

    private FontIcon? _link;

    /// <summary>The link's colour: how the repository's run is (<see cref="MarkLinked"/>).</summary>
    public string LinkColor { set { if (_link is not null) _link.Foreground = Theme.B(value); } }

    /// <summary>
    /// Marks the folder as a repository of a linked project: the small link its shortcut has too, on the icon's corner,
    /// on the page's colour so it reads over the folder.
    /// </summary>
    public void MarkLinked()
    {
        var link = new Border
        {
            Width = 12,
            Height = 11,
            CornerRadius = new CornerRadius(4),
            Background = WindowHelpers.Brush("CrewPageBackground"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -5, -4),
            IsHitTestVisible = false,
            Child = _link = new FontIcon { Glyph = "\uE71B", FontSize = 9, Foreground = Theme.B(Theme.Current.Text1) },
        };
        Canvas.SetZIndex(link, 1); // over the open and the closed folder alike
        _icon.Children.Add(link);
        Label.Margin = new Thickness(4, 0, 0, 0); // clear of the link
    }

    /// <summary>A folder's row: a click folds it, or opens it again.</summary>
    public static Border Folder(string name, int depth, bool closed, Action toggle) => ForFolder(name, depth, closed, toggle).Root;

    /// <summary>A folder's row that can be picked and dropped on.</summary>
    public static ChangedFileRow ForFolder(string name, int depth, bool closed, Action toggle, bool pressable = true) => new(name, depth, closed, toggle, pressable);

    /// <summary>The pointer over it (a list that takes the pointer for its rows): <see cref="Pressable"/>'s hover look.</summary>
    public void Hover(bool on) => Root.Background = Theme.Shared(on ? Theme.Current.Card2 : Theme.Current.Card, on ? (byte)255 : (byte)0);

    /// <summary>Held down: <see cref="Pressable"/>'s pressed look; let go, the hover look again.</summary>
    public void Press(bool on) => Root.Background = on ? Theme.Shared(Theme.Current.Border) : Theme.Shared(Theme.Current.Card2);

    /// <summary>A click on it (a list that takes the pointer for its rows): opens the file, folds the folder.</summary>
    public void Click() => _click();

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
            _mark.BorderBrush = _target ? Theme.Shared(Theme.Current.Accent) : null;
        }
    }

    /// <summary>Where a row's first column starts (a file's status letter, a folder's chevron): the same for both at a depth.</summary>
    public static double Left(int depth) => 6 + depth * Indent;

    public static StackPanel Counts(int added, int removed, double size, UIElement? first = null)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (first is not null) p.Children.Add(first);
        if (added < 0) { p.Children.Add(new TextBlock { Text = "binary", FontSize = size, Foreground = Theme.Shared(Theme.Current.Text3) }); return p; }
        if (added > 0) p.Children.Add(new TextBlock { Text = "+" + added, FontSize = size, Foreground = Theme.Shared(Theme.Current.SuccessText) });
        if (removed > 0) p.Children.Add(new TextBlock { Text = "−" + removed, FontSize = size, Foreground = Theme.Shared(Theme.Current.CriticalText) });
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
/// As an editor's file tree: a screenful of rows (<see cref="ChangedFileRow"/>) is built and filled with the lines on
/// screen as the list scrolls; opening or folding a folder puts in or takes out only its lines. Building a row for
/// every line as it scrolled in, and setting the whole list again for a folder opened, made the tree stutter. The
/// Files tab adds its explorer's parts through <see cref="FolderClick"/>, <see cref="RowRightTapped"/> and the rest: rows
/// picked several at once, cut ones faded, the folder something is dragged over outlined, a row renamed in place
/// (<see cref="Rename"/>).
/// </summary>
internal sealed class FileTreeView<T> where T : class
{
    private readonly Func<T, FileLook> _look;
    private readonly Action<T> _open;
    /// <summary>The rows on screen, by the path each shows.</summary>
    private readonly Dictionary<string, ChangedFileRow> _rows = new(StringComparer.Ordinal);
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
        Root.ItemTemplate = new RecyclingRowFactory(Fill, Free);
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
    /// <summary>One per row, kept on it and filled again with the row (a new one each fill was an object WinUI tracked).</summary>
    private sealed class RowTag(ChangedFileRow row)
    {
        public string Path { get; set; } = "";
        public bool Folder { get; set; }
        public ChangedFileRow Row { get; } = row;
        /// <summary>Showing a line now (false: off screen, free for another).</summary>
        public bool Live { get; set; }
    }

    /// <summary>The row an event came from (a pointer's, a drag's OriginalSource), or null over no row.</summary>
    public (string Path, bool Folder, FrameworkElement Element)? RowAt(object? source)
    {
        var tag = TagAt(source);
        return tag is null ? null : (tag.Path, tag.Folder, tag.Row.Root);
    }

    /// <summary>
    /// The row under a point of the window (a drag's <c>GetPosition(null)</c>). Found by where it is, not by the event's
    /// source: during a drag that is often the list itself, which put every drop at the top.
    /// </summary>
    public (string Path, bool Folder, FrameworkElement Element)? RowUnder(Windows.Foundation.Point inWindow)
    {
        foreach (var e in VisualTreeHelper.FindElementsInHostCoordinates(inWindow, Root, includeAllElements: true))
            if (TagAt(e) is { } t) return (t.Path, t.Folder, t.Row.Root);
        return null;
    }

    private RowTag? TagAt(object? source)
    {
        for (var at = source as DependencyObject; at is not null && at != Root; at = VisualTreeHelper.GetParent(at))
            if (at is FrameworkElement { Tag: RowTag t }) return t.Live ? t : null;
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
            // A move inside the same element is the same row (unless the row was filled with another line since): no
            // walk up the tree each time.
            if (!ReferenceEquals(e.OriginalSource, _lastSource) || _lastTag is { Live: false })
                (_lastSource, _lastTag) = (e.OriginalSource, TagAt(e.OriginalSource));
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
    /// <param name="wholeName">The whole name picked, extension too (a new file, named for the first time).</param>
    /// <param name="ended">The box closed: renamed, or left as it was (Esc, a click away).</param>
    public bool Rename(string path, Func<string, Task<bool>> commit, Func<string, string?>? problem, Control? focusAfter,
        bool wholeName = false, Action? ended = null)
    {
        _edit?.Cancel();
        var at = _list.ToList().FindIndex(r => Key(r) == path);
        if (at < 0) return false;
        BringIntoView(path, center: false);
        if (!_rows.TryGetValue(path, out var row)) return false;
        var edit = InlineRename.Start(row.Label, commit, keepExtension: !wholeName && _list[at] is FileTree<T>.FileRow, problem, focusAfter, name: RepoFileOps.NameOf(path));
        if (edit is null) return false;
        (_edit, _editPath) = (edit, path);
        edit.Ended += () =>
        {
            ended?.Invoke();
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
    /// The list as the tree is now, changed in place: only the lines that came or went (a folder opened: its contents
    /// go in under it) are put in or taken out, so the rows on screen stay where they are and only new lines are
    /// filled. Setting a new list made the list let go of every row and fill them all again: opening a folder stuttered.
    /// A row being renamed in place holds it until the box closes: it would lose its focus (and the name typed so far).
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
        _now.Clear();
        foreach (var r in rows) _now[Key(r)] = r;
        var keys = rows.Select(Key).ToList();
        var looks = rows.Select(Look).ToList();
        int was = _shownKeys.Count, now = keys.Count;
        var before = 0;
        while (before < was && before < now && keys[before] == _shownKeys[before]) before++;
        var after = 0;
        while (after < was - before && after < now - before && keys[now - 1 - after] == _shownKeys[was - 1 - after]) after++;
        _list = rows;
        Root.ItemsSource ??= _shown;
        _shown.Replace(before, was - before - after, rows.Skip(before).Take(now - before - after));
        // The lines kept: one that looks different now (the folder opened: its chevron and icon) is shown again; the
        // rest only take the new line, without telling the list (a click finds its file by path anyway).
        for (var i = 0; i < now; i++)
        {
            if (i == before) i = now - after;
            if (i >= now) break;
            var old = i < before ? i : was - (now - i);
            if (looks[i] != _shownLooks[old]) _shown[i] = rows[i];
            else _shown.Quietly(i, rows[i]);
        }
        _shownKeys = keys;
        _shownLooks = looks;
    }

    /// <summary>The lines the list shows, changed in place (<see cref="List"/>); their paths and looks as shown.</summary>
    private readonly RowList _shown = [];
    private List<string> _shownKeys = [];
    private List<string> _shownLooks = [];

    /// <summary>Rows off screen, ready to be filled with another line: a screenful or so is ever built.</summary>
    private readonly Stack<ChangedFileRow> _pool = new();

    /// <summary>What a line shows: a kept line that looks different is shown again.</summary>
    private string Look(FileTree<T>.Row r) => r switch
    {
        FileTree<T>.FolderRow d => $"D|{d.Name}|{d.Depth}|{d.Node.Closed}",
        FileTree<T>.FileRow f when _look(f.File) is var l => $"F|{f.Name}|{f.Depth}|{l.Status}|{l.Added}|{l.Removed}",
        _ => "",
    };

    /// <summary>A line coming on screen: a free row filled with it (a new one only when none is free).</summary>
    private UIElement Fill(object item)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var fresh = _pool.Count == 0;
        var row = fresh ? ChangedFileRow.ForList() : _pool.Pop();
        var tag = row.Root.Tag as RowTag ?? (RowTag)(row.Root.Tag = new RowTag(row));
        WindowHelpers.Press(row.Label, () => row.Click());
        if (item is not FileTree<T>.Row r) { tag.Live = false; return row.Root; }
        var path = Key(r);
        var folder = r is FileTree<T>.FolderRow;
        switch (r)
        {
            case FileTree<T>.FolderRow d:
                row.ShowFolder(d.Name, d.Depth, d.Node.Closed);
                row.OnClick = () => Toggle(path);
                break;
            case FileTree<T>.FileRow f:
                row.ShowFile(_look(f.File), f.Name, f.Depth, TintNames);
                // The click finds the file in the list as it is then.
                row.OnClick = () => { if (_now.GetValueOrDefault(path) is FileTree<T>.FileRow now) _open(now.File); };
                break;
        }
        (tag.Path, tag.Folder, tag.Live) = (path, folder, true);
        _rows[path] = row;
        row.Selected = _selected.Contains(path);
        row.Dim = _dimmed.Contains(path);
        row.Target = _target == path;
        Count(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, fresh);
        return row.Root;
    }

    /// <summary>A row gone off screen: free for another line.</summary>
    private void Free(UIElement element)
    {
        if (element is not FrameworkElement { Tag: RowTag { Live: true } t }) return;
        t.Live = false;
        if (_rows.TryGetValue(t.Path, out var shown) && shown == t.Row) _rows.Remove(t.Path);
        if (_hover == t.Row) { _hover = null; HoverWatch.Left(Root); }
        if (_down == t.Row) _down = null;
        if (_editPath == t.Path) _edit?.Cancel(); // renamed in place, scrolled away
        t.Row.Hover(false);
        _pool.Push(t.Row);
    }

    /// <summary>The row on screen for a path (a menu or a rename box opens at it); null when it isn't on screen.</summary>
    public FrameworkElement? ElementOf(string path) =>
        _rows.TryGetValue(path, out var row) && row.Root.XamlRoot is not null ? row.Root : null;

    // Rows built while scrolling or opening a folder, summed and logged once things settle: a scroll that builds many
    // rows at once is the one that stutters.
    private int _builtRows, _newRows;
    private double _builtMs;
    /// <summary>The same count for a scroll's probe (<see cref="Services.ScrollProbe"/>), from its last call.</summary>
    private int _probeRows, _probeNew;
    private double _probeMs, _probeMax;

    /// <summary>Rows filled since the last call ("rows filled 40 (3 new) in 6 ms, slowest 0.9 ms"), and starts again.</summary>
    public string FilledSince()
    {
        var said = _probeRows == 0 ? "no rows filled" : $"rows filled {_probeRows} ({_probeNew} new) in {_probeMs:0} ms, slowest {_probeMax:0.0} ms";
        (_probeRows, _probeNew, _probeMs, _probeMax) = (0, 0, 0, 0);
        return said;
    }
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _builtLog;

    private void Count(double ms, bool fresh)
    {
        _builtRows++;
        if (fresh) _newRows++;
        _builtMs += ms;
        _probeRows++;
        if (fresh) _probeNew++;
        _probeMs += ms;
        _probeMax = Math.Max(_probeMax, ms);
        if (_builtLog is null)
        {
            _builtLog = Root.DispatcherQueue.CreateTimer();
            _builtLog.Interval = TimeSpan.FromMilliseconds(400);
            _builtLog.IsRepeating = false;
            _builtLog.Tick += (_, _) =>
            {
                if (_builtMs >= 30) Log.Write($"timing: file tree filled {_builtRows} rows in {_builtMs:0} ms ({_builtMs / _builtRows:0.00} ms each, {_newRows} new)");
                (_builtRows, _newRows, _builtMs) = (0, 0, 0);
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
