using System.Text;
using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Handlers;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's Files: the files opened from the tree, in tabs over the middle column, as a browser's. Each tab has
/// its file's icon and name, and × (● while it has unsaved edits; middle-click closes too); the picked one joins the
/// page below it. Tabs can be dragged into another order and have a right-click menu (Close others, Close to the right
/// …). Text files are edited in place (Ctrl+S saves, in the file's own encoding and line endings); a file a viewer
/// shows (Markdown, PDF, Word, images … from the Marketplace) opens in its viewer, with Code beside Preview, and Editor
/// too when the viewer brings one (the .env table): all three show and edit the same text, saved the same way. Show
/// changes and Compare open a diff in a tab too. Each repo keeps its own tabs; Branches or PRs hide them, Files shows
/// them again. A slim line at the window's foot (<see cref="Foot"/>) says where the file is, the cursor's line and column,
/// the language, encoding and line endings. The folder is watched: what changes there (another editor, Claude, Explorer) shows in the tree, and
/// in an open file with no unsaved edits.
/// </summary>
internal sealed partial class GitPage
{
    private readonly Grid _fileView = new() { Visibility = Visibility.Collapsed };
    private readonly MonacoDiffView _fileCode = new();
    private readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly ScrollViewer _tabScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollMode = ScrollMode.Enabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollMode = ScrollMode.Disabled,
    };
    /// <summary>Where a Run configuration tab's page shows (over the editor, which hides meanwhile).</summary>
    private readonly Border _runsHost = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _fileNote = new() { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, Visibility = Visibility.Collapsed };
    private readonly TextBlock _footPath = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _footInfo = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>The open file's status line: the window shows it at its very bottom, under the bottom panel (MainWindow.StatusLine).</summary>
    public Grid Foot { get; } = new() { Padding = new Thickness(12, 0, 16, 0), ColumnSpacing = 16 };
    /// <summary>A file (a diff, a page) is on screen, so <see cref="Foot"/> is about something.</summary>
    public bool FootShown => _dirShown is not null && !WorkDiffOpen;
    /// <summary><see cref="FootShown"/> may have changed.</summary>
    public event Action? FootChanged;
    private Button _wrapButton = null!;
    /// <summary>
    /// Preview | Code, for a file a viewer shows that has text too (Markdown, SVG, CSV …); | Editor when the viewer has an
    /// editor page (meta.json "editor": the .env table to edit).
    /// </summary>
    private Segments _viewSwitch = null!;
    private static readonly string[] Views = ["preview", "code", "editor"];
    /// <summary>The view last picked for a type ("preview", "code" or "editor", by extension): files of that type open in it, this run.</summary>
    private readonly Dictionary<string, string> _viewPick = new(StringComparer.OrdinalIgnoreCase);
    private bool _wrapOn = true;

    /// <summary>
    /// Each repo's open tabs (by its folder), and the ones shown now. A linked project's repositories share one list
    /// (by <see cref="LinkedProjects.Prefix"/> + its id); a tab is in one list only: opened on its own, a repository takes its tabs along.
    /// </summary>
    private readonly Dictionary<string, RepoTabs> _repoTabs = new(StringComparer.OrdinalIgnoreCase);
    private RepoTabs _tabsHere = new();
    /// <summary>Saves asked of the page, by the file's key: done when it answers (true: written).</summary>
    private readonly Dictionary<string, TaskCompletionSource<bool>> _saves = new(StringComparer.Ordinal);

    private sealed class RepoTabs
    {
        public List<FileTab> Tabs { get; } = [];
        public FileTab? Active { get; set; }
        /// <summary>Whose files these can be: the repository, or the linked project's.</summary>
        public IReadOnlyList<string> Repos { get; set; } = [];
    }

    /// <summary>
    /// One open tab: a file of the repo, a diff (Show changes, Compare), or a file's run configurations (Run with… →
    /// Edit configurations); its element is built once and kept.
    /// </summary>
    private sealed class FileTab
    {
        /// <summary>How Ctrl+Alt+L formats it (null: no formatter, the strip's button wraps lines instead).</summary>
        public Formatter? Formatter { get; set; }
        public required string Repo { get; init; }
        /// <summary>The file, from the repo's top ("docs/a.md"); for a diff, the right-hand file.</summary>
        public required string Path { get; set; }
        /// <summary>A diff's key and sides (null: a file).</summary>
        public string? DiffKey { get; init; }
        public (string Left, string Right, string Old, string New)? Sides { get; set; }
        /// <summary>A local conflict's view over the diff (Resolve's decision bars), read each time it shows.</summary>
        public Func<object?>? Conflict { get; set; }
        public string? Title { get; set; }
        public bool Diff => DiffKey is not null;
        /// <summary>The file's run configurations, for a Run configuration tab (null: a file or a diff).</summary>
        public RunConfigView? Configs { get; init; }
        public bool Runs => Configs is not null;
        /// <summary>The repo's Project settings, for its Project settings tab (its <see cref="Path"/> is "").</summary>
        public ProjectSettingsView? Project { get; init; }
        /// <summary>The page a tab that isn't a file shows over the editor (null: a file or a diff).</summary>
        /// <summary>A page of Crew's browser (a project's run), for its tab (its <see cref="Path"/> is "").</summary>
        public WebTab? Web { get; init; }
        public ITabPage? Page => (ITabPage?)Configs ?? (ITabPage?)Project ?? Web;
        public FrameworkElement? PageRoot => Configs?.Root ?? (FrameworkElement?)Project?.Root ?? Web?.Page.Root as FrameworkElement;
        /// <summary>A file of the repo, in the editor or a viewer (not a diff or a page).</summary>
        public bool IsFile => !Diff && Page is null;
        /// <summary>The page's name for the file: its full path with "/" (two repos can't mix up their docs/a.md).</summary>
        public string Key => DiffKey ?? (Web is not null ? "web:" + Web.Page.Id : (Runs ? "runs:" : Project is not null ? "project:" : "") + (Repo.TrimEnd('\\', '/') + "/" + Path).Replace('\\', '/'));
        public bool Loaded, Dirty;
        public string View = "code";
        public FileHandler? Viewer;
        /// <summary>What a component's Preview says in the foot (Live, Not drawn), and whether it's a problem.</summary>
        public (string Text, bool Warn)? Preview;
        public string? Text, Note;
        public Encoding? Encoding;
        public DateTime Stamp;
        public long Size;
        public (int Line, int Col, string Lang, string Eol) Cursor = (0, 0, "", ""); // until the editor first tells (the footer reads it before)
        /// <summary>Where its cursor was when Crew last closed (GitPlace): it opens there the first time it shows.</summary>
        public (int Line, int Col)? Resume;
        public Border Root = null!;
        /// <summary>The repository's letters, in a linked project (its tabs are of several).</summary>
        public Border RepoMark = null!;
        public TextBlock Name = null!;
        /// <summary>Holds the file's icon (<see cref="FileIcons.Icon"/>; a diff's, a glyph tinted when picked).</summary>
        public Border Icon = null!;
        public Button Close = null!;
        public Ellipse Dot = null!;
        public bool Hovered;
    }

    private FileTab? _activeTab => _tabsHere.Active;
    /// <summary>The file on screen from Files (Ask Claude's file chip): the picked tab while the tabs show.</summary>
    private FileTab? _dirShown => _fileView.Visibility == Visibility.Visible ? _activeTab : null;
    private bool FilesShown => _tabs.Selected == FilesTab;

    /// <summary>The open tabs of the page's repository; <see cref="AllTabs"/>: of every one in the strip.</summary>
    private IEnumerable<FileTab> OpenTabs(Func<FileTab, bool> which) => _tabsHere.Tabs.Where(t => t.Repo == _repo && which(t));

    private IEnumerable<FileTab> AllTabs(Func<FileTab, bool> which) => _tabsHere.Tabs.Where(which);

    /// <summary>
    /// Something about a tab's file: the page is on its repository first. In a linked project the tab in front can be
    /// another one's than the page's (a branch or folder of that one was picked since).
    /// </summary>
    private void OnTab(FileTab t, Action then)
    {
        if (t.Repo == _repo || t.Repo.Length == 0) then();
        else _ = InPartAsync(t.Repo, then);
    }

    /// <summary>The middle column's cover for the open files: the tab strip and the file (its foot is the window's status line).</summary>
    private void FileViewIn(Grid middle)
    {
        var p = P;
        _footPath.Foreground = _footInfo.Foreground = Theme.B(p.Text2);

        // The strip: the tabs (scrolling sideways when they don't fit), then the file's actions.
        var strip = new Grid { Padding = new Thickness(8, 6, 6, 0), ColumnSpacing = 6 };
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _tabScroll.Content = _tabStrip;
        _tabScroll.PointerWheelChanged += (_, e) =>
        {
            var by = e.GetCurrentPoint(_tabScroll).Properties.MouseWheelDelta;
            _tabScroll.ChangeView(_tabScroll.HorizontalOffset - by, null, null, disableAnimation: true);
            e.Handled = true;
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
        Button Act(string glyph, string name, Action run)
        {
            var b = ToolButton(glyph, name);
            b.Click += (_, _) => run();
            actions.Children.Add(b);
            return b;
        }
        _viewSwitch = new Segments([("\uE890", "Preview"), ("\uE943", "Code"), ("\uE70F", "Editor")], new Thickness(0, 0, 6, 0), iconsOnly: true);
        _viewSwitch.FitHeight(ToolSize); // as tall as the tool buttons beside it: showing it doesn't grow the strip
        _viewSwitch.SetShown(2, false);
        _viewSwitch.Picked += i =>
        {
            if (_activeTab is not { Viewer: not null, Text: not null } t) return;
            var view = Views[i];
            // A component's first Preview asks Claude: picked file by file, not for every .tsx after it.
            if (!t.Viewer.Component) _viewPick[System.IO.Path.GetExtension(t.Path)] = view;
            SetView(t, view);
        };
        actions.Children.Add(_viewSwitch.Root);
        _wrapButton = Act("\uE751", "Wrap lines", () =>
        {
            if (_activeTab is { Diff: false, Formatter: not null } t) _fileCode.FormatDoc(t.Key);
            else ToggleWrap();
        });
        Act("\uE81D", "Locate", () => { if (_activeTab is { } t) OnTab(t, () => Locate(t.Path, focus: false)); });
        var more = Act("\uE712", "More", () => { });
        var moreMenu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        moreMenu.Opening += (_, _) => { if (_activeTab is { } t) FillTabMenu(moreMenu, t, full: true); };
        more.Flyout = moreMenu;
        Grid.SetColumn(actions, 1);
        strip.Children.Add(_tabScroll);
        strip.Children.Add(actions);

        // What's open: the code or viewer, or a note for a file nothing here shows; above it, a Marketplace viewer that
        // could show the file, offered once.
        var body = new Grid
        {
            Margin = new Thickness(8, 0, 8, 10),
            CornerRadius = new CornerRadius(0, 8, 8, 8),
            Background = Theme.B(p.Card),
            Children = { _offerBar, _fileCode.Root, _fileNote, _runsHost },
        };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        foreach (var e in new UIElement[] { _fileCode.Root, _fileNote, _runsHost }) Grid.SetRow((FrameworkElement)e, 1);
        BuildOfferBar();

        Foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_footInfo, 1);
        Foot.Children.Add(_footPath);
        Foot.Children.Add(_footInfo);
        foreach (var over in new[] { _fileView, _workView }) over.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => FootChanged?.Invoke());

        _fileView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _fileView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        _fileView.Children.Add(strip);
        _fileView.Children.Add(body);
        _fileView.Background = Theme.B(p.Page);
        _fileView.PreviewKeyDown += FileKeys;
        Grid.SetRowSpan(_fileView, 3);
        middle.Children.Add(_fileView);

        _fileCode.DocDirty += (key, dirty) =>
        {
            if (TabOf(key) is not { } t) return;
            t.Dirty = dirty;
            PaintTab(t);
        };
        _fileCode.DocSave += (key, text) => _ = SaveAsync(key, text);
        _fileCode.DocFormat += (key, text, version, lines, save) => _ = FormatAsync(key, text, version, lines, save);
        _fileCode.DocImports += (key, text, version) => _ = FormatAsync(key, text, version, lines: null, imports: true);
        _fileCode.Blame += key => { if (TabOf(key) is { Diff: false } t) _ = BlameAsync(t, quiet: false); };
        _fileCode.BlameOff += key => _blamed.Remove(key);
        _fileCode.BlameCommit += (key, hash, action) => { if (TabOf(key) is { } t) _ = BlameCommitAsync(t, hash, action); };
        _fileCode.DocCursor += (line, col, lang, eol) =>
        {
            if (_activeTab is not { IsFile: true } t) return;
            t.Cursor = (line, col, lang, eol);
            if (t.Repo != _repo && t.Repo.Length > 0 && _dirShown == t) _ = InPartAsync(t.Repo, () => { }); // worked in: the page goes with it
            ShowFoot();
            PlaceChanged();
        };
        _fileCode.ViewerOpen += (path, line) =>
        {
            // A viewer names files from the repo's top ("docs/a.md"); a path with a drive is a full one.
            var rel = path.Contains(':') ? RepoFileOps.Rel(_repo, path.Replace('/', '\\')) : path.TrimStart('/');
            if (rel is null) { Toast(_root, "That file isn't in this repository.", error: true); return; }
            if (!File.Exists(FullOf(rel))) { Toast(_root, $"{RepoFileOps.NameOf(rel)} isn't in the folder.", error: true); return; }
            _ = OpenTabAsync(rel, focus: true, line > 0 ? (line, 1, 0) : null);
        };
        ViewerRequestsIn();
        ViewerSqlIn();
        ViewerHttpIn();
        ViewerComponentIn();
        _fileCode.Key += key =>
        {
            switch (key)
            {
                case "closeTab": if (_activeTab is { } t) _ = CloseTabAsync(t, ask: true); break;
                case "runFile": if (_activeTab is { IsFile: true } r) OnTab(r, () => RunFile(r.Path)); break;
                case "nextTab": NextTab(+1); break;
                case "prevTab": NextTab(-1); break;
                case "bookmarks": OpenFind(kind: FindKind.Bookmarks); break;
                case "searchEverywhere": SearchEverywhere(); break;
                case "newFile": NewFileByKey(); break;
                case "goToFile": OpenFind(kind: FindKind.Files); break; // Ctrl+Shift+N, Ctrl+E
                case "goToClass": OpenFind(kind: FindKind.Classes); break; // Ctrl+T (Ctrl+N is New file)
                case "goToSymbol": OpenFind(kind: FindKind.All); break; // Ctrl+Shift+Alt+N
            }
        };
        _fileCode.RunWith += ShowRunWithAt;
        _fileCode.Find += text => OpenFind(text);
        _fileCode.DocBookmarks += (key, lines) => { if (TabOf(key) is { Diff: false } t) Bookmarks.Set(t.Repo, t.Path, lines); };
        // Suggestions while typing: the repo's classes and functions matching what's typed, after the file's own names;
        // after `module.`, an imported project module's top-level names.
        static string KindOf(RepoSymbol s) => s.Kind switch { SymbolKind.Class => "class", SymbolKind.Variable => "variable", _ => "function" };
        _fileCode.Names = async prefix =>
        {
            var symbols = await SymbolsAsync(_repo);
            return RepoSymbols.Find(symbols, prefix, max: 80).DistinctBy(s => s.Name).Take(40)
                .Select(s => (object)new { name = s.Name, kind = KindOf(s), path = s.Path }).ToList();
        };
        _fileCode.SqlSchema = async key => TabOf(key) is { } t && t.Path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
            && Runs.For(t.Repo).SqlFor(t.Path) is var (_, connection) && await SqlSchemaAsync(t.Repo, t.Path) is { } s
            ? SqlWire(s, connection.Engine)
            : null;
        _fileCode.ModuleNames = async files =>
        {
            var symbols = await SymbolsAsync(_repo);
            return RepoSymbols.ModuleNames(symbols, files).Select(s => (object)new { name = s.Name, kind = KindOf(s), path = s.Path }).ToList();
        };
        // Ctrl+click in an open file, as in the Diff tab: the name is looked up in the folder as it is, and a definition
        // or usage in another file opens in its tab at that line (a diff's base side looks nowhere).
        _fileCode.Place = left => Task.FromResult<CodePlace?>(left || _repo.Length == 0 ? null : new CodePlace(_repo, "", "the folder", _ => true));
        _fileCode.OpenFile += (path, line) =>
        {
            if (File.Exists(FullOf(path))) _ = OpenTabAsync(path, focus: true, line > 0 ? (line, 1, 0) : null);
            else Toast(_root, $"{RepoFileOps.NameOf(path)} isn't in the folder.", error: true);
        };
        FileHandlerHost.Changed += HandlersChanged;
    }

    private void HandlersChanged()
    {
        // A viewer installed or removed: the open files take it, the picked one now.
        foreach (var t in _repoTabs.Values.SelectMany(r => r.Tabs)) t.Loaded = false;
        if (_dirShown is { } on) _ = ShowTabAsync(on, null);
    }

    private void FileKeys(object sender, KeyRoutedEventArgs e)
    {
        if (!Down(VirtualKey.Control)) return;
        var t = _activeTab;
        switch (e.Key)
        {
            case VirtualKey.F when Down(VirtualKey.Shift): e.Handled = true; OpenFind(); break;
            case VirtualKey.F11: e.Handled = true; OpenFind(kind: FindKind.Bookmarks); break;
            case VirtualKey.S when t is { Diff: false }: e.Handled = true; SaveAny(t); break;
            case VirtualKey.F10 when t is { Runs: true } && Down(VirtualKey.Shift): e.Handled = true; t.Configs!.RunPicked(); break;
            case VirtualKey.W or VirtualKey.F4 when t is not null: e.Handled = true; _ = CloseTabAsync(t, ask: true); break;
            case VirtualKey.Tab or VirtualKey.PageDown: e.Handled = true; NextTab(Down(VirtualKey.Shift) ? -1 : +1); break;
            case VirtualKey.PageUp: e.Handled = true; NextTab(-1); break;
        }
    }

    private FileTab? TabOf(string key) => _repoTabs.Values.SelectMany(r => r.Tabs).FirstOrDefault(t => t.Key == key);

    // ---- The tab's element -------------------------------------------------------------------------------------------

    /// <summary>A tab's icon: the file's own, a diff's or run configurations' (tinted by <see cref="PaintTab"/>).</summary>
    private static FrameworkElement TabIcon(FileTab t) =>
        t.IsFile ? FileIcons.Icon(t.Path) : new FontIcon { Glyph = t.Runs ? RunConfigView.Glyph : t.Project is not null ? ProjectSettingsView.Glyph : t.Web is not null ? WebGlyph : "\uE8A0", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

    private void BuildTab(FileTab t)
    {
        var p = P;
        t.Icon = new Border { VerticalAlignment = VerticalAlignment.Center, Child = TabIcon(t) };
        t.Name = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 170 };
        t.Dot = new Ellipse { Width = 8, Height = 8, Fill = Theme.B(p.Text2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        t.Close = IconButton(new FontIcon { Glyph = "\uE711", FontSize = 9 }, "Close tab");
        t.Close.Width = t.Close.Height = 20;
        t.Close.CornerRadius = new CornerRadius(4);
        t.Close.Click += (_, _) => _ = CloseTabAsync(t, ask: true);
        t.RepoMark = BranchDropdown.Chip(MarkOf(t.Repo));
        (t.RepoMark.MinWidth, t.RepoMark.Height) = (24, 18);
        ShowRepoMark(t);
        var start = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center, Children = { t.RepoMark, t.Icon } };
        var grid = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        var end = new Grid { Children = { t.Dot, t.Close } };
        Grid.SetColumn(t.Name, 1);
        Grid.SetColumn(end, 2);
        grid.Children.Add(start);
        grid.Children.Add(t.Name);
        grid.Children.Add(end);
        t.Root = new Border
        {
            Height = 32,
            MinWidth = 96,
            Padding = new Thickness(10, 0, 6, 0),
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            Child = grid,
            Background = Theme.B(p.Card, 0),
        };
        AutomationProperties.SetName(t.Root, "Tab " + Name(t.Repo) + "/" + t.Path);
        ShowName(t);
        Hover(t.Root, () => { t.Hovered = true; PaintTab(t); }, () => { t.Hovered = false; PaintTab(t); });
        t.Root.Tapped += (_, _) => { if (_tabsHere.Tabs.Contains(t)) _ = ShowTabAsync(t, null); };
        Press(t.Root, () => _ = ShowTabAsync(t, null));
        t.Root.RightTapped += (_, e) =>
        {
            e.Handled = true;
            var menu = new MenuFlyout();
            FillTabMenu(menu, t, full: false);
            menu.ShowAt(t.Root, e.GetPosition(t.Root));
        };
        DragToReorder(t);
        PaintTab(t);
    }

    private void ShowRepoMark(FileTab t) => t.RepoMark.Visibility = _link is not null && t.Repo.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private static void ShowName(FileTab t) => t.Name.Text = t.Title ?? (t.Runs ? RepoFileOps.NameOf(t.Path) + " · Run" : t.Project is not null ? ProjectSettingsView.TabName : RepoFileOps.NameOf(t.Path));

    /// <summary>
    /// The picked tab joins the file below it (the page's colour, its name bright); × shows on it and on hover, ● while
    /// unsaved. The icon has its file type's colour, and the name its git status's (changed, new, renamed, in
    /// conflict), as the Files tree's status letters do; an unchanged file's name stays plain.
    /// </summary>
    private void PaintTab(FileTab t)
    {
        var p = P;
        var on = t == _tabsHere.Active;
        t.Root.Background = Theme.B(on ? p.Card : p.Card2, on || t.Hovered ? (byte)255 : (byte)0);
        // Its git status's colour; edits not saved yet count as changed already (as PyCharm's).
        var status = !t.IsFile ? "" : (t.Repo == _dirRepo ? FileAt(t.Path) : SideFolders.GetValueOrDefault(t.Repo)?.Files.FirstOrDefault(f => f.Path == t.Path))?.Status ?? "";
        if (status.Length == 0 && t.Dirty && t.IsFile) status = "M";
        t.Name.Foreground = Theme.B(status.Length > 0 ? ChangedFileRow.StatusColor(status) : on ? p.Text1 : p.Text2);
        t.Name.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        if (!t.IsFile && t.Icon.Child is FontIcon diff) diff.Foreground = Theme.B(on ? p.AccentText : p.Text3);
        var close = t.Hovered || (on && !t.Dirty);
        t.Close.Visibility = close ? Visibility.Visible : Visibility.Collapsed;
        t.Dot.Visibility = t.Dirty && !t.Hovered ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A tab dragged sideways moves among the others, as in a browser.</summary>
    private void DragToReorder(FileTab t)
    {
        double? from = null;
        var dragging = false;
        t.Root.PointerPressed += (_, e) =>
        {
            var pt = e.GetCurrentPoint(t.Root);
            if (pt.Properties.IsMiddleButtonPressed) { e.Handled = true; _ = CloseTabAsync(t, ask: true); return; }
            if (pt.Properties.IsLeftButtonPressed) from = e.GetCurrentPoint(_tabStrip).Position.X;
        };
        t.Root.PointerMoved += (_, e) =>
        {
            if (from is not { } start) return;
            var pt = e.GetCurrentPoint(_tabStrip);
            if (!pt.Properties.IsLeftButtonPressed) { from = null; return; }
            if (!dragging && Math.Abs(pt.Position.X - start) < 8) return;
            if (!dragging) { dragging = true; t.Root.CapturePointer(e.Pointer); }
            // Past the middle of a neighbour: swap with it.
            var tabs = _tabsHere.Tabs;
            var at = tabs.IndexOf(t);
            var x = pt.Position.X;
            var to = at;
            for (var i = 0; i < tabs.Count; i++)
            {
                if (i == at) continue;
                var left = tabs[i].Root.TransformToVisual(_tabStrip).TransformPoint(default).X;
                var mid = left + tabs[i].Root.ActualWidth / 2;
                if (i < at && x < mid) { to = i; break; }
                if (i > at && x > mid) to = i;
            }
            if (to == at) return;
            tabs.RemoveAt(at);
            tabs.Insert(to, t);
            _tabStrip.Children.Remove(t.Root);
            _tabStrip.Children.Insert(to, t.Root);
        };
        void End()
        {
            from = null;
            dragging = false;
        }
        t.Root.PointerReleased += (_, e) => { if (dragging) t.Root.ReleasePointerCapture(e.Pointer); End(); };
        t.Root.PointerCaptureLost += (_, _) => End();
        t.Root.PointerCanceled += (_, _) => End();
    }

    private void FillTabMenu(MenuFlyout menu, FileTab t, bool full)
    {
        menu.Items.Clear();
        if (t.Web is not null) { FillWebTabMenu(menu, t); return; }
        var tabs = _tabsHere.Tabs;
        var at = tabs.IndexOf(t);
        void Add(string text, string glyph, Action run, string? keys = null, bool enabled = true) => menu.Items.Add(MenuItem(text, glyph, run, keys, enabled));
        var repoTab = t.Project is not null; // Project settings: the repo itself, no file of it
        if (!t.Diff && !repoTab && t.Repo == _repo && RunLabel(t.Path) is not null)
        {
            AddRunItems(menu.Items, t.Path);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        if (t.IsFile && t.Formatter is { } formatter)
        {
            Add("Format", "\uE8E4", () => _fileCode.FormatDoc(t.Key), "Ctrl+Alt+L");
            if (full) Add(_wrapOn ? "Don't wrap lines" : "Wrap lines", "\uE751", ToggleWrap);
        }
        if (!t.Diff)
        {
            Add("Save", "\uE74E", () => SaveAny(t), "Ctrl+S", enabled: t.Dirty);
            if (tabs.Any(o => o.Dirty)) Add("Save all", "\uE74E", () => { foreach (var o in tabs.Where(o => o.Dirty).ToList()) SaveAny(o); });
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        Add("Close", "\uE711", () => _ = CloseTabAsync(t, ask: true), "Ctrl+W");
        Add("Close others", "\uE711", () => _ = CloseManyAsync(tabs.Where(o => o != t).ToList()), enabled: tabs.Count > 1);
        Add("Close to the right", "\uE711", () => _ = CloseManyAsync(tabs.Skip(at + 1).ToList()), enabled: at < tabs.Count - 1);
        Add("Close saved", "\uE711", () => _ = CloseManyAsync(tabs.Where(o => !o.Dirty).ToList()));
        Add("Close all", "\uE711", () => _ = CloseManyAsync(tabs.ToList()));
        menu.Items.Add(new MenuFlyoutSeparator());
        var full_ = RepoFileOps.Full(t.Repo, t.Path);
        Add("Copy path", "\uE71B", () => CopyText(full_));
        if (!repoTab)
        {
            Add("Copy relative path", "\uE71B", () => CopyText(t.Path));
            Add("Locate", "\uE81D", () => OnTab(t, () => Locate(t.Path, focus: true)));
        }
        if (!t.Diff && !repoTab) Add("Rename", "\uE8AC", () => OnTab(t, () => Rename(t.Path, t.Root))); // in its row in Files
        Add("Show in Explorer", "\uE838", () => Reveal(full_, select: true));
        if (full)
        {
            if (!repoTab) Add("Open with app", "\uE7AC", () => OpenWithApp(full_));
            if (AgentApps.CodeExe() is not null) Add("Open in VS Code", "\uE943", () => OpenInCode(full_, t.Cursor.Line));
        }
        if (t.IsFile && (t.Repo == _repo ? FileAt(t.Path) : SideFolders.GetValueOrDefault(t.Repo)?.Files.FirstOrDefault(f => f.Path == t.Path)) is { Status: "M" or "R" })
            Add("Show changes", "\uE8A0", () => OnTab(t, () => _ = ShowChangesAsync(t.Path)));
    }

    /// <summary>
    /// The user's Save (the ⋯ menu's Save and Save all, Ctrl+S outside the page): a file's as its Ctrl+S, formatted
    /// first with Format on save (the page sends its text); a page's (run configurations, Project settings) kept.
    /// </summary>
    private void SaveAny(FileTab t)
    {
        if (t.Page is { } page) page.Save();
        else if (t.IsFile) _fileCode.SaveDoc(t.Key, asKey: true);
    }

    // ---- Opening, showing, closing -----------------------------------------------------------------------------------

    /// <summary>
    /// Opens a file of the repo in a tab (or picks its tab), at a place in it if given (a search result). A .browser
    /// file opens its link in Crew's browser instead, unless <paramref name="edit"/> (its menu's Edit) or a place in it is given.
    /// </summary>
    private async Task OpenTabAsync(string rel, bool focus = false, (int Line, int Col, int Len)? at = null, bool edit = false)
    {
        if (_repo.Length == 0) return;
        if (!edit && at is null && Crew.Core.Browser.BrowserFile.Is(rel) && !OpenTabs(o => o.IsFile && o.Path == rel).Any())
        {
            await LaunchBrowserFileAsync(rel);
            return;
        }
        var t = OpenTabs(o => o.IsFile && o.Path == rel).FirstOrDefault();
        if (t is null)
        {
            t = new FileTab { Repo = _repo, Path = rel };
            AddTab(t);
        }
        await ShowTabAsync(t, at);
        if (focus && at is null) _fileCode.Root.Focus(FocusState.Programmatic);
    }

    /// <summary>A new tab goes after the picked one, as a browser's link does.</summary>
    private void AddTab(FileTab t)
    {
        BuildTab(t);
        var at = _tabsHere.Active is { } on ? _tabsHere.Tabs.IndexOf(on) + 1 : _tabsHere.Tabs.Count;
        _tabsHere.Tabs.Insert(at, t);
        _tabStrip.Children.Insert(at, t.Root);
    }

    /// <summary>Picks a tab: the cover shows, and its file is read again if it changed in the folder since.</summary>
    private async Task ShowTabAsync(FileTab t, (int Line, int Col, int Len)? at)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var doing = UiStalls.Doing("file open " + RepoFileOps.NameOf(t.Path));
        if (t.Repo != _repo && t.Repo.Length > 0 && _link?.Has(t.Repo) == true)
        {
            // Another of the linked project's: the page goes to it (at once; its read goes on behind), so what the tab
            // does (save, run, Ask Claude) is about its own repository.
            _ = InPartAsync(t.Repo, () => { });
            if (t.Repo != _repo || !_tabsHere.Tabs.Contains(t)) return;
        }
        _fileCode.ServeRepo(t.Repo.Length > 0 ? t.Repo : null);
        var was = _tabsHere.Active;
        _tabsHere.Active = t;
        PlaceChanged();
        CloseWorkDiff(); // a file picked: it shows, not the changes
        if (at is null && t.Resume is { } resume) (at, t.Resume) = ((resume.Line, resume.Col, 0), null);
        if (was is not null && was != t) PaintTab(was);
        PaintTab(t);
        ShowFoot(); // this file's at once, not the last one's until this one is read
        if (FilesShown) _fileView.Visibility = Visibility.Visible;
        t.Root.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        if (t.Root.ActualWidth == 0) // just put in the strip: once it has its place
            _root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (_tabsHere.Active == t) t.Root.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false }); });
        if (was != t) ShowAskContext();
        if (_follow && !t.Diff) Locate(t.Path, focus: false);
        _runsHost.Visibility = t.Page is not null ? Visibility.Visible : Visibility.Collapsed;
        _offerBar.Visibility = Visibility.Collapsed; // shown again once the file is read, when it applies
        if (t.Page is { } page)
        {
            _fileNote.Visibility = Visibility.Collapsed;
            _fileCode.Root.Visibility = Visibility.Collapsed;
            _runsHost.Child = t.PageRoot;
            LogPageWidths(body: _runsHost.Parent as FrameworkElement, t.PageRoot);
            page.Shown();
            ShowActions();
            ShowFoot();
            return;
        }
        _runsHost.Child = null;
        if (t.Diff)
        {
            _fileNote.Visibility = Visibility.Collapsed;
            _fileCode.Root.Visibility = Visibility.Visible;
            if (t.Sides is { } s) _fileCode.Show(t.Conflict is null ? t.Path : t.Key, s.Left, s.Right, s.Old, s.New, whole: false, [], conflict: t.Conflict?.Invoke());
            ShowActions();
            ShowFoot();
            return;
        }
        var before = watch.Elapsed.TotalMilliseconds;
        var read = await LoadTabAsync(t, at);
        // Crew's side of a file showing: the UI work before the read, the read (off the UI thread), and after it.
        var total = watch.Elapsed.TotalMilliseconds;
        if (total >= 50)
            Log.Write($"timing: file open {RepoFileOps.NameOf(t.Path)} ({SizeText(t.Size)}): ui {before:0} ms, read {read:0} ms, "
                + $"ui after {total - before - read:0} ms");
    }

    /// <summary>
    /// Reads the tab's file (unless it's unchanged in the folder since it was read) and shows it: in the code view, its
    /// viewer, or a note with what can be done (install a viewer, open it in its app).
    /// </summary>
    /// <returns>How long the read took (0 when the file was already read).</returns>
    private async Task<double> LoadTabAsync(FileTab t, (int Line, int Col, int Len)? at)
    {
        var readMs = 0d;
        var full = RepoFileOps.Full(t.Repo, t.Path);
        var stamp = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : default;
        if (!t.Loaded || (stamp != t.Stamp && !t.Dirty))
        {
            FileText read;
            var readWatch = System.Diagnostics.Stopwatch.StartNew();
            try { read = await Task.Run(() => RepoFiles.Read(full)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { read = new FileText(null, "Couldn't read this file: " + First(ex.Message), null, false, 0); }
            readMs = readWatch.Elapsed.TotalMilliseconds;
            if (_tabsHere.Active != t) { t.Loaded = false; return readMs; } // another tab was picked meanwhile: read again when it shows
            var first = !t.Loaded;
            t.Viewer = FileHandlerHost.ViewerFor(t.Path);
            (t.Text, t.Note, t.Size, t.Stamp, t.Loaded) = (read.Text, read.Note, read.Size, stamp, true);
            t.Encoding = read.Encoding ?? t.Encoding;
            if (first || t.Text is null)
                t.View = t.Viewer is not { } v ? "code"
                    : t.Text is null ? "preview"
                    : _viewPick.TryGetValue(System.IO.Path.GetExtension(t.Path), out var picked) ? picked
                    : v.Preview ? "preview" : "code";
            // Editor only for a viewer that has one (it may have been picked for another file of the type, or the
            // viewer changed since).
            if (t.View == "editor" && (t.Viewer?.Editor is null || t.Text is null)) t.View = t.Viewer is null ? "code" : "preview";
            if (t.Viewer is not null || t.Text is not null)
            {
                _fileCode.OpenDoc(t.Key, t.Text, readOnly: false, t.View, ViewerOf(t), FileOf(t), Reveal(at), Bookmarks.Lines(t.Repo, t.Path));
                if (first && t.Text is not null) _ = ReadToolsAsync(t);
            }
        }
        else if (t.Viewer is not null || t.Text is not null) _fileCode.ShowDoc(t.Key, t.View, Reveal(at));
        var shows = t.Viewer is not null || t.Text is not null;
        _fileCode.Root.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        _fileNote.Visibility = shows ? Visibility.Collapsed : Visibility.Visible;
        if (!shows) ShowNote(t);
        ShowOffer(t);
        ShowActions();
        ShowFoot();
        return readMs;
    }

    // ---- A viewer offered ---------------------------------------------------------------------------------------------

    private static readonly ViewerOffers Offers = new(System.IO.Path.Combine(Crew.App.Services.Paths.LocalState, "viewer-offers.txt"));
    private readonly Border _offerBar = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _offerTitle = new(), _offerText = new();
    private FileHandler? _offered;

    /// <summary>
    /// The bar above the code for a file a Marketplace viewer could show but none installed does (a .tsx before React
    /// preview): Install, or Not now. Either answer hides it for that viewer for good (<see cref="ViewerOffers"/>).
    /// </summary>
    private void BuildOfferBar()
    {
        var p = P;
        _offerTitle.FontSize = 13;
        _offerTitle.FontWeight = FontWeights.SemiBold;
        _offerTitle.Foreground = Theme.B(p.Text1);
        _offerTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _offerText.FontSize = 12;
        _offerText.Foreground = Theme.B(p.Text2);
        _offerText.TextTrimming = TextTrimming.CharacterEllipsis;
        var install = CrewButton("\uE896", "Install", primary: true);
        install.Click += (_, _) =>
        {
            if (_offered is not { } offer) return;
            Offers.Answer(offer.Slug);
            _offerBar.Visibility = Visibility.Collapsed;
            try { FileHandlerHost.Install(offer); } // the open files take it (HandlersChanged)
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Toast(_root, "Couldn't install it: " + First(ex.Message), error: true); }
        };
        var later = CrewButton("", "Not now");
        later.Click += (_, _) =>
        {
            if (_offered is { } offer) Offers.Answer(offer.Slug);
            _offerBar.Visibility = Visibility.Collapsed;
        };
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _offerTitle, _offerText } };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = "\uE890", FontSize = 16, Foreground = Theme.B(p.InfoText), VerticalAlignment = VerticalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { install, later } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(buttons, 2);
        row.Children.Add(icon);
        row.Children.Add(words);
        row.Children.Add(buttons);
        _offerBar.Margin = new Thickness(8, 8, 8, 0);
        _offerBar.Padding = new Thickness(14, 8, 8, 8);
        _offerBar.CornerRadius = new CornerRadius(8);
        _offerBar.BorderThickness = new Thickness(1);
        _offerBar.BorderBrush = Theme.B(p.Border);
        _offerBar.Background = Theme.B(p.Card2);
        _offerBar.Child = row;
    }

    /// <summary>Shows the bar for a file read as text that a gallery viewer, not installed and not yet answered, could show.</summary>
    private void ShowOffer(FileTab t)
    {
        _offered = t is { Diff: false, Text: not null, Viewer: null } ? Offers.For(t.Path, FileHandlerHost.Gallery(), FileHandlerHost.Installed) : null;
        if (_offered is { } offer)
        {
            _offerTitle.Text = $"{offer.Name} can show this file as it looks";
            _offerText.Text = offer.Description;
        }
        _offerBar.Visibility = _offered is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static object? Reveal((int Line, int Col, int Len)? at) => at is { } a ? new { line = a.Line, col = a.Col, len = a.Len } : null;

    private static object? ViewerOf(FileTab t) => t.Viewer is { } v
        ? new { slug = v.Slug, binary = v.Binary, editor = v.Editor, database = v.Database, commands = v.Commands?.Select(c => new { id = c.Id, label = c.Label }) }
        : null;

    /// <summary>
    /// Where a viewer reads the file and what's beside it (https://repo.crew/…); the Crew user's name (a comment's
    /// author); whether the viewer may write (its meta.json declares "writes": <see cref="ViewerWrites.CanWrite"/>; which
    /// write is checked again on each, in <see cref="ViewerRequestsIn"/>), and that Ask Claude takes its requests.
    /// </summary>
    private object FileOf(FileTab t)
    {
        static string Url(string rel) => "https://repo.crew/" + string.Join("/", rel.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        var folder = RepoFileOps.Parent(t.Path);
        return new { path = t.Path, url = Url(t.Path), @base = Url(folder).TrimEnd('/') + "/", size = t.Size, user = ViewerUser(), write = ViewerWrites.CanWrite(t.Viewer), ask = true };
    }

    /// <summary>A file nothing here shows (binary, too big, gone): why, and what can be done.</summary>
    private void ShowNote(FileTab t)
    {
        var p = P;
        _fileNote.Children.Clear();
        _fileNote.Children.Add(new FontIcon { Glyph = FileIcons.Glyph(t.Path), FontSize = 40, Foreground = Theme.B(p.Text3), HorizontalAlignment = HorizontalAlignment.Center });
        _fileNote.Children.Add(new TextBlock { Text = RepoFileOps.NameOf(t.Path), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        _fileNote.Children.Add(new TextBlock { Text = t.Note ?? "Nothing here shows this file.", FontSize = 13, Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var full = RepoFileOps.Full(t.Repo, t.Path);
        if (File.Exists(full))
        {
            if (FileHandlerHost.GalleryViewerFor(t.Path) is { } offer && !FileHandlerHost.IsInstalled(offer.Slug))
            {
                var install = CrewButton("\uE896", "Install " + offer.Name, primary: true);
                install.Click += (_, _) =>
                {
                    try { FileHandlerHost.Install(offer); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Toast(_root, "Couldn't install it: " + First(ex.Message), error: true); }
                };
                buttons.Children.Add(install);
            }
            else
            {
                var market = CrewButton("\uE719", "Marketplace");
                market.Click += (_, _) => App.OpenWidgetStore();
                buttons.Children.Add(market);
            }
            var app = CrewButton("\uE7AC", "Open in app");
            app.Click += (_, _) => OpenWithApp(full);
            buttons.Children.Add(app);
        }
        _fileNote.Children.Add(buttons);
    }

    private void SetView(FileTab t, string view)
    {
        t.View = view;
        _fileCode.ShowDoc(t.Key, view);
        ShowActions();
        ShowFoot();
    }

    /// <summary>
    /// The strip's actions for the picked tab: Preview/Code only for a file with a viewer and text, and Editor when its
    /// viewer has one; for code, Format when it has a formatter (Ctrl+Alt+L), else Wrap lines (then in ⋯ for a
    /// formatted one).
    /// </summary>
    private void ShowActions()
    {
        var t = _activeTab;
        var both = t is { Diff: false, Viewer: not null, Text: not null };
        _viewSwitch.Root.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        if (both)
        {
            _viewSwitch.SetShown(2, t!.Viewer!.Editor is not null);
            _viewSwitch.Select(Math.Max(0, Array.IndexOf(Views, t.View)));
        }
        var code = t is { Diff: false, Text: not null } && (t.Viewer is null || t.View == "code");
        // Switching Preview · Code · Editor keeps the button's room (unseen, not clickable): the strip keeps its width
        // and the tabs beside it don't slide.
        _wrapButton.Visibility = code || both ? Visibility.Visible : Visibility.Collapsed;
        _wrapButton.Opacity = code ? 1 : 0;
        _wrapButton.IsHitTestVisible = _wrapButton.IsTabStop = code;
        var format = code && t!.Formatter is not null;
        if (!format)
        {
            ShowWrap(_wrapButton, _wrapOn);
            return;
        }
        AutomationProperties.SetName(_wrapButton, $"Format with {t!.Formatter!.Name} · Ctrl+Alt+L");
        if (_wrapButton.Content is FontIcon icon)
        {
            icon.Glyph = "\uE8E4";
            icon.Foreground = Theme.B(P.Text2);
        }
    }

    /// <summary>Wrap lines on or off, for every file (the strip's button for a file with no formatter, or ⋯).</summary>
    private void ToggleWrap()
    {
        _wrapOn = !_wrapOn;
        _fileCode.WrapDocs(_wrapOn);
        ShowActions();
    }

    /// <summary>
    /// What a file can do besides being edited, read once when its tab first loads: a formatter (the strip's Format,
    /// Ctrl+Alt+L) and a way to run it. The page's right-click menu offers them.
    /// </summary>
    private async Task ReadToolsAsync(FileTab t)
    {
        // Project files are read with ReadIfThere: one that can't be read (no access, locked) counts as absent, so the
        // tab still gets its tools.
        var (repo, path, prefer) = (t.Repo, t.Path, ProjectOf(t.Repo).Formatter);
        var formatter = await Task.Run(() => FormatterFor(repo, path, prefer));
        if (t.Path != path) return; // renamed meanwhile: its new name is read when it loads
        t.Formatter = formatter;
        // .editorconfig: the editor's indent, ruler and what a save tidies; a file with nothing in it yet is saved in
        // the charset it asks for (one with text keeps the encoding it was read in).
        var rules = await Task.Run(() => EditorConfig.For(repo, path, ReadIfThere));
        if (t.Path != path) return;
        if (!rules.IsEmpty)
        {
            _fileCode.DocRules(t.Key, new
            {
                indentStyle = rules.IndentStyle, indentSize = rules.IndentSize, tabWidth = rules.TabWidth, endOfLine = rules.EndOfLine,
                trimTrailingWhitespace = rules.TrimTrailingWhitespace, insertFinalNewline = rules.InsertFinalNewline, maxLineLength = rules.MaxLineLength,
            });
            if (t.Size == 0 && EditorConfig.EncodingOf(rules.Charset) is { } charset) t.Encoding = charset;
        }
        ShowRunTools(t);
        if (t == _activeTab) ShowActions();
    }

    /// <summary>The foot: where the file is; the cursor, language, encoding and line endings (or the viewer and size).</summary>
    /// <summary>
    /// Logs, once after it's laid out, the widths from the files view down to a page tab's deepest wide element: what
    /// cut a run configuration's form at the right wasn't found by reading the code.
    /// </summary>
    private static void LogPageWidths(FrameworkElement? body, FrameworkElement? page)
    {
        if (body is null || page is null) return;
        void Once(object? s, object e)
        {
            page.LayoutUpdated -= Once;
            Write("first");
            var later = page.DispatcherQueue.CreateTimer();
            later.Interval = TimeSpan.FromSeconds(2);
            later.IsRepeating = false;
            later.Tick += (_, _) => { later.Stop(); if (page.XamlRoot is not null) Write("later"); };
            later.Start();
        }
        void Write(string when)
        {
            var line = new List<string> { when };
            for (DependencyObject? d = body; d is FrameworkElement f && line.Count < 6; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
                line.Insert(0, $"{f.GetType().Name} {f.ActualWidth:0}/{f.DesiredSize.Width:0}");
            void Down(FrameworkElement f, int depth)
            {
                var x = f.TransformToVisual(page).TransformPoint(default).X;
                line.Add($"{new string('>', depth)}{f.GetType().Name} {f.ActualWidth:0}/{f.DesiredSize.Width:0}@{x:0}");
                if (depth >= 9) return;
                var n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(f);
                for (var i = 0; i < n; i++)
                    if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(f, i) is FrameworkElement c && c.Visibility == Visibility.Visible
                        && c.DesiredSize.Width > 300) Down(c, depth + 1);
            }
            Down(page, 1);
            Crew.App.Services.Log.Write("layout: page tab widths (actual/desired) " + string.Join(" | ", line));
        }
        page.LayoutUpdated += Once;
    }

    private void ShowFoot()
    {
        _footInfo.Foreground = Theme.B(P.Text2);
        if (_activeTab is not { } t) { _footPath.Text = _footInfo.Text = ""; return; }
        if (t.Web is { } web) { _footPath.Text = web.Page.Core?.Source ?? web.Page.Start ?? ""; _footInfo.Text = "Crew's browser · " + web.Page.Id; return; }
        _footPath.Text = Name(t.Repo) + "/" + t.Path;
        if (t.Diff && t.Sides is { } s) { _footInfo.Text = $"{s.Left}  ↔  {s.Right}"; return; }
        if (t.Page is not null) { _footInfo.Text = t.Dirty ? "Unsaved" : ""; return; }
        var parts = new List<string>();
        if (t.Text is not null && (t.Viewer is null || t.View == "code"))
        {
            if (t.Cursor.Line > 0) parts.Add($"Ln {t.Cursor.Line}, Col {t.Cursor.Col}");
            if (t.Cursor.Lang.Length > 0) parts.Add(t.Cursor.Lang);
            if (t.Encoding is { } e) parts.Add(RepoFiles.EncodingName(e));
            if (t.Cursor.Eol.Length > 0) parts.Add(t.Cursor.Eol);
        }
        else
        {
            if (t is { Viewer.Component: true, Preview: { } said })
            {
                parts.Add(said.Text);
                if (said.Warn) _footInfo.Foreground = Theme.B(P.WarningText);
            }
            else
            {
                if (t.Viewer is { } v) parts.Add(v.Name);
                if (t.Size > 0) parts.Add(SizeText(t.Size));
            }
        }
        if (t.Dirty) parts.Add("Unsaved");
        _footInfo.Text = string.Join("\u2003\u2003", parts); // two em spaces between them
    }

    private static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.#} MB",
    };

    private void NextTab(int by)
    {
        var tabs = _tabsHere.Tabs;
        if (tabs.Count < 2 || _activeTab is not { } t) return;
        var at = (tabs.IndexOf(t) + by + tabs.Count) % tabs.Count;
        _ = ShowTabAsync(tabs[at], null);
    }

    /// <summary>
    /// Closes a tab. Unsaved edits are saved first (as auto-save would); only when that fails does it ask (a file: Save,
    /// Don't save, Cancel; run configurations: in their header). False when it stays.
    /// </summary>
    private async Task<bool> CloseTabAsync(FileTab t, bool ask)
    {
        if (t.Page is { } page)
        {
            // A page (run configurations, Project settings) is saved as the tab closes; when that fails it stays, saying
            // why in its header, with Discard (closes it without them) and Cancel.
            if (ask && !page.SaveOnClose(() => _ = CloseTabAsync(t, ask: false)))
            {
                if (_tabsHere.Active != t) await ShowTabAsync(t, null);
                return false;
            }
        }
        else if (ask && t.Dirty && !await SaveTabAsync(t))
        {
            if (_tabsHere.Active != t) await ShowTabAsync(t, null);
            var answer = await ChoiceAsync(_root.XamlRoot, $"Save changes to {RepoFileOps.NameOf(t.Path)}?", "Your changes are lost if you don't save them.", "Save", "Don't save", "Cancel");
            if (answer == ContentDialogResult.None) return false;
            if (answer == ContentDialogResult.Primary && !await SaveTabAsync(t)) return false;
        }
        var list = _repoTabs.Values.FirstOrDefault(r => r.Tabs.Contains(t));
        if (list is null) return true;
        var at = list.Tabs.IndexOf(t);
        list.Tabs.RemoveAt(at);
        if (list == _tabsHere) _tabStrip.Children.Remove(t.Root);
        if (t.IsFile) _fileCode.CloseDoc(t.Key);
        t.Page?.Closed();
        (_, _) = (_blamed.Remove(t.Key), _blames.Remove(t.Key));
        PlaceChanged();
        if (list.Active == t)
        {
            list.Active = null;
            if (list == _tabsHere)
            {
                if (list.Tabs.Count > 0) await ShowTabAsync(list.Tabs[Math.Min(at, list.Tabs.Count - 1)], null);
                else
                {
                    _fileView.Visibility = Visibility.Collapsed;
                    ShowAskContext();
                }
            }
        }
        return true;
    }

    private async Task CloseManyAsync(IReadOnlyList<FileTab> tabs)
    {
        foreach (var t in tabs)
            if (!await CloseTabAsync(t, ask: true)) return; // Cancel stops the rest
    }

    /// <summary>A file moved or renamed while open: its tab and its page follow it.</summary>
    private void RetitleTab(FileTab t, string rel)
    {
        var from = t.Key;
        t.Path = rel;
        if (t.IsFile) _fileCode.RenameDoc(from, t.Key, FileOf(t));
        t.Configs?.Moved(rel);
        t.Icon.Child = TabIcon(t);
        AutomationProperties.SetName(t.Root, "Tab " + Name(t.Repo) + "/" + rel);
        ShowName(t);
        t.Loaded = false; // its viewer and address may differ now
        if (_dirShown == t) _ = ShowTabAsync(t, null);
    }

    /// <summary>Leaving Files hides the open files (kept with their repo); coming back shows them.</summary>
    private void ShowFileCover(bool files)
    {
        var show = files && _tabsHere.Tabs.Count > 0;
        if (show == (_fileView.Visibility == Visibility.Visible)) return;
        _fileView.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && _tabsHere.Active is { } t) _ = ShowTabAsync(t, null);
        ShowAskContext();
    }

    /// <summary>
    /// Another repo: its own tabs show (the others are kept for when it's back). In a linked project the strip is one
    /// for all its repositories, and stays as it is.
    /// </summary>
    private void SwitchTabsTo(string repo)
    {
        WatchFolder(repo);
        var tabs = TabsFor(repo);
        var same = tabs == _tabsHere;
        if (same && _tabStrip.Children.SequenceEqual(tabs.Tabs.Select(t => (UIElement)t.Root))) return;
        _tabsHere = tabs;
        _tabStrip.Children.Clear();
        foreach (var t in tabs.Tabs)
        {
            ShowRepoMark(t);
            PaintTab(t); // it may have been in front in the list it came from
            _tabStrip.Children.Add(t.Root);
        }
        if (same && _fileView.Visibility == Visibility.Visible && tabs.Active is not null) return; // tabs joined or left it: what's in front stays
        _fileCode.ServeRepo(repo.Length > 0 ? repo : null);
        _fileView.Visibility = Visibility.Collapsed;
        if (FilesShown && tabs.Active is { } on)
        {
            if (on.Repo == repo) _ = ShowTabAsync(on, null);
            else _root.DispatcherQueue.TryEnqueue(() => { if (_tabsHere == tabs && tabs.Active == on && FilesShown) _ = ShowTabAsync(on, null); }); // once this repo is open
        }
        ShowFoot();
    }

    /// <summary>The repos whose tabs were brought back this run (as Crew last left them).</summary>
    private readonly HashSet<string> _restored = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The list the repo's tabs are in now: the linked project's (which takes in what its repositories had open on their own), or its own.</summary>
    private RepoTabs TabsFor(string repo)
    {
        RepoTabs? Own(string r)
        {
            if (_repoTabs.Remove(r, out var own)) return own;
            return _restored.Add(r) ? RestoreTabs(r) : null; // first time this run: as left
        }
        if (_link is { } link && link.Has(repo))
        {
            if (!_repoTabs.TryGetValue(link.Tag, out var shared)) _repoTabs[link.Tag] = shared = new RepoTabs();
            shared.Repos = link.Repos.ToList();
            foreach (var r in link.Repos)
            {
                if (Own(r) is not { } own) continue;
                shared.Tabs.AddRange(own.Tabs);
                if (own.Active is { } front && (shared.Active is null || r == repo)) shared.Active = front;
            }
            return shared;
        }
        if (_repoTabs.TryGetValue(repo, out var tabs)) return tabs;
        tabs = Own(repo) ?? new RepoTabs();
        tabs.Repos = [repo];
        foreach (var list in _repoTabs.Values.Where(l => l.Tabs.Any(t => t.Repo == repo)))
        {
            // On its own now: its tabs leave the linked project's.
            var mine = list.Tabs.Where(t => t.Repo == repo).ToList();
            list.Tabs.RemoveAll(mine.Contains);
            tabs.Tabs.AddRange(mine);
            if (list.Active is { } was && mine.Contains(was)) (tabs.Active, list.Active) = (was, list.Tabs.FirstOrDefault());
        }
        tabs.Active ??= tabs.Tabs.FirstOrDefault();
        return _repoTabs[repo] = tabs;
    }

    /// <summary>The list that holds a repo's tabs, when it has been open this run.</summary>
    private RepoTabs? ListOf(string repo) => _repoTabs.TryGetValue(repo, out var own) ? own : _repoTabs.Values.FirstOrDefault(l => l.Repos.Contains(repo));

    /// <summary>The folder was read again: the picked tab takes in a change there (never over unsaved edits).</summary>
    private async Task RefreshTabAsync(FileTab t)
    {
        if (_dirShown != t || !t.IsFile) return;
        var full = RepoFileOps.Full(t.Repo, t.Path);
        var stamp = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : default;
        if (t.Loaded && stamp == t.Stamp) return;
        if (t.Dirty) return; // its edits win; saving asks before writing over the folder's change
        await LoadTabAsync(t, null);
    }

    // ---- Saving -----------------------------------------------------------------------------------------------------

    /// <summary>Asks the page for the tab's text and waits until it's written (false: it wasn't).</summary>
    private async Task<bool> SaveTabAsync(FileTab t)
    {
        if (!t.Dirty) return true;
        if (t.Page is { } page) return page.Save();
        var done = new TaskCompletionSource<bool>();
        _saves[t.Key] = done;
        _fileCode.SaveDoc(t.Key);
        var first = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        _saves.Remove(t.Key);
        return first == done.Task && done.Task.Result;
    }

    /// <summary>
    /// Writes a file the page sent (auto-save a second after the last edit, Ctrl+S, Save): in the encoding it was read
    /// in. If it changed in the folder since it was read, asks before writing over that. Not written: the page holds
    /// auto-save for it until Ctrl+S.
    /// </summary>
    private async Task SaveAsync(string key, string text)
    {
        var ok = false;
        try
        {
            if (TabOf(key) is not { } t) return;
            var full = RepoFileOps.Full(t.Repo, t.Path);
            if (File.Exists(full) && File.GetLastWriteTimeUtc(full) != t.Stamp)
            {
                string? disk = null;
                try { disk = (await Task.Run(() => RepoFiles.Read(full))).Text; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (disk != t.Text && !await ConfirmAsync(_root.XamlRoot, $"{RepoFileOps.NameOf(t.Path)} changed", "It was changed outside Crew since it was opened here. Save yours over it?", "Save", "Cancel"))
                    return;
            }
            try
            {
                var encoding = t.Encoding ?? new UTF8Encoding(false);
                await Task.Run(() => RepoFiles.Save(full, text, encoding));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Toast(_root, $"Couldn't save {RepoFileOps.NameOf(t.Path)}: {First(ex.Message)}", error: true);
                return;
            }
            (t.Text, t.Stamp, t.Size, t.Loaded) = (text, File.GetLastWriteTimeUtc(full), new FileInfo(full).Length, true);
            _fileCode.SavedDoc(key, text);
            ok = true;
            if (t.Repo == _repo) _ = LoadDirAsync(); // its status letter
            if (_blamed.Contains(key)) _ = BlameAsync(t, quiet: true); // its annotations, as git now reads them
        }
        finally
        {
            if (!ok) _fileCode.SaveFailed(key);
            if (_saves.TryGetValue(key, out var waiting)) waiting.TrySetResult(ok);
        }
    }

    /// <summary>Files being formatted (Ctrl+Alt+L): a second press while the formatter runs does nothing.</summary>
    private readonly HashSet<string> _formatting = [];

    /// <summary>Files whose Format on save failed and said so: quiet on the next saves until one formats again.</summary>
    private readonly HashSet<string> _formatFailedOnSave = new(StringComparer.Ordinal);

    /// <summary>
    /// Ctrl+Alt+L: formats the file with its language's standard tool and the project's own settings (black or ruff
    /// for Python, Prettier for web files, rustfmt, gofmt; the one Project settings picks first), run in the repo's
    /// folder; the page applies the result as one undoable edit. A formatter that has to be fetched first (uvx, npx)
    /// says so. <paramref name="lines"/>: the selection Format was asked for ([first, last], null for the whole file),
    /// sent back with the text so only its changes apply. <paramref name="save"/>: Ctrl+S with Format on save; the page
    /// saves once answered, so it always is (with the text as it was when it couldn't be formatted), and a failure there
    /// says so once per file, not at every Ctrl+S while the code doesn't parse. <paramref name="imports"/>: Ctrl+Alt+O,
    /// Optimize Imports (ruff's import fixes, or isort), applied the same way to the whole file. Every request is
    /// answered (the page formats one at a time).
    /// </summary>
    private async Task FormatAsync(string key, string text, int version, int[]? lines, bool save = false, bool imports = false)
    {
        if (TabOf(key) is not { } t || !_formatting.Add(key))
        {
            _fileCode.Formatted(key, save ? text : null, version, lines: null, save);
            return;
        }
        var name = RepoFileOps.NameOf(t.Path);
        var answer = text; // a save's: saved either way
        string? apply = null; // Ctrl+Alt+L's: the text to put in
        void Failed(string message)
        {
            if (!save) Toast(_root, message, error: true);
            else if (_formatFailedOnSave.Add(key)) Toast(_root, $"Saved {name} unformatted · {message}"); // once, until it formats again
        }
        try
        {
            var (repo, path, prefer) = (t.Repo, t.Path, ProjectOf(t.Repo).Formatter);
            var formatter = await Task.Run(() => imports
                ? CodeFormat.Imports(repo, path, File.Exists, CodeFormat.OnPath, ReadIfThere)
                : FormatterFor(repo, path, prefer));
            if (formatter is null)
            {
                if (!save) Toast(_root, imports ? "Optimize Imports needs ruff or isort" : $"No formatter for {System.IO.Path.GetExtension(t.Path)} files", error: true);
                return;
            }
            if (formatter.Downloads) Toast(_root, $"Getting {formatter.Name} (first time only)…");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (ok, done, error) = await Task.Run(() => CodeFormat.RunAsync(formatter, text, t.Repo, CancellationToken.None));
            Log.Write($"timing: {formatter.Name} {(imports ? "sorted the imports of" : "formatted")} {t.Path} in {watch.ElapsedMilliseconds} ms ({(ok ? "ok" : First(error))}){(save ? " on save" : "")}");
            if (!ok)
            {
                Failed($"{formatter.Name}: {First(error)}");
                return;
            }
            if (save)
            {
                answer = done;
                _formatFailedOnSave.Remove(key);
            }
            else if (done == text) Toast(_root, imports ? $"{name}'s imports are in order" : $"{name} is already formatted");
            else apply = done;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"git files: couldn't format {t.Path}: {First(ex.Message)}");
            Failed($"Couldn't format {name}: {First(ex.Message)}");
        }
        finally
        {
            _formatting.Remove(key);
            _fileCode.Formatted(key, save ? answer : apply, version, imports ? null : lines, save); // a save: then the page saves it
        }
    }

    // ---- Git blame (F10) ----------------------------------------------------------------------------------------------

    /// <summary>The open files annotated with git blame (by key): read again each time one is saved.</summary>
    private readonly HashSet<string> _blamed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Blame> _blames = new(StringComparer.Ordinal);

    /// <summary>
    /// Who last changed each line of the file, beside its line numbers (the file is saved first, so its lines are the
    /// ones git reads). <paramref name="quiet"/>: read again after a save, saying nothing.
    /// </summary>
    private async Task BlameAsync(FileTab t, bool quiet)
    {
        if (!quiet && t.Dirty && !await SaveTabAsync(t)) { Toast(_root, "Save the file first: git blame reads it from the folder.", error: true); return; }
        var (repo, path, key) = (t.Repo, t.Path, t.Key);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var blame = await Task.Run(() => _git.BlameAsync(repo, path, CancellationToken.None));
            if (TabOf(key) is null || (quiet && !_blamed.Contains(key))) return;
            if (!quiet && blame.Commits.Count == 0)
            {
                Toast(_root, $"{RepoFileOps.NameOf(path)} isn't committed yet: no history to show.");
                return;
            }
            _blamed.Add(key);
            _blames[key] = blame;
            _fileCode.ShowBlame(key, new
            {
                lines = blame.Lines,
                commits = blame.Commits.ToDictionary(c => c.Key, c => new { author = c.Value.Author, time = c.Value.When.ToUnixTimeMilliseconds(), summary = c.Value.Summary }),
            });
            Log.Write($"timing: git blame {path}: {blame.Lines.Count} lines in {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            if (!quiet) Toast(_root, "Couldn't read git blame: " + First(ex.Message), error: true);
        }
    }

    /// <summary>A blamed line's card: Copy hash, or Show commit (what it changed in this file, in a tab of its own).</summary>
    private async Task BlameCommitAsync(FileTab t, string hash, string action)
    {
        if (action == "copy") { CopyText(hash); Toast(_root, "Copied " + hash[..Math.Min(8, hash.Length)]); return; }
        if (!_blames.TryGetValue(t.Key, out var blame) || !blame.Commits.TryGetValue(hash, out var c)) return;
        var repo = t.Repo;
        try
        {
            var (old, now) = await Task.Run(async () => (
                c.Previous is { } prev ? await _git.AtAsync(repo, prev, c.PreviousPath ?? c.Path, CancellationToken.None) : null,
                await _git.AtAsync(repo, c.Hash, c.Path, CancellationToken.None)));
            if (repo != _repo) return;
            var shortHash = c.Hash[..8];
            OpenDiff($"commit:{c.Hash}:{c.Path}", t.Path, $"{RepoFileOps.NameOf(c.Path)} · {shortHash}",
                (c.Previous is { } p ? p[..8] : "Before", $"{shortHash} · {c.Summary}", old ?? "", now ?? ""));
        }
        catch (Exception ex) when (ex is GitException or IOException)
        {
            Toast(_root, "Couldn't read the commit: " + First(ex.Message), error: true);
        }
    }

    // ---- Diffs, Ask Claude -------------------------------------------------------------------------------------------

    /// <summary>The file's changes since the last commit, in a tab of their own.</summary>
    private async Task ShowChangesAsync(string rel)
    {
        var repo = _repo;
        try
        {
            var head = await Task.Run(() => _git.AtHeadAsync(repo, rel, CancellationToken.None));
            var now = await Task.Run(() => RepoFiles.Read(RepoFileOps.Full(repo, rel)));
            if (repo != _repo) return;
            if (now.Text is null) { Toast(_root, now.Note ?? "This file can't be compared.", error: true); return; }
            OpenDiff("changes:" + rel, rel, RepoFileOps.NameOf(rel) + " · changes", ("Last commit", "Working copy", head ?? "", now.Text));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitException)
        {
            Toast(_root, "Couldn't read the changes: " + First(ex.Message), error: true);
        }
    }

    /// <summary>Two files side by side; the left one can be another repository's (<paramref name="leftRepo"/>).</summary>
    private async Task CompareAsync(string left, string right, string? leftRepo = null)
    {
        var repo = _repo;
        var a = await Task.Run(() => RepoFiles.Read(RepoFileOps.Full(leftRepo ?? repo, left)));
        var b = await Task.Run(() => RepoFiles.Read(RepoFileOps.Full(repo, right)));
        if (repo != _repo) return;
        if (a.Text is null || b.Text is null) { Toast(_root, "Only text files can be compared.", error: true); return; }
        _compareWith = null;
        var from = leftRepo is null || leftRepo == repo ? "" : Name(leftRepo) + "/";
        OpenDiff($"compare:{from}{left}|{right}", right, $"{from}{RepoFileOps.NameOf(left)} ↔ {RepoFileOps.NameOf(right)}", (from + left, right, a.Text, b.Text));
    }

    private void OpenDiff(string key, string rel, string title, (string Left, string Right, string Old, string New) sides, Func<object?>? conflict = null)
    {
        // The tab sits beside Files: from Branches or PRs (Resolve's card, a commit's file) Files comes forward too.
        if (!FilesShown)
        {
            _tabs.Select(FilesTab);
            ShowLeft();
        }
        var t = OpenTabs(o => o.DiffKey == key).FirstOrDefault();
        if (t is null)
        {
            t = new FileTab { Repo = _repo, Path = rel, DiffKey = key, Title = title };
            AddTab(t);
        }
        t.Sides = sides;
        t.Conflict = conflict;
        _ = ShowTabAsync(t, null);
    }

    /// <summary>Ask Claude about a file: it opens, Ask Claude opens with the file on its chip, and the box takes the question.</summary>
    private async Task AskAboutAsync(string rel)
    {
        await OpenTabAsync(rel);
        if (_aiFolded) FoldAssistant(false);
        _dropFile = null;
        ShowAskContext();
        _ask.Input.Focus(FocusState.Programmatic);
    }

    // ---- Watching the folder -------------------------------------------------------------------------------------------

    private FileSystemWatcher? _watch;
    private string? _watching;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _watchSoon;
    /// <summary>When the first change of a burst came: a busy folder (a build) is read at least every 2 s.</summary>
    private DateTime _watchFirst;

    /// <summary>
    /// Watches the repo's folder for files made, deleted, renamed or written outside Crew (Explorer, an editor, Claude,
    /// a build): the tree is read again half a second after the last change, and the open file with it. Git's own
    /// folder is left out (the Git tab reads that).
    /// </summary>
    private void WatchFolder(string repo)
    {
        if (_watching == repo) return;
        _watch?.Dispose();
        (_watch, _watching) = (null, repo);
        _watch = Watcher(repo, () => FolderChanged(repo));
    }

    /// <summary>
    /// A linked project's other repositories, watched the same way: their folders and changes are read again half a
    /// second after the last change.
    /// </summary>
    private void WatchOthers()
    {
        var want = _link?.Repos.Where(r => r != _repo).ToList() ?? [];
        foreach (var gone in _otherWatches.Keys.Except(want, StringComparer.OrdinalIgnoreCase).ToList())
        {
            _otherWatches[gone]?.Dispose();
            _otherWatches.Remove(gone);
        }
        foreach (var repo in want.Where(r => !_otherWatches.ContainsKey(r))) _otherWatches[repo] = Watcher(repo, () => OtherChanged(repo));
    }

    private readonly Dictionary<string, FileSystemWatcher?> _otherWatches = new(StringComparer.OrdinalIgnoreCase);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _othersSoon;
    private DateTime _othersFirst;

    private void OtherChanged(string repo)
    {
        if (!FilesShown || !_otherWatches.ContainsKey(repo)) return;
        if (_othersSoon is null)
        {
            _othersSoon = _root.DispatcherQueue.CreateTimer();
            _othersSoon.Interval = TimeSpan.FromMilliseconds(500);
            _othersSoon.IsRepeating = false;
            _othersSoon.Tick += (_, _) =>
            {
                _ = ReadPartsAsync();
                _ = ReadOtherFilesAsync();
            };
        }
        if (_othersSoon.IsRunning && DateTime.UtcNow - _othersFirst > TimeSpan.FromSeconds(2)) return; // let it run
        if (!_othersSoon.IsRunning) _othersFirst = DateTime.UtcNow;
        _othersSoon.Stop();
        _othersSoon.Start();
    }

    /// <summary>A watch on a repo's folder but not Git's own; <paramref name="changed"/> runs on the UI thread, one at a time. Null when it can't be watched.</summary>
    private FileSystemWatcher? Watcher(string repo, Action changed)
    {
        if (repo.Length == 0 || !Directory.Exists(repo)) return null;
        var queued = 0; // a change is on its way to the UI thread (one at a time, however many the folder sends)
        try
        {
            var w = new FileSystemWatcher(repo)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            void Seen(string full)
            {
                var rel = full.Length > repo.Length ? full[repo.Length..].TrimStart('\\', '/') : "";
                if (rel.Equals(".git", StringComparison.OrdinalIgnoreCase) || rel.StartsWith(".git\\", StringComparison.OrdinalIgnoreCase)) return;
                if (Interlocked.Exchange(ref queued, 1) == 0)
                    _root.DispatcherQueue.TryEnqueue(() => { queued = 0; changed(); });
            }
            w.Created += (_, e) => Seen(e.FullPath);
            w.Deleted += (_, e) => Seen(e.FullPath);
            w.Changed += (_, e) => Seen(e.FullPath);
            w.Renamed += (_, e) => { Seen(e.OldFullPath); Seen(e.FullPath); };
            w.Error += (_, _) => _root.DispatcherQueue.TryEnqueue(() => changed()); // too much at once: read it all
            w.EnableRaisingEvents = FilesShown;
            return w;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Log.Write($"git files: can't watch {Name(repo)}: {First(ex.Message)}");
            return null;
        }
    }

    private void FolderChanged(string repo)
    {
        if (repo != _repo || !FilesShown) return; // Files reads the folder when it shows
        if (_watchSoon is null)
        {
            _watchSoon = _root.DispatcherQueue.CreateTimer();
            _watchSoon.Interval = TimeSpan.FromMilliseconds(500);
            _watchSoon.IsRepeating = false;
            _watchSoon.Tick += (_, _) =>
            {
                if (!FilesShown) return;
                _ = LoadDirAsync();
                _ = ReadChangesAsync(); // an edit saved, a file made or deleted: the Commit block's count
            };
        }
        if (_watchSoon.IsRunning && DateTime.UtcNow - _watchFirst > TimeSpan.FromSeconds(2)) return; // let it run
        if (!_watchSoon.IsRunning) _watchFirst = DateTime.UtcNow;
        _watchSoon.Stop();
        _watchSoon.Start();
    }

    /// <summary>The folder is watched only while Files shows (it's read again when it shows).</summary>
    private void WatchWhile(bool files)
    {
        foreach (var w in _otherWatches.Values.Append(_watch).OfType<FileSystemWatcher>())
            try { w.EnableRaisingEvents = files; }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { Log.Write("git files: watch: " + ex.Message); }
    }
}
