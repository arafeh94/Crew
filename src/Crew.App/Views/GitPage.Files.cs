using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Projects;
using Crew.Core.Settings;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's Files (the left column's third tab): the repo's folder as an explorer. A tree of the files git lists
/// (tracked, and new ones it doesn't ignore; folders closed until opened) with each one's status letter. Above it,
/// Run (Reload while it runs), Run file, Console, New folder, Locate, Collapse and Expand all, with a ⋯ menu. Rows pick one
/// at a time, or several with Ctrl and Shift; arrow keys move, Enter opens, F2 renames, Delete deletes. Ctrl+C, X
/// and V copy, cut and paste (with Explorer too); Ctrl+Z undoes the last change; Ctrl+N makes a file. A right-click
/// menu offers all of it, and dragging moves files (Ctrl copies, and files dropped from Explorer come in). Picked files
/// open in tabs over the middle column (GitPage.FileTabs).
/// </summary>
internal sealed partial class GitPage
{
    private const int FilesTab = 2;

    private readonly TextBox _dirFilter = new() { PlaceholderText = "Filter files" };
    private readonly StackPanel _dirHead = new() { Spacing = 6, Margin = new Thickness(12, 0, 12, 8), Visibility = Visibility.Collapsed };
    private readonly Grid _dirBody = new() { Visibility = Visibility.Collapsed };
    private FrameworkElement _dirFilterBox = null!;
    private FileTreeView<RepoFile> _dirTree = null!;
    private readonly ScrollViewer _dirScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = true, UseSystemFocusVisuals = false };
    private readonly StackPanel _dirSkeleton = new() { Spacing = 14, Margin = new Thickness(12, 8, 12, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _dirEmpty = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 16, 12, 0), Visibility = Visibility.Collapsed };

    /// <summary>The folder as last read, for the repo in <see cref="_dirRepo"/>: its files and its folders with none in them.</summary>
    private IReadOnlyList<RepoFile> _dirFiles = [];
    private IReadOnlyList<string> _dirFolders = [];
    /// <summary>What git ignores (.env, a whole .venv/ as one folder), listed as the rest; an ignored folder's contents, read from disk once it's opened.</summary>
    private IReadOnlyList<RepoFile> _ignoredFiles = [];
    private IReadOnlyList<string> _ignoredFolders = [];
    private HashSet<string> _ignoredRoots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (IReadOnlyList<RepoFile> Files, IReadOnlyList<string> Folders)> _ignoredOpen = new(StringComparer.Ordinal);
    /// <summary>
    /// What the folded ignored folders on screen hold, read from disk ahead (one level), so opening one shows it at once.
    /// Taken into <see cref="_ignoredOpen"/> when it's opened; Files reads it again with the rest after that.
    /// </summary>
    private readonly Dictionary<string, (IReadOnlyList<RepoFile> Files, IReadOnlyList<string> Folders)> _ignoredAhead = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ignoredReading = new(StringComparer.Ordinal);
    private HashSet<string> _folderPaths = new(StringComparer.Ordinal);
    private string _dirRepo = "";
    private int _dirLoad;
    /// <summary>The folders opened by hand, by path: still open when the list is read again.</summary>
    private readonly HashSet<string> _openDirs = new(StringComparer.Ordinal);
    /// <summary>The rows picked (files and folders, by path), and where a Shift+click range starts.</summary>
    private readonly List<string> _sel = [];
    private string? _anchor;
    /// <summary>The row elements built last, by path: where a rename box or menu opens.</summary>
    private bool _changedOnly;
    /// <summary>What git ignores is left out of Files (⋯ → Hide ignored); kept between runs.</summary>
    private bool _hideIgnored = LeftAt.HideIgnored;
    /// <summary>The files and folders hidden by hand (right-click → Hide) in the repo shown, kept per repo (GitPlace).</summary>
    private readonly HashSet<string> _hidden = new(StringComparer.Ordinal);
    /// <summary>⋯ → Show hidden: the hidden ones show again for now, dimmed, with Unhide.</summary>
    private bool _showHidden;
    private bool _follow;

    /// <summary>
    /// Scrolls Files in code, a step a frame, for <c>POST /api/test/scroll</c>: "wheel" 120 px a frame for 3 s (a fast
    /// wheel), "jump" a page and a half a frame down then up (the scrollbar's thumb dragged). The scroll's probe logs it.
    /// </summary>
    public string ScrollTest(string kind)
    {
        // Files brought in front first (a moment to lay out), then the scroll.
        _scrollTestWait ??= _root.DispatcherQueue.CreateTimer();
        _scrollTestWait.Interval = TimeSpan.FromMilliseconds(FilesShown && _dirScroll.XamlRoot is not null ? 50 : 1500);
        _scrollTestWait.IsRepeating = false;
        _scrollTestWait.Tick -= ScrollTestTick;
        _scrollTestWait.Tick += ScrollTestTick;
        if (!FilesShown) _tabs.Select(FilesTab);
        _scrollTestKind = kind;
        _scrollTestWait.Stop();
        _scrollTestWait.Start();
        return $"{kind} scroll of Files starting";
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _scrollTestWait;
    private string _scrollTestKind = "wheel";
    private bool _scrollTestExpanded;
    private void ScrollTestTick(Microsoft.UI.Dispatching.DispatcherQueueTimer t, object e) => RunScrollTest();

    private void RunScrollTest()
    {
        var kind = _scrollTestKind;
        if (_dirScroll.XamlRoot is null) { Log.Write("scroll test: Files isn't on screen"); return; }
        if (_dirScroll.ScrollableHeight < _dirScroll.ViewportHeight * 10 && !_scrollTestExpanded)
        {
            // A short list: every folder opened (as Expand all), then the scroll once it's laid out.
            _scrollTestExpanded = true;
            Log.Write($"scroll test: {_dirTree.Order.Count} rows, opening every folder first");
            ExpandAll();
            _scrollTestWait!.Interval = TimeSpan.FromMilliseconds(1500);
            _scrollTestWait.Start();
            return;
        }
        _scrollTestExpanded = false;
        if (_dirScroll.ScrollableHeight <= 0) { Log.Write("scroll test: nothing to scroll"); return; }
        var step = kind == "jump" ? _dirScroll.ViewportHeight * 1.5 : 120;
        var started = Stopwatch.GetTimestamp();
        var down = true;
        _dirScroll.ChangeView(null, 0, null, disableAnimation: true);
        bool Step()
        {
            var at = _dirScroll.VerticalOffset;
            if (down && at >= _dirScroll.ScrollableHeight - 1) down = false;
            if (Stopwatch.GetElapsedTime(started).TotalSeconds > 6 || !down && at <= 0)
            {
                return false;
            }
            _dirScroll.ChangeView(null, Math.Clamp(at + (down ? step : -step), 0, _dirScroll.ScrollableHeight), null, disableAnimation: true);
            return true;
        }
        void Frame(object? _, object __) { if (!Step()) Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Frame; }
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Frame;
        Log.Write($"scroll test: {kind}, {step:0} px a frame over {_dirTree.Order.Count} rows ({_dirScroll.ScrollableHeight:0} px)");
    }

    /// <summary>The Files tab's head (toolbar, filter or search) and its list, put in the left column's cells.</summary>
    private void DirColumn(Grid col)
    {
        var p = P;
        _dirTree = new FileTreeView<RepoFile>(f => new FileLook(f.Path, f.Status, 0, 0), ClickFile)
        {
            FolderClick = ClickFolder,
            TintNames = true, // a changed file's name in its status colour, as its tab's
        };
        WireRows();
        _dirTree.Folded += (path, closed) =>
        {
            if (!Filtering) // a filter opens every folder for a moment: not kept
            {
                if (closed) _openDirs.Remove(path);
                else _openDirs.Add(path);
                PlaceChanged();
            }
            if (closed || !IsIgnoredFolder(path) || _ignoredOpen.ContainsKey(path)) return;
            if (_ignoredAhead.Remove(path, out var ready))
            {
                // Read ahead: shown at once (after this click is done with the list).
                var repo = _repo;
                _root.DispatcherQueue.TryEnqueue(() =>
                {
                    if (repo != _repo || repo != _dirRepo) return;
                    _ignoredOpen[path] = ready;
                    ShowDir();
                });
            }
            else _ = OpenIgnoredAsync(path);
        };
        _dirEmpty.Foreground = Theme.B(p.Text3);
        for (var i = 0; i < 6; i++) _dirSkeleton.Children.Add(SkeletonLines(1));

        // The toolbar: Run and Run file at the left, the other buttons on the right (VS Code's explorer row, without the folder's name).
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, HorizontalAlignment = HorizontalAlignment.Right };
        Button Tool(string glyph, string name, Action run)
        {
            var b = ToolButton(glyph, name);
            b.Click += (_, _) => run();
            tools.Children.Add(b);
            return b;
        }
        var run = ToolButton("\uE768", "Run"); // the project's ▶ (Project settings → Run)
        _run = run;
        run.Click += (_, _) => RunProject(run);
        if (run.Content is FontIcon play) play.Foreground = Theme.B(p.SuccessText);
        void RunsChanged() => App.RunOnUi(ShowRun);
        run.Loaded += (_, _) => { ProjectRunsChanged -= RunsChanged; ProjectRunsChanged += RunsChanged; ShowRun(); };
        run.Unloaded += (_, _) => ProjectRunsChanged -= RunsChanged;
        // Run file: the file shown in the tab, with its default configuration (Ctrl+Shift+F10): ▶ with a small file.
        // The same ▶ as Run, in the same place; a small page in the free corner under its tip (no circle).
        var fileMark = new Grid
        {
            Width = 13,
            Height = 13,
            Children =
            {
                new FontIcon { Glyph = "\uE768", FontSize = 13, Foreground = Theme.B(p.SuccessText) },
                new FontIcon { Glyph = "\uE7C3", FontSize = 8, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -3, -3) },
            },
        };
        var runFile = ToolButton(fileMark, "Run file");
        runFile.Click += (_, _) =>
        {
            if (_activeTab is { IsFile: true } t) OnTab(t, () => RunFile(t.Path));
            else Toast(_root, "Open a file to run it.", error: true);
        };
        var runs = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Children = { run, runFile } };
        // The tools, and the order they move into ⋯ when the row is too narrow (least used first; Run, Run file and ⋯ stay).
        // New file (Ctrl+N), Refresh and Search (Ctrl+Shift+F) are in the tree's right-click menu.
        var console = _console = Tool("\uE756", "Console", OpenConsole);
        var newFolder = Tool("\uE8F4", "New folder", () => NewItem(NewTarget(), folder: true, _dirHead));
        var locate = Tool("\uE81D", "Locate", () => LocateOpen(focus: true));
        var collapse = Tool("\uE73F", "Collapse all", CollapseAll);
        var expand = Tool("\uE740", "Expand all", ExpandAll);
        _toolsByNeed =
        [
            (expand, "Expand all", "\uE740", ExpandAll),
            (collapse, "Collapse all", "\uE73F", CollapseAll),
            (locate, "Locate", "\uE81D", () => LocateOpen(focus: true)),
            (newFolder, "New folder", "\uE8F4", () => NewItem(NewTarget(), folder: true, _dirHead)),
            (console, "Console", "\uE756", OpenConsole),
        ];
        var more = Tool("\uE712", "More", () => { });
        var moreMenu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        moreMenu.Opening += (_, _) => FillMoreMenu(moreMenu);
        more.Flyout = moreMenu;

        _dirFilterBox = SearchField(_dirFilter);
        _dirFilter.TextChanged += (_, _) => ShowDir(); // and a linked project's other repositories
        _dirFilter.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Down) { e.Handled = true; FocusTree(); MoveSel(+1, extend: false); }
            else if (e.Key == VirtualKey.Escape && _dirFilter.Text.Length > 0) { e.Handled = true; _dirFilter.Text = ""; }
        };
        // Run and Run file in their own column; the tools take what's left and give ⋯ the ones that don't fit (they
        // were drawn over Run and Run file in a narrow pane).
        var toolRow = new Grid { ColumnSpacing = 4 };
        toolRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(tools, 1);
        toolRow.Children.Add(runs);
        toolRow.Children.Add(tools);
        toolRow.SizeChanged += (_, e) => FitTools(e.NewSize.Width - 2 * ToolSize - 4);
        _dirHead.Children.Add(toolRow);
        _dirHead.Children.Add(_dirFilterBox);

        foreach (var e in new UIElement[] { _dirSkeleton, _dirTree.Root, _dirEmpty }) _dirOwn.Children.Add(e);
        _dirScroll.Content = _dirHome = new StackPanel { Padding = new Thickness(8, 0, 8, 12), Children = { _dirParts, _dirOwn }, Background = Theme.B(p.Card, 0) };
        _dirScroll.PreviewKeyDown += TreeKey;
        _ = new ScrollProbe(_dirScroll, "files", _dirTree.FilledSince);
        _dirScroll.RightTapped += (_, e) =>
        {
            e.Handled = true;
            Pick([]);
            ShowMenu(_dirScroll, e.GetPosition(_dirScroll), null);
        };
        // One drop target for the whole tree: the folder of the row under the drag (a file's own folder), else the top.
        // In a linked project: of the repository under the drag.
        DropTarget(_dirScroll, e =>
        {
            var at = e.GetPosition(null);
            static string FolderOf((string Path, bool Folder, FrameworkElement Element)? row) => row is { } r ? r.Folder ? r.Path : RepoFileOps.Parent(r.Path) : "";
            return PartUnder(at) is { } part && part.Repo != _repo ? (part.Repo, FolderOf(part.Tree.RowUnder(at)))
                : (_repo, FolderOf(_dirTree.RowUnder(at) ?? _dirTree.RowAt(e.OriginalSource)));
        });
        _dirBody.Children.Add(_dirScroll);
        WorkPanelIn(_dirBody); // the Commit panel's Diff: the changed files, under the tree

        Grid.SetRow(_dirHead, 1);
        Grid.SetRow(_dirBody, 2);
        Grid.SetRowSpan(_dirBody, 2);
        col.Children.Add(_dirHead);
        col.Children.Add(_dirBody);
    }

    private Button? _console;

    /// <summary>A menu item for the repository; in a linked project a submenu, to say which one.</summary>
    private MenuFlyoutItemBase ForRepo(string text, string glyph, Action<string> run)
    {
        if (_link is not { } link) return MenuItem(text, glyph, () => run(_repo), enabled: _repo.Length > 0);
        var sub = new MenuFlyoutSubItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        foreach (var repo in link.Repos) sub.Items.Add(MenuItem(Name(repo), "\uE8B7", () => run(repo)));
        return sub;
    }

    private bool Filtering => _dirFilter.Text.Trim().Length > 0 || _changedOnly;

    /// <summary>Each project's last ▶: its terminal, and what its command's inputs were given. UI thread only.</summary>
    private static readonly Dictionary<string, (string Terminal, IReadOnlyDictionary<string, string> Values)> ProjectTerminals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Projects whose run is starting: a second click waits for the first.</summary>
    private static readonly HashSet<string> Starting = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A project's run started or ended. On any thread.</summary>
    internal static event Action? ProjectRunsChanged;

    private Button? _run;

    /// <summary>The project's run while it's running, else null.</summary>
    private static (string Terminal, IReadOnlyDictionary<string, string> Values)? RunningOf(string repo) =>
        ProjectTerminals.TryGetValue(repo, out var at) && Terminals.Find(at.Terminal) is { Running: true } ? at : null;

    /// <summary>▶ Run, or Reload while the project's app runs.</summary>
    private void ShowRun()
    {
        if (_run is not { Content: FontIcon icon } run) return;
        // In a linked project it runs all of them, as Run all does; one alone is in its folder's right-click.
        var running = _link is { } link ? link.Repos.Any(r => RunningOf(r) is not null) : RunningOf(_repo) is not null;
        icon.Glyph = running ? "\uE72C" : "\uE768";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(run, running ? "Reload" : _link is null ? "Run" : "Run all");
        Hint(run, running ? "Reload" : _link is null ? "Run" : "Run all");
        run.ContextFlyout = _link is null ? null : _runMenu ??= RunAllMenu();
        run.IsEnabled = _link is null ? !Starting.Contains(_repo) : !_runningAll;
    }

    /// <summary>
    /// ▶: the project's Run command (Project settings → Run, else what its framework runs) in a new terminal in the
    /// bottom panel, in the project's folder and environment. A web app opens in Crew's browser at the address its run
    /// prints (or Project settings' address); plain web pages open there with no command. A command with "{…}" inputs
    /// asks for them first, in the shared prompt (as the merge button's commands do). While it runs, the button is
    /// Reload: the app stops and starts again in its own tab, with the settings and .env as they are now, and its page
    /// in Crew's browser reloads where it is.
    /// </summary>
    private async void RunProject(Button anchor)
    {
        if (_link is null) await RunRepoAsync(anchor, _repo);
        else await RunAllAsync(everything: false);
    }

    /// <summary>▶ for any repository (a linked project's, one by one).</summary>
    internal async Task RunRepoAsync(FrameworkElement anchor, string repo)
    {
        if (repo.Length == 0 || !Starting.Add(repo)) return;
        ShowRun();
        try { await RunProjectAsync(anchor, repo); }
        catch (Exception ex)
        {
            Log.Write("git files: run: " + ex);
            Toast(_root, "Couldn't run it: " + First(ex.Message), error: true);
        }
        finally
        {
            Starting.Remove(repo);
            ProjectRunsChanged?.Invoke();
        }
    }

    private async Task RunProjectAsync(FrameworkElement anchor, string repo)
    {
        var s = ProjectOf(repo);
        RunGuess? guess = null;
        try { guess = await Task.Run(() => GuessRunOf(repo, s)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("git files: run guess: " + ex.Message); }
        var (command, program, browser) = ProjectRuns.RunOf(s, guess);
        var folder = ProjectRuns.WorkFolder(repo, s);
        if (command.Length == 0)
        {
            if (guess?.Page is { } page && s.RunCommand.Trim().Length == 0)
            {
                // Plain pages: served from the folder in a tab of Crew's browser beside the files, or the system's browser.
                if (s.RunBrowser == ProjectSettings.System) _ = Windows.System.Launcher.LaunchUriAsync(new Uri(Path.Combine(folder, page)));
                else _ = OpenRunPageAsync(repo, "", folder, page);
                Log.Write($"git files: opened {Name(repo)}'s {page} in {(s.RunBrowser == ProjectSettings.System ? "the system's" : "Crew's")} browser");
                return;
            }
            Toast(_root, $"Nothing to run in {Name(repo)} yet", error: true, ("Set", () => _ = OpenProjectTabAsync(repo, "Run")));
            return;
        }
        var title = "Run " + Name(repo);
        var entry = new ProjectCommand { Program = program, Project = repo, Title = title, Command = command };
        var last = RunningOf(repo);
        var system = s.RunBrowser == ProjectSettings.System;
        (ProjectCommand Run, IReadOnlyDictionary<string, string> Env) Ready(IReadOnlyDictionary<string, string> values)
        {
            var run = entry.In(repo, values.Count == 0 ? command : CommandInputs.Fill(command, values));
            run.Title = title;
            run.Project = folder; // Project settings' working folder, else the repo
            return (run, browser && !system ? ProjectRuns.NoOwnBrowser(ProjectEnv(repo)) : ProjectEnv(repo)); // Crew's browser opens it, not the server
        }
        var inputs = CommandInputs.Parse(command);
        var stamp = StampAsync(repo, command); // read beside the start, which doesn't wait for it: what it starts with: Reload in a linked project compares it
        if (last is { } at && !CommandRunner.IsAgent(program) && inputs.All(i => at.Values.ContainsKey(i.Token)))
        {
            var (run, env) = Ready(at.Values);
            var settings = _host.Settings;
            var error = await Task.Run(() => CommandRunner.Run(run, settings, at.Terminal, env)); // waits for the old one to end
            if (error is not null) { Toast(_root, error, error: true); return; }
            _ = FollowRunAsync(repo, at.Terminal, stamp);
            Log.Write($"git files: reloaded {title}");
            OfferFix(at.Terminal, repo, title, command);
            if (browser) OpenWhenUp(repo, at.Terminal, s.RunAddress.Trim(), system, again: true);
            return;
        }
        string? Run(IReadOnlyDictionary<string, string> values)
        {
            var (run, env) = Ready(values);
            var terminal = Terminals.NewId();
            // A linked project's runs go side by side in one tab; any other in a tab of its own.
            if (_link is { } link && link.Has(repo)) RunsView.Take(terminal, link.Tag, repo);
            else MainWindow.OpenDocked(terminal);
            if (CommandRunner.Run(run, _host.Settings, terminal, env) is { } error) return error;
            ProjectTerminals[repo] = (terminal, values);
            _ = FollowRunAsync(repo, terminal, stamp);
            if (Terminals.Find(terminal) is { } session) session.Changed += () => ProjectRunsChanged?.Invoke();
            ProjectRunsChanged?.Invoke();
            Log.Write($"git files: ran {title} ({guess?.Framework ?? "own"}){(browser ? ", for the browser" : "")}");
            OfferFix(terminal, repo, title, command);
            if (browser) OpenWhenUp(repo, terminal, s.RunAddress.Trim(), system);
            return null;
        }
        if (inputs.Count == 0)
        {
            if (Run(new Dictionary<string, string>()) is { } error) Toast(_root, error, error: true);
            return;
        }
        var flyout = IssuePage.PickerFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft);
        CommandPrompt.Show(flyout, title, CommandRunner.Label(program) + " · " + command, inputs, _host.Settings, Run);
        flyout.ShowAt(anchor);
    }

    /// <summary>What the project's framework runs (off the UI thread: it reads the project's files).</summary>
    private static RunGuess? GuessRunOf(string repo, ProjectSettings s)
    {
        var info = ProjectDetector.Detect(repo);
        var manager = ProjectRuns.Manager(repo, s, Exists, ReadIfThere(Path.Combine(repo, "package.json")));
        return ProjectRuns.GuessRun(repo, info, ReadIfThere, manager, info.Is(ProjectKinds.DotNet) ? ProjectRuns.DotNetProjects(repo) : null);
    }

    /// <summary>
    /// Opens the run's app once it's up, in a tab of Crew's browser beside the files (or the <paramref name="system"/>'s
    /// browser): at the first local address its terminal prints, or at <paramref name="address"/> once it prints one (or
    /// after 20 s). Stops when the run ends or after 3 minutes. <paramref name="again"/>: a reload, so the page it has
    /// open reloads where it is (the system's browser isn't opened again).
    /// </summary>
    private void OpenWhenUp(string repo, string terminal, string address, bool system, bool again = false)
    {
        var started = DateTime.UtcNow;
        var timer = _root.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.Tick += (_, _) =>
        {
            var session = Terminals.Find(terminal);
            var waited = DateTime.UtcNow - started;
            if (session is null || (!session.Running && session.ExitCode is not null) || waited > TimeSpan.FromMinutes(3))
            {
                timer.Stop();
                return;
            }
            var printed = ProjectRuns.LocalAddress(session.Tail(8000));
            var url = address.Length > 0 ? (printed is not null || waited > TimeSpan.FromSeconds(20) ? address : null) : printed;
            if (url is null) return;
            timer.Stop();
            if (_link is not null && repo != _repo) return; // a linked project: the page stays where it is, the row has the address
            if (again && system) return;
            if (system) _ = Windows.System.Launcher.LaunchUriAsync(new Uri(url));
            else if (again && RunTabOf(repo)?.Web!.Page.Core is { } page && Uri.TryCreate(page.Source, UriKind.Absolute, out var here) && here.Authority == new Uri(url).Authority) page.Reload();
            else _ = OpenRunPageAsync(repo, url);
            Log.Write($"git files: run is up, opened {(system ? "the system" : "Crew's")} browser after {waited.TotalSeconds:0.#} s");
        };
        timer.Start();
    }

    /// <summary>The folders PyCharm puts on PYTHONPATH from the repo's .idea (none without one): on PYTHONPATH for Run.</summary>
    internal static IReadOnlyList<string> SourceRoots(string repo)
    {
        try
        {
            var idea = System.IO.Path.Combine(repo, ".idea");
            if (!Directory.Exists(idea)) return [];
            var detected = System.IO.Path.Combine(idea, "pySourceRootDetection.xml");
            return FileRuns.SourceRoots(repo, Directory.EnumerateFiles(idea, "*.iml").Select(File.ReadAllText), File.Exists(detected) ? File.ReadAllText(detected) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Another repo: its files aren't these. The list goes (the open files stay with their repo, in their tabs); Files
    /// reads the new one when it shows, or after the repo is read (which follows a switch).
    /// </summary>
    private void ResetDir(string repo)
    {
        if (repo == _dirRepo) return;
        if (_dirRepo.Length > 0) (LeftAt.For(_dirRepo).Open, LeftAt.For(_dirRepo).Hidden) = ([.. _openDirs], [.. _hidden]); // kept for when it's back
        if (_link is not null && _dirRepo.Length > 0 && _dirFiles.Count + _dirFolders.Count > 0)
            SideFolders[_dirRepo] = new RepoFolder(_dirFiles, _dirFolders, _ignoredFiles, _ignoredFolders); // its folder in the linked project goes on showing it
        _dirRepo = repo;
        _dirLoad++;
        _dirFiles = [];
        _dirFolders = [];
        (_ignoredFiles, _ignoredFolders) = ([], []);
        _ignoredRoots = new(StringComparer.Ordinal);
        _ignoredOpen.Clear();
        _ignoredAhead.Clear();
        _openDirs.Clear();
        _hidden.Clear();
        _showHidden = false;
        if (LeftAt.Find(repo) is { } saved)
        {
            _openDirs.UnionWith(saved.Open); // the folders open when it was left
            _hidden.UnionWith(saved.Hidden);
        }
        _sel.Clear();
        _undo.Clear();
        if (_link is null) _dirFilter.Text = ""; // a linked project's filter is over all its repositories
        _dirTree?.Show([]);
        _dirEmpty.Visibility = Visibility.Collapsed;
        ResetFind();
        SwitchTabsTo(repo);
        if (_link is null) return;
        // Its files are on hand from the linked project's list: shown at once, read again after.
        if (SideFolders.TryGetValue(repo, out var on))
        {
            (_dirFiles, _dirFolders, _ignoredFiles, _ignoredFolders) = (on.Files, on.Folders, on.IgnoredFiles, on.IgnoredFolders);
            _ignoredRoots = new(on.IgnoredFolders, StringComparer.Ordinal);
            ShowDir();
        }
        ShowParts();
    }

    /// <summary>
    /// Reads the folder (skeletons only the first time) and draws the list only if it changed; the open file is read
    /// again too, and taken in if it changed there and has no unsaved edits.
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
        _ = ReadOtherFilesAsync();
        if (_dirFiles.Count == 0 && _dirFolders.Count == 0) { _dirSkeleton.Visibility = Visibility.Visible; _dirEmpty.Visibility = Visibility.Collapsed; }
        try
        {
            var watch = Stopwatch.StartNew();
            var (files, folders, ignoredFiles, ignoredFolders) = await Task.Run(() => _git.FolderAsync(repo, CancellationToken.None));
            // The ignored folders opened: read again too (a file made or gone in them), and the ones open when the repo
            // was left (GitPlace) read the first time.
            var roots = new HashSet<string>(ignoredFolders, StringComparer.Ordinal);
            bool InIgnored(string d)
            {
                for (var at = d; at.Length > 0; at = RepoFileOps.Parent(at))
                    if (roots.Contains(at)) return true;
                return false;
            }
            var opened = _openDirs.Where(d => _ignoredOpen.ContainsKey(d) || InIgnored(d)).ToList();
            var reread = await Task.Run(() => opened.ToDictionary(d => d, d => RepoFiles.Children(repo, d)));
            if (load != _dirLoad || repo != _repo) return;
            _dirSkeleton.Visibility = Visibility.Collapsed;
            var ignoredChanged = !ignoredFiles.SequenceEqual(_ignoredFiles) || !ignoredFolders.SequenceEqual(_ignoredFolders)
                || reread.Any(r => !_ignoredOpen.TryGetValue(r.Key, out var was) || !was.Files.SequenceEqual(r.Value.Files) || !was.Folders.SequenceEqual(r.Value.Folders));
            foreach (var gone in _ignoredOpen.Keys.Except(opened).ToList()) _ignoredOpen.Remove(gone); // closed: read again when opened
            foreach (var (d, c) in reread) _ignoredOpen[d] = c;
            (_ignoredFiles, _ignoredFolders) = (ignoredFiles, ignoredFolders);
            _ignoredRoots = new HashSet<string>(ignoredFolders, StringComparer.Ordinal);
            if (!files.SequenceEqual(_dirFiles) || !folders.SequenceEqual(_dirFolders) || ignoredChanged || files.Count + folders.Count == 0)
            {
                (_dirFiles, _dirFolders) = (files, folders);
                ShowDir();
                foreach (var t in _tabsHere.Tabs) PaintTab(t); // their names take the files' git status
                Log.Write($"timing: git files of {Name(repo)}: {files.Count} listed in {watch.ElapsedMilliseconds} ms");
            }
            if (_activeTab is { Diff: false } tab) await RefreshTabAsync(tab);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (load != _dirLoad) return;
            _dirSkeleton.Visibility = Visibility.Collapsed;
            Log.Write($"git: {Name(repo)} files: {First(ex.Message)}");
            if (_dirFiles.Count == 0) DirNote("Couldn't list the files: " + First(ex.Message));
        }
    }

    /// <summary>
    /// The list for the filter: every folder open while filtering, else the ones opened by hand. What git ignores is
    /// listed too (not under Changed only).
    /// </summary>
    private void ShowDir()
    {
        var q = _dirFilter.Text.Trim();
        IEnumerable<RepoFile> files = _dirFiles;
        IEnumerable<string> folders = _dirFolders;
        if (_changedOnly) files = files.Where(f => f.Status.Length > 0);
        else if (_hideIgnored) files = files.Where(f => !f.Ignored);
        else
        {
            files = files.Concat(_ignoredFiles).Concat(_ignoredOpen.Values.SelectMany(c => c.Files));
            folders = folders.Concat(_ignoredFolders).Concat(_ignoredOpen.Values.SelectMany(c => c.Folders));
        }
        if (!_showHidden && _hidden.Count > 0)
        {
            files = files.Where(f => !HiddenByHand(f.Path));
            folders = folders.Where(d => !HiddenByHand(d));
        }
        if (q.Length > 0) files = files.Where(f => f.Path.Contains(q, StringComparison.OrdinalIgnoreCase));
        var shown = files.ToList();
        _dirTree.Show(shown, Filtering ? _ => false : path => !_openDirs.Contains(path), Filtering ? null : folders.Distinct(StringComparer.Ordinal).ToList());
        _folderPaths = new HashSet<string>(_dirTree.FolderPaths(), StringComparer.Ordinal);
        _sel.RemoveAll(s => !_folderPaths.Contains(s) && !shown.Any(f => f.Path == s));
        _dirTree.Select(_sel);
        // What git ignores looks like the rest of the files; cut rows and the ones hidden by hand
        // (shown by Show hidden) still are.
        _dirTree.Dim(CutRels().Concat(_hidden.Count == 0 ? [] : shown.Select(f => f.Path).Concat(_folderPaths).Where(HiddenByHand)));
        if (_dirFiles.Count + _dirFolders.Count == 0 && _dirRepo.Length > 0) DirNote("No files in this folder yet.");
        else if (shown.Count == 0 && Filtering) DirNote("No file matches.");
        else _dirEmpty.Visibility = Visibility.Collapsed;
        if (!Filtering && !_hideIgnored) ReadIgnoredAhead(folders.Distinct(StringComparer.Ordinal));
        PlaceChanged(); // folders opened or closed (Expand all, Locate, the keys …)
        ShowOtherFiles();
    }

    /// <summary>
    /// The ignored folders on screen and folded (.venv, node_modules …): what each holds is read from disk now, off the
    /// UI thread, one level, so opening one doesn't wait for the disk.
    /// </summary>
    private void ReadIgnoredAhead(IEnumerable<string> folders)
    {
        var repo = _repo;
        var due = folders.Where(f => IsIgnoredFolder(f) && !_ignoredOpen.ContainsKey(f) && !_ignoredAhead.ContainsKey(f) && !_ignoredReading.Contains(f)
                && !_openDirs.Contains(f) && RepoFileOps.Parent(f) is var parent && (parent.Length == 0 || _openDirs.Contains(parent)))
            .Take(30).ToList();
        if (due.Count == 0) return;
        _ignoredReading.UnionWith(due);
        _ = Task.Run(() => due.Select(f => (Folder: f, Read: RepoFiles.Children(repo, f, max: 2000))).ToList()).ContinueWith(t =>
            _root.DispatcherQueue.TryEnqueue(() =>
            {
                _ignoredReading.ExceptWith(due);
                if (repo != _repo || !t.IsCompletedSuccessfully) return;
                var read = t.Result;
                foreach (var (f, r) in read) _ignoredAhead[f] = r;
            }), TaskScheduler.Default);
    }

    private void DirNote(string text)
    {
        _dirEmpty.Text = text;
        _dirEmpty.Visibility = Visibility.Visible;
    }

    /// <summary>Hidden by hand (right-click → Hide), or inside a folder that is.</summary>
    private bool HiddenByHand(string rel)
    {
        for (var at = rel; at.Length > 0; at = RepoFileOps.Parent(at))
            if (_hidden.Contains(at)) return true;
        return false;
    }

    /// <summary>Hides the files and folders from Files (or shows them again), kept for the repo between runs.</summary>
    private void SetHidden(IReadOnlyList<string> paths, bool hide)
    {
        if (hide) _hidden.UnionWith(paths);
        else _hidden.ExceptWith(paths);
        if (_hidden.Count == 0) _showHidden = false;
        _sel.RemoveAll(s => hide && !_showHidden && HiddenByHand(s));
        ShowDir();
        PlaceChanged();
        HiddenChanged(_dirRepo);
        if (hide && !_showHidden) Toast(_root, paths.Count == 1 ? $"Hid {RepoFileOps.NameOf(paths[0])}. ⋯ → Show hidden brings it back." : $"Hid {paths.Count} items. ⋯ → Show hidden brings them back.");
    }

    /// <summary>A folder git ignores, or one inside one (what's in it is read from disk).</summary>
    private bool IsIgnoredFolder(string rel)
    {
        for (var at = rel; at.Length > 0; at = RepoFileOps.Parent(at))
            if (_ignoredRoots.Contains(at)) return true;
        return false;
    }

    /// <summary>An ignored folder opened: what's in it, from disk, one level down (its folders read in turn when opened).</summary>
    private async Task OpenIgnoredAsync(string folder)
    {
        var repo = _repo;
        var read = await Task.Run(() => RepoFiles.Children(repo, folder));
        if (repo != _repo || repo != _dirRepo) return;
        _ignoredOpen[folder] = read;
        ShowDir();
    }

    /// <summary>Every file Files knows: git's, and the ignored ones listed (not those inside an ignored folder).</summary>
    private IEnumerable<RepoFile> AllDirFiles() => _dirFiles.Concat(_ignoredFiles);

    private string FullOf(string rel) => RepoFileOps.Full(_repo, rel);
    private string FullPath(RepoFile f) => FullOf(f.Path);
    private bool IsFolder(string rel) => _folderPaths.Contains(rel) || (rel.Length > 0 && Directory.Exists(FullOf(rel)));
    private RepoFile? FileAt(string rel) => _dirFiles.FirstOrDefault(f => f.Path == rel);

    /// <summary>Where New file and Paste go: the folder picked, or the picked file's folder, or the top.</summary>
    private string TargetFolder()
    {
        if (_sel.Count == 0) return "";
        var last = _sel[^1];
        return IsFolder(last) ? last : RepoFileOps.Parent(last);
    }

    // ---- Picking rows ----------------------------------------------------------------------------------------------

    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void ClickFile(RepoFile f)
    {
        FocusTree();
        if (Down(VirtualKey.Control)) { Toggle(f.Path); return; }
        if (Down(VirtualKey.Shift)) { Range(f.Path); return; }
        Pick([f.Path]);
        _anchor = f.Path;
        _ = OpenTabAsync(f.Path);
    }

    /// <summary>A folder clicked: Ctrl or Shift pick it (true: not folded); a plain click picks it and folds it.</summary>
    private bool ClickFolder(string path)
    {
        FocusTree();
        if (Down(VirtualKey.Control)) { Toggle(path); return true; }
        if (Down(VirtualKey.Shift)) { Range(path); return true; }
        Pick([path]);
        _anchor = path;
        return false;
    }

    private void Pick(IEnumerable<string> paths)
    {
        _sel.Clear();
        _sel.AddRange(paths);
        _dirTree.Select(_sel);
    }

    private void Toggle(string path)
    {
        if (!_sel.Remove(path)) _sel.Add(path);
        _anchor = path;
        _dirTree.Select(_sel);
    }

    private void Range(string path)
    {
        var order = _dirTree.Order.Select(o => o.Path).ToList();
        var from = _anchor is { } a ? order.IndexOf(a) : -1;
        var to = order.IndexOf(path);
        if (from < 0 || to < 0) { Pick([path]); _anchor = path; return; }
        Pick(order.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1));
    }

    private void FocusTree() => _dirScroll.Focus(FocusState.Pointer);

    private void MoveSel(int by, bool extend)
    {
        var order = _dirTree.Order;
        if (order.Count == 0) return;
        var at = _sel.Count > 0 ? order.ToList().FindIndex(o => o.Path == _sel[^1]) : -1;
        var next = Math.Clamp(at < 0 ? (by > 0 ? 0 : order.Count - 1) : at + by, 0, order.Count - 1);
        var path = order[next].Path;
        if (extend) Range(path);
        else { Pick([path]); _anchor = path; }
        if (extend && _sel.Remove(path)) _sel.Add(path); // the moving end is the last
        _dirTree.BringIntoView(path);
    }

    /// <summary>The explorer's keys, while its list has focus.</summary>
    private void TreeKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox) return; // a name typed in a row (renaming in place): its keys are the box's
        var ctrl = Down(VirtualKey.Control);
        var shift = Down(VirtualKey.Shift);
        var last = _sel.Count > 0 ? _sel[^1] : null;
        var handled = true;
        switch (e.Key)
        {
            case VirtualKey.Down: MoveSel(+1, shift); break;
            case VirtualKey.Up: MoveSel(-1, shift); break;
            case VirtualKey.Home: MoveSel(-100000, shift); break;
            case VirtualKey.End: MoveSel(+100000, shift); break;
            case VirtualKey.Right when last is not null && _folderPaths.Contains(last):
                if (!_openDirs.Contains(last)) { _openDirs.Add(last); ShowDir(); _dirTree.BringIntoView(last); }
                else MoveSel(+1, false);
                break;
            case VirtualKey.Left when last is not null:
                if (_folderPaths.Contains(last) && _openDirs.Contains(last)) { _openDirs.Remove(last); ShowDir(); _dirTree.BringIntoView(last); }
                else if (RepoFileOps.Parent(last) is { Length: > 0 } up && _folderPaths.Contains(up)) { Pick([up]); _anchor = up; _dirTree.BringIntoView(up); }
                break;
            case VirtualKey.Enter when last is not null:
                if (_folderPaths.Contains(last)) { if (!_openDirs.Remove(last)) _openDirs.Add(last); ShowDir(); }
                else _ = OpenTabAsync(last, focus: true);
                break;
            case VirtualKey.F2 when last is not null: Rename(last); break;
            case VirtualKey.Delete when _sel.Count > 0: _ = DeleteAsync([.. _sel]); break;
            case VirtualKey.C when ctrl && shift && last is not null: CopyText(FullOf(last)); break;
            case VirtualKey.C when ctrl && _sel.Count > 0: _ = ClipAsync(cut: false); break;
            case VirtualKey.X when ctrl && _sel.Count > 0: _ = ClipAsync(cut: true); break;
            case VirtualKey.V when ctrl: _ = PasteAsync(TargetFolder()); break;
            case VirtualKey.Z when ctrl && Down(VirtualKey.Menu): _ = RollbackAsync([.. _sel], null); break; // PyCharm's Rollback
            case VirtualKey.Z when ctrl: _ = UndoAsync(); break;
            case VirtualKey.D when ctrl && last is not null: _ = DuplicateAsync(last); break;
            case VirtualKey.A when ctrl: Pick(_dirTree.Order.Select(o => o.Path)); break;
            case VirtualKey.F when ctrl && shift: OpenFind(); break;
            case VirtualKey.F11 when ctrl: OpenFind(kind: FindKind.Bookmarks); break;
            case VirtualKey.Escape when _clip is { Cut: true }: _clip = null; _dirTree.Dim([]); break;
            case VirtualKey.Escape: Pick([]); break;
            default:
                handled = !ctrl && TypeAhead(e.Key);
                break;
        }
        e.Handled = handled;
    }

    private string _typed = "";
    private DateTime _typedAt;

    /// <summary>Typing a name's first letters jumps to the next row that starts with them.</summary>
    private bool TypeAhead(VirtualKey key)
    {
        char c;
        if (key is >= VirtualKey.A and <= VirtualKey.Z) c = (char)('a' + (key - VirtualKey.A));
        else if (key is >= VirtualKey.Number0 and <= VirtualKey.Number9) c = (char)('0' + (key - VirtualKey.Number0));
        else return false;
        _typed = DateTime.UtcNow - _typedAt > TimeSpan.FromMilliseconds(800) ? c.ToString() : _typed + c;
        _typedAt = DateTime.UtcNow;
        var order = _dirTree.Order;
        var at = _sel.Count > 0 ? order.ToList().FindIndex(o => o.Path == _sel[^1]) : -1;
        for (var i = 1; i <= order.Count; i++)
        {
            var o = order[(at + (_typed.Length > 1 ? 0 : 1) + i - 1 + order.Count) % order.Count];
            if (!RepoFileOps.NameOf(o.Path).StartsWith(_typed, StringComparison.OrdinalIgnoreCase)) continue;
            Pick([o.Path]);
            _anchor = o.Path;
            _dirTree.BringIntoView(o.Path);
            break;
        }
        return true;
    }

    // ---- Folders open and closed -------------------------------------------------------------------------------------

    private void CollapseAll()
    {
        if (_link is { } link)
            foreach (var repo in link.Repos)
            {
                FoldedFiles.Add(repo);
                if (repo != _repo) LeftAt.For(repo).Open.Clear();
            }
        _openDirs.Clear();
        ShowDir();
        ShowParts(); // the open repository's own folder folds too
    }

    /// <summary>A folder and the ones it's in: a/b/c, a/b, a.</summary>
    private static IEnumerable<string> Upwards(string folder)
    {
        for (; folder.Length > 0; folder = RepoFileOps.Parent(folder)) yield return folder;
    }

    private void ExpandAll()
    {
        if (_dirTree.FolderPaths().Count > 2000) { Toast(_root, "Too many folders to open them all.", error: true); return; }
        _openDirs.UnionWith(_dirTree.FolderPaths().Where(f => !IsIgnoredFolder(f))); // not .venv and the like: read only when opened by hand
        if (_link is { } link)
            foreach (var repo in link.Repos)
            {
                FoldedFiles.Remove(repo);
                if (repo == _repo || !SideFolders.TryGetValue(repo, out var side)) continue;
                LeftAt.For(repo).Open = side.Files.Select(f => RepoFileOps.Parent(f.Path)).Concat(side.Folders).Distinct(StringComparer.Ordinal)
                    .SelectMany(Upwards).Distinct(StringComparer.Ordinal).ToList();
            }
        ShowDir();
        ShowParts();
    }

    /// <summary>Opens the folders a path is in.</summary>
    private void OpenParents(string rel)
    {
        for (var up = RepoFileOps.Parent(rel); up.Length > 0; up = RepoFileOps.Parent(up)) _openDirs.Add(up);
    }

    /// <summary>Locate: the open file's row in the list, its folders opened, picked and in the middle.</summary>
    private void LocateOpen(bool focus)
    {
        if (_activeTab is { } t) OnTab(t, () => Locate(t.Path, focus));
    }

    private void Locate(string? rel, bool focus)
    {
        if (string.IsNullOrEmpty(rel) || _repo.Length == 0) return; // "": the repo itself (its Project settings tab)
        if (_dirFilter.Text.Length > 0 || _changedOnly) { _changedOnly = false; _dirFilter.Text = ""; }
        OpenParents(rel);
        ShowDir();
        Pick([rel]);
        _anchor = rel;
        _dirTree.BringIntoView(rel);
        if (focus) FocusTree();
    }

    /// <summary>The toolbar's tools, least needed first: the ones a narrow pane moves into ⋯.</summary>
    private (Button Button, string Name, string Glyph, Action Run)[] _toolsByNeed = [];

    /// <summary>Shows as many tools as <paramref name="room"/> holds beside ⋯; the rest go into ⋯, least needed first.</summary>
    private void FitTools(double room)
    {
        var fits = Math.Max(0, (int)Math.Floor(room / ToolSize) - 1); // ⋯ always shows
        var hide = Math.Max(0, _toolsByNeed.Length - fits);
        for (var i = 0; i < _toolsByNeed.Length; i++)
        {
            var v = i < hide ? Visibility.Collapsed : Visibility.Visible;
            if (_toolsByNeed[i].Button.Visibility != v) _toolsByNeed[i].Button.Visibility = v;
        }
    }

    private void FillMoreMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        // The tools a narrow pane hid, at the top, in the toolbar's order.
        var hidden = _toolsByNeed.Where(t => t.Button.Visibility != Visibility.Visible).Reverse().ToList();
        foreach (var t in hidden) menu.Items.Add(MenuItem(t.Name, t.Glyph, t.Run));
        if (hidden.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(ForRepo("Open in Explorer", "\uE838", r => Reveal(r, select: false)));
        if (AgentApps.CodeExe() is not null) menu.Items.Add(ForRepo("Open in VS Code", "\uE943", r => OpenInCode(r)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(ForRepo("Run tests", "\uE9D5", RunTests));
        menu.Items.Add(ForRepo(ProjectSettingsView.TabName, ProjectSettingsView.Glyph, r => _ = OpenProjectTabAsync(r)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(ToggleMenuItem("Changed only", "\uE71C", _changedOnly, on => { _changedOnly = on; ShowDir(); }));
        menu.Items.Add(ToggleMenuItem("Hide ignored", "\uED1A", _hideIgnored, on => { _hideIgnored = on; ShowDir(); }));
        var hiddenHere = _link is { } link ? link.Repos.Sum(r => HiddenOf(r).Count) : _hidden.Count;
        if (hiddenHere > 0)
            menu.Items.Add(ToggleMenuItem($"Show hidden ({hiddenHere})", "\uE890", _showHidden, on => { _showHidden = on; ShowDir(); }));
        menu.Items.Add(ToggleMenuItem("Follow open file", "\uE81D", _follow, on => { _follow = on; if (on) LocateOpen(focus: false); }));
        if (_undo.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Undo", "\uE7A7", () => _ = UndoAsync(), "Ctrl+Z"));
        }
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

    /// <summary>A file with the app Windows opens it with.</summary>
    private void OpenWithApp(string full)
    {
        try { Process.Start(new ProcessStartInfo(full) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Toast(_root, "No app opens this file: " + First(ex.Message), error: true);
        }
    }

    /// <summary>Console: a terminal in the project's main folder, in the bottom panel as its runs, its venv active.</summary>
    private void OpenConsole()
    {
        if (_repo.Length == 0) return;
        if (_link is not { } link) { OpenTerminalAt(_repo, console: true); return; }
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
        menu.Items.Add(MenuItem(link.Name, "\uE71B", () => OpenLinkConsole(link)));
        foreach (var repo in link.Repos) menu.Items.Add(MenuItem(Name(repo), "\uE756", () => OpenTerminalAt(repo, console: true, repo)));
        menu.ShowAt(_console is { Visibility: Visibility.Visible } button ? button : _dirHead);
    }

    /// <summary>
    /// One terminal for all of a linked project's repositories: in the folder they are all in, with the tools of each.
    /// When they share none, in the first one's, and the others' folders by name ($env:shop_web).
    /// </summary>
    private void OpenLinkConsole(LinkedProject link)
    {
        var env = ProjectRuns.SharedEnv(link.Repos.Select(r => (r, (Crew.Core.Projects.ProjectSettings?)ProjectOf(r))), Exists, Crew.Core.Runs.EnvFile.Process());
        var folder = link.SharedFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (folder is null)
            foreach (var repo in link.Repos) env[System.Text.RegularExpressions.Regex.Replace(Name(repo), @"\W", "_")] = repo;
        var p = Terminals.DefaultProfiles()[0];
        var id = Terminals.NewId();
        MainWindow.OpenDocked(id);
        if (Terminals.OpenProfile(new Crew.Core.Settings.TerminalProfile { Name = link.Name, Command = p.Command, Folder = folder ?? link.Repos[0], CrewTools = p.CrewTools }, id: id, env: env) is { } why)
            Toast(_root, why, error: true);
    }

    /// <summary>
    /// PowerShell in Crew's own terminal, started in a folder. <paramref name="console"/>:
    /// exactly there (not Project settings' working folder), in the bottom panel.
    /// </summary>
    private void OpenTerminalAt(string folder, bool console = false, string? of = null)
    {
        var repo = of ?? _repo;
        var p = Terminals.DefaultProfiles()[0]; // PowerShell, whatever Settings' default is (that may be an agent)
        // The repo's own: in Project settings' working folder; any terminal of it with the project's environment
        // (its .env files and variables, its venv active).
        if (!console && repo.Length > 0 && string.Equals(folder.TrimEnd('\\', '/'), repo.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            folder = ProjectRuns.WorkFolder(repo, ProjectOf(repo));
        var here = new Crew.Core.Settings.TerminalProfile { Name = Name(folder), Command = p.Command, Folder = folder, CrewTools = p.CrewTools };
        var env = repo.Length > 0 && RepoFileOps.Rel(repo, folder) is not null ? ProjectEnv(repo) : null;
        var id = Terminals.NewId();
        if (console) MainWindow.OpenDocked(id);
        if (Terminals.OpenProfile(here, id: id, env: env) is { } why) Toast(_root, why, error: true);
    }

    /// <summary>VS Code on a folder, or on a file at a line.</summary>
    private void OpenInCode(string full, int line = 0)
    {
        if (AgentApps.CodeExe() is not { } code) { Toast(_root, "VS Code isn't installed.", error: true); return; }
        try
        {
            var start = new ProcessStartInfo(code) { UseShellExecute = false };
            if (Directory.Exists(full)) start.ArgumentList.Add(full);
            else { start.ArgumentList.Add("-g"); start.ArgumentList.Add(full + (line > 0 ? ":" + line : "")); }
            Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Toast(_root, "Couldn't open VS Code: " + First(ex.Message), error: true);
        }
    }
}
