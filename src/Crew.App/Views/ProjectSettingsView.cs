using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Projects;
using Crew.Core.Runs;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A repo's Project settings: a tab among the Git tab's open files (one per repo, the same kind of tab as a file's Run
/// configuration). How the project runs, tests, formats and opens in a terminal, kept in Crew's local state with its
/// run configurations (<see cref="RunConfigStore"/>), never in the repo. The sections follow what the project is
/// (<see cref="ProjectDetector"/>): Run · Defaults · Environment · Terminal · Format · Code · Files · Colour. Edits stay
/// here until Save (● on the tab, Ctrl+S; closing saves them). The ▶ command and the colour are the ones Settings keeps
/// (Commands, Projects) and the hidden folders Files' own list: one value each, edited from here too.
/// </summary>
internal sealed class ProjectSettingsView : ITabPage
{
    public const string Glyph = "\uE713";
    public const string TabName = "Project settings";

    /// <summary>What the page needs from the Git tab.</summary>
    internal sealed class Host
    {
        /// <summary>The repo's hidden files and folders (Files' Hide).</summary>
        public required Func<IReadOnlyCollection<string>> Hidden { get; init; }
        /// <summary>Keeps the repo's hidden list (Files and search follow).</summary>
        public required Action<IReadOnlyCollection<string>> SetHidden { get; init; }
        /// <summary>Saved: the open files learn the formatter and Format on save.</summary>
        public required Action Saved { get; init; }
        /// <summary>Puts words in the Git tab's Ask Claude box (not sent): the AI sets up the run settings with project_run.</summary>
        public required Action<string> Ask { get; init; }
    }

    private readonly string _repo;
    /// <summary>The folder's name: the project's name in Settings (its colour is kept under it).</summary>
    private readonly string _name;
    private readonly RunConfigStore _store;
    private readonly Host _host;

    // As saved, and as edited here.
    private ProjectSettings _saved = new();
    private ProjectSettings _edit = new();
    private string? _colourSaved, _colour;
    private List<string> _hiddenSaved = [], _hidden = [];
    /// <summary>The variables as edited (the environment editor's rows).</summary>
    private readonly List<VariableEdit> _vars = [];
    /// <summary>Secret names to take out of Credential Manager at the next Save (a removed variable's), until done.</summary>
    private readonly HashSet<string> _gone = new(ProjectSecrets.Names);
    private bool _dirty, _filling, _looked, _saving;
    private string? _pendingSection;

    // What the project has, read the first time the tab shows (off the UI thread).
    private ProjectInfo _info = new(ProjectKinds.None, "project");
    private IReadOnlyList<(string Path, string Label)> _pythons = [];
    private IReadOnlyList<(string Name, string Command)> _scripts = [];
    /// <summary>Commands the project's files offer (package.json scripts, Makefile targets…), for Found.</summary>
    private IReadOnlyList<(string Title, string Command)> _foundCommands = [];
    private string _guessManager = NodeProject.Npm;
    private string _guessTest = "";
    private RunGuess? _guessRun;
    private IReadOnlyList<string> _envFound = [];
    private IReadOnlyList<string> _ideaRoots = [];
    private IReadOnlyList<string> _suggest = [];
    private string? _venv;

    private readonly Border _headHost = new();
    private readonly TextBlock _sub;
    private readonly Button _save;
    private readonly Border _tabsHost = new();
    private readonly Grid _body = new();
    private readonly StackPanel _column = new() { Padding = new Thickness(28, 4, 28, 28), HorizontalAlignment = HorizontalAlignment.Left };

    /// <summary>The page's column at most: wider, its rows' labels and controls drift too far apart.</summary>
    private const double ColumnWidth = 820;
    private readonly List<Action> _fills = [];
    private readonly Dictionary<string, FrameworkElement> _sections = new(StringComparer.OrdinalIgnoreCase);
    private EnvEditor? _env;

    public Grid Root { get; } = new();
    public bool Dirty => _dirty;
    public event Action? DirtyChanged;

    public ProjectSettingsView(string repo, RunConfigStore store, Host host)
    {
        _repo = repo;
        _store = store;
        _host = host;
        _name = Path.GetFileName(repo.TrimEnd('\\', '/'));
        var p = Theme.Current;

        var title = new TextBlock { Text = TabName, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        _sub = new TextBlock { Text = _name, FontSize = 12.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        _save = CrewButton("\uE74E", "Save", primary: true);
        _save.IsEnabled = false;
        _save.Click += (_, _) => Save();
        Hint(_save, "Ctrl+S");
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _save.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_save, 1);
        head.Children.Add(new StackPanel { Spacing = 2, Children = { title, _sub } });
        head.Children.Add(_save);
        _headHost.Child = head;

        var top = new StackPanel { Padding = new Thickness(28, 18, 28, 4), Spacing = 10, HorizontalAlignment = HorizontalAlignment.Left, Children = { _headHost, _tabsHost } };
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.Children.Add(top);
        Grid.SetRow(_body, 1);
        Root.Children.Add(_body);
        // Skeleton until what the project has is read.
        var skeleton = new StackPanel { Padding = new Thickness(28, 18, 28, 28), HorizontalAlignment = HorizontalAlignment.Left, Children = { SkeletonLines(8) } };
        _body.Children.Add(skeleton);
        // The head and the cards in one column, placed outright: at most 820 wide, the room left split on both sides.
        // Each centred by WinUI (MaxWidth and Stretch), the head stayed left while the scrolled cards were centred.
        Root.SizeChanged += (_, e) =>
        {
            var width = Math.Min(ColumnWidth, Math.Max(0, e.NewSize.Width));
            var left = Math.Floor((e.NewSize.Width - width) / 2);
            foreach (var part in new FrameworkElement[] { top, _column, skeleton })
            {
                if (double.IsNaN(part.Width) || Math.Abs(part.Width - width) > 0.5) part.Width = width;
                if (Math.Abs(part.Margin.Left - left) > 0.5) part.Margin = new Thickness(left, part.Margin.Top, 0, part.Margin.Bottom);
            }
        };

        LoadSaved();
        _store.Changed += StoreChanged;
    }

    /// <summary>The settings were saved elsewhere (an agent's project_run): shown here, unless there are edits to keep.</summary>
    private void StoreChanged(string repo)
    {
        if (_saving || !string.Equals(repo, _repo, StringComparison.OrdinalIgnoreCase)) return;
        Root.DispatcherQueue.TryEnqueue(() =>
        {
            if (_saving || _dirty || _store.For(_repo).Project.SameAs(_saved)) return;
            LoadSaved();
            Fill();
        });
    }

    // ---- What the Git tab asks -----------------------------------------------------------------------------------

    /// <summary>The tab shows: what the project has is read the first time; later, what Settings changed meanwhile shows.</summary>
    public void Shown()
    {
        if (!_looked)
        {
            _looked = true;
            _ = LookAsync();
        }
        else if (!_dirty)
        {
            LoadOutside();
            Fill();
        }
    }

    public void Closed() => _store.Changed -= StoreChanged;

    /// <summary>Scrolls to a section (Run, Files …), once the page is there.</summary>
    public void Show(string section)
    {
        if (!_sections.TryGetValue(section, out var at)) { _pendingSection = section; return; }
        _pendingSection = null;
        at.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = true });
    }

    /// <summary>Files hid or showed something: shown here too, with what's added and removed here kept on top of it.</summary>
    public void HiddenChanged()
    {
        if (_saving) return;
        var now = SortedHidden();
        _hidden = [.. SettingsEdit.Apply(now, _hiddenSaved, _hidden, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        _hiddenSaved = now;
        Fill();
        Changed();
    }

    public bool Save()
    {
        if (!_dirty) return true;
        if (SaveCore() is not { } error) return true;
        Toast(Root, error, error: true);
        return false;
    }

    public bool SaveOnClose(Action discard)
    {
        if (!_dirty || SaveCore() is not { } error) return true;
        _ = AskDiscardAsync(error, discard);
        return false;
    }

    private async Task AskDiscardAsync(string error, Action discard)
    {
        if (await InlineConfirm.InPlaceAsync(_headHost, error, "Discard")) discard();
    }

    // ---- Reading -------------------------------------------------------------------------------------------------

    private void LoadSaved()
    {
        _saved = _store.For(_repo).Project.Copy();
        _edit = _saved.Copy();
        // Where each secret is: its own name, or where a Save cut short (the tab closed after a failure) left it.
        var (rows, gone) = ProjectSecrets.Rows(_store, _repo, _edit.Variables);
        _vars.Clear();
        _vars.AddRange(rows);
        _gone.Clear();
        _gone.UnionWith(gone);
        try
        {
            if (ProjectSecrets.Finish(_store, _repo, _vars, _gone)) Log.Write($"project settings: {_name}: finished a save cut short");
        }
        catch (Exception ex) // not yet (the locker or the file said no): the next Save goes on from where it is
        {
            Log.Write($"project settings: {_name}: couldn't finish a save cut short yet: {First(ex.Message)}");
        }
        LoadOutside();
    }

    /// <summary>What other places keep: the colour (Settings), the hidden folders (Files).</summary>
    private void LoadOutside()
    {
        var s = AppHost.Instance.Settings;
        _colourSaved = _colour = s.ProjectColors.TryGetValue(_name, out var hex) ? hex : null;
        _hiddenSaved = SortedHidden();
        _hidden = [.. _hiddenSaved];
    }

    private List<string> SortedHidden() => [.. _host.Hidden().Where(h => h.Length > 0).Order(StringComparer.Ordinal)];

    private async Task LookAsync()
    {
        var (repo, picked, hidden, settings) = (_repo, _edit.PackageManager, _hidden.ToList(), _edit.Copy());
        var (store, used) = (_store, ProjectSecrets.InUse(_vars, _store.For(_repo).SecretSave));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var look = await Task.Run(() =>
            {
                Sweep(store, repo, used); // before the page is there, so no Save parks a value meanwhile
                var info = ProjectDetector.Detect(repo);
                var package = Read(Path.Combine(repo, "package.json"));
                var guess = NodeProject.GuessManager(repo, File.Exists, package);
                var manager = picked.Length > 0 && NodeProject.Managers.Contains(picked) ? picked : guess;
                var pythons = info.Is(ProjectKinds.Python)
                    ? RunConfigs.PythonInterpreters(repo, Directory.Exists(repo) ? Directory.EnumerateDirectories(repo).Select(d => Path.GetFileName(d)!) : [],
                        File.Exists, CodeFormat.OnPath, Environment.GetEnvironmentVariable("VIRTUAL_ENV"))
                    : [];
                var test = ProjectRuns.GuessTest(repo, info, Read, manager);
                var run = ProjectRuns.GuessRun(repo, info, Read, manager, info.Is(ProjectKinds.DotNet) ? ProjectRuns.DotNetProjects(repo) : null);
                var found = ProjectRuns.FoundCommands(repo, info, Read, manager,
                    settings.RunCommand.Trim().Length > 0 ? settings.RunCommand : run?.Command ?? "", settings.TestCommand.Trim().Length > 0 ? settings.TestCommand : test);
                return (Info: info, Guess: guess, Pythons: pythons, Scripts: NodeProject.Scripts(package), Found: found,
                    Test: test, Env: ProjectDetector.EnvFiles(repo), Run: run,
                    Idea: GitPage.SourceRoots(repo), Suggest: ProjectDetector.HideSuggestions(repo, info, hidden),
                    Venv: ProjectRuns.Tools(repo, settings, f => File.Exists(f) || Directory.Exists(f)).Venv);
            });
            (_info, _guessManager, _pythons, _scripts, _guessTest, _envFound, _ideaRoots, _suggest, _venv, _guessRun) =
                (look.Info, look.Guess, look.Pythons, look.Scripts, look.Test, look.Env, look.Idea, look.Suggest, look.Venv, look.Run);
            _foundCommands = look.Found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("project settings: look: " + ex.Message); }
        Build();
        Fill();
        Log.Write($"timing: project settings: {_name} read and drawn in {watch.ElapsedMilliseconds} ms");
        if (_pendingSection is { } section) Root.DispatcherQueue.TryEnqueue(() => Show(section));
    }

    /// <summary>Values parked aside by a Save that never finished, which nothing refers to any more: out of Credential Manager.</summary>
    private static void Sweep(RunConfigStore store, string repo, ISet<string> used)
    {
        try
        {
            if (ProjectSecrets.Sweep(store, repo, used) is var n and > 0) Log.Write($"project settings: removed {n} value(s) parked by a save that never finished");
        }
        catch (Exception ex) { Log.Write("project settings: sweep: " + First(ex.Message)); } // the locker said no: next time
    }

    private static string? Read(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- The page ------------------------------------------------------------------------------------------------

    /// <summary>The sections, built once (what the project is decides which), each control filled by <see cref="Fill"/>.</summary>
    private void Build()
    {
        var names = _info.Names();
        _sub.Text = names.Count > 0 ? _name + " · " + string.Join(" · ", names) : _name;
        var python = _info.Is(ProjectKinds.Python);
        var node = _info.Is(ProjectKinds.Node);
        var formatters = ProjectRuns.Formatters(_info);

        var sections = new List<(string Glyph, string Label, Func<FrameworkElement?> Section)>();
        void Section(string glyph, string label, params UIElement[] rows)
        {
            var box = new StackPanel { Children = { SettingsKit.SectionLabel(label), SettingsKit.Group(rows) } };
            _column.Children.Add(box);
            _sections[label] = box;
            sections.Add((glyph, label, () => box));
        }

        Section("\uE768", "Run", RunRows(node));
        Section("\uE945", "Commands", CommandsRows());
        if (python || node) Section("\uE943", "Defaults", DefaultRows(python, node));
        Section("\uE81E", "Environment", EnvironmentRows());
        Section("\uE756", "Terminal", TerminalRow());
        if (formatters.Count > 1) Section("\uE70F", "Format", FormatRows(formatters));
        if (python) Section("\uE71B", "Code", SourceRow());
        Section("\uED1A", "Files", HiddenRow());
        Section("\uE790", "Colour", ColourRow());

        var scroll = new ScrollViewer { Content = _column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _tabsHost.Child = SectionTabs(scroll, _column, sections, new Thickness(0));
        _body.Children.Clear();
        _body.Children.Add(scroll);
    }

    /// <summary>Every control shows the values as edited (after a load, a save, a change from elsewhere).</summary>
    private void Fill()
    {
        _filling = true;
        try { foreach (var f in _fills) f(); }
        finally { _filling = false; }
    }

    private static SettingRow Row(string label, string? help, params UIElement[] controls) => new(label, help, controls);

    /// <summary>
    /// Every box here is as wide as the path boxes (.env files, Working folder), so their edges line up; a box with no
    /// button after it keeps the button's room (<see cref="Gutter"/>).
    /// </summary>
    private const double BoxWidth = 300;

    private static FrameworkElement Gutter() => new Border { Width = ToolSize, Height = ToolSize };

    private static void Named(FrameworkElement e, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(e, name);

    /// <summary>A one-line box bound to a value: typing changes it, <see cref="Fill"/> shows it.</summary>
    private TextBox Box(string name, double width, Func<string> read, Action<string> write, Func<string>? placeholder = null)
    {
        var box = new TextBox { Width = width, FontFamily = SettingsKit.Mono };
        Named(box, name);
        box.TextChanged += (_, _) =>
        {
            // TextChanged comes after the setter returns: a fill's text is the value's, so it's no edit.
            if (box.Text == read()) return;
            write(box.Text);
            Changed();
        };
        _fills.Add(() =>
        {
            if (box.Text != read()) box.Text = read();
            if (placeholder is not null) box.PlaceholderText = placeholder();
        });
        return box;
    }

    /// <summary>Paths as chips with Browse (the shared <see cref="PathChips"/>), shown again by <see cref="Fill"/>.</summary>
    private UIElement[] Paths(string placeholder, bool outside, Func<List<string>> read, Action<List<string>> write)
    {
        var chips = new PathChips(_repo, placeholder, folder: true, outside, read, v =>
        {
            write(v);
            Changed();
        }, Root);
        _fills.Add(chips.Fill);
        return chips.Controls;
    }

    // ---- Run -----------------------------------------------------------------------------------------------------

    /// <summary>What ▶ runs as the page shows it: the project's own, else the guess.</summary>
    private string RunNow() => _edit.RunCommand.Trim().Length > 0 ? _edit.RunCommand : _guessRun?.Command ?? "";

    private string Manager() => _edit.PackageManager is { Length: > 0 } m && NodeProject.Managers.Contains(m) ? m : _guessManager;

    private UIElement[] RunRows(bool node)
    {
        var rows = new List<UIElement>();
        // ▶: the project's own command, else what its framework runs (the box's hint), in a terminal or PowerShell, and
        // a web app opened in Crew's browser at the address its run prints (or the one set here).
        var run = Box("Run command", BoxWidth, () => _edit.RunCommand, v => _edit.RunCommand = v,
            () => _guessRun is { Page: { } page } ? "Opens " + page : _guessRun?.Command is { Length: > 0 } guess ? guess : "None");
        var runRow = Row("▶ Run", "What ▶ runs", run, Gutter());
        _fills.Add(() => runRow.Help.Text = _edit.RunCommand.Trim().Length > 0 ? "Yours"
            : _guessRun is { } g ? $"{g.Framework}, found" : "Nothing found to run");
        rows.Add(runRow.Root);

        var programs = new List<(string, string)> { ("", "Terminal"), ("powershell", "PowerShell") };
        if (_edit.RunProgram is { Length: > 0 } other && other != "powershell") programs.Add((other, CommandRunner.Label(other)));
        var (shells, pickShell) = SettingsKit.Segmented(programs, _edit.RunProgram, v =>
        {
            if (_filling || v == _edit.RunProgram) return;
            _edit.RunProgram = v;
            Changed();
        });
        _fills.Add(() => pickShell(_edit.RunProgram));
        rows.Add(Row("Runs in", "Where ▶ runs it", shells).Root);

        var (browser, pickBrowser) = SettingsKit.Segmented([("", "Auto"), (ProjectSettings.On, "Crew"), (ProjectSettings.System, "System"), (ProjectSettings.Off, "Off")], _edit.RunBrowser, v =>
        {
            if (_filling || v == _edit.RunBrowser) return;
            _edit.RunBrowser = v;
            Changed();
            Fill();
        }, hint: v => v switch { "" => "Web apps in Crew", ProjectSettings.System => "Your own browser", _ => null });
        var browserRow = Row("Browser", "Where ▶ opens it", browser);
        _fills.Add(() =>
        {
            pickBrowser(_edit.RunBrowser);
            browserRow.Help.Text = _edit.RunBrowser switch
            {
                "" when _guessRun is { Web: true } g => $"{g.Framework}: opens in Crew, beside the files",
                "" => "Not a web app: no browser",
                ProjectSettings.On => "Opens in Crew, beside the files",
                ProjectSettings.System => "Opens in your own browser",
                _ => "No browser",
            };
        });
        rows.Add(browserRow.Root);

        var address = Box("Address", BoxWidth, () => _edit.RunAddress, v => _edit.RunAddress = v, () => "What it prints");
        var addressRow = Row("Address", "What the browser opens", address, Gutter());
        _fills.Add(() => addressRow.Root.Visibility = _edit.RunBrowser == ProjectSettings.Off || (_edit.RunBrowser == "" && _guessRun is not { Web: true })
            ? Visibility.Collapsed : Visibility.Visible);
        rows.Add(addressRow.Root);

        if (node)
        {
            // A package.json script for ▶, run with the project's package manager.
            var script = new SearchPicker("\uE768", "Search scripts") { Placeholder = "Script", GroupInLabel = false };
            script.Changed += name =>
            {
                if (_filling || name.Length == 0 || NodeProject.ScriptOf(RunNow())?.Script == name) return;
                _edit.RunCommand = NodeProject.ScriptCommand(Manager(), name);
                Changed();
                Fill();
            };
            _fills.Add(() => script.Set(_scripts.Select(x => new SearchPicker.Choice(x.Name, x.Name, Sub: x.Command)).ToList(), NodeProject.ScriptOf(RunNow())?.Script ?? ""));
            rows.Add(Row("Script", _scripts.Count == 0 ? "package.json has none" : "From package.json", script.Root).Root);

            var (managers, pick) = SettingsKit.Segmented(NodeProject.Managers.Select(m => (m, m)).ToList(), Manager(), m =>
            {
                if (_filling || m == Manager()) return;
                _edit.PackageManager = m == _guessManager ? "" : m; // the guess: follows the lock file
                if (NodeProject.ScriptOf(_edit.RunCommand) is not null) _edit.RunCommand = NodeProject.WithManager(_edit.RunCommand, m);
                if (_guessRun is { } g && NodeProject.ScriptOf(g.Command) is not null) _guessRun = g with { Command = NodeProject.WithManager(g.Command, m) };
                if (NodeProject.ScriptOf(_edit.TestCommand) is not null) _edit.TestCommand = NodeProject.WithManager(_edit.TestCommand, m);
                if (NodeProject.ScriptOf(_guessTest) is not null) _guessTest = NodeProject.WithManager(_guessTest, m);
                Changed();
                Fill();
            });
            _fills.Add(() => pick(Manager()));
            rows.Add(Row("Package manager", $"{_guessManager} by its lock file", managers).Root);
        }

        var test = Box("Test command", BoxWidth, () => _edit.TestCommand, v => _edit.TestCommand = v, () => _guessTest.Length > 0 ? _guessTest : "None");
        rows.Add(Row("Tests", "Files ⋯ → Run tests", test, Gutter()).Root);
        return [.. rows];
    }

    // ---- Commands ----------------------------------------------------------------------------------------------------

    // One row per command, kept by its id: Fill adds, removes and re-orders rows, and puts saved text in a box only
    // when it changed, so typing in one never redraws the others.
    private readonly StackPanel _commandList = new() { Spacing = 8 };
    private readonly Dictionary<string, (Grid Row, TextBox Title, TextBox Command, SearchPicker Program, FlagToggle Merge)> _commandRows = new(StringComparer.Ordinal);

    private ProjectCommand? CommandOf(string id) => _edit.Commands.FirstOrDefault(c => c.Id == id);

    private UIElement[] CommandsRows()
    {
        var add = CrewButton("\uE710", "Add", text: true);
        add.Click += (_, _) =>
        {
            var c = new ProjectCommand();
            _edit.Commands.Add(c);
            Changed();
            Fill();
            if (_commandRows.TryGetValue(c.Id, out var row)) row.Title.Focus(FocusState.Programmatic);
        };

        // Found: what the project's files offer, picked one at a time (or all), each added once.
        var found = CrewButton("\uE721", "Found", text: true);
        Hint(found, "From the project's files");
        found.Click += (_, _) =>
        {
            var menu = new MenuFlyout();
            var left = FoundLeft();
            if (left.Count > 1)
            {
                menu.Items.Add(MenuItem("Add all", "\uE710", () => AddFound(left), left.Count.ToString()));
                menu.Items.Add(new MenuFlyoutSeparator());
            }
            foreach (var f in left) menu.Items.Add(MenuItem(f.Title, "\uE756", () => AddFound([f]), f.Command));
            menu.ShowAt(found);
        };
        _fills.Add(() => found.Visibility = FoundLeft().Count > 0 ? Visibility.Visible : Visibility.Collapsed);

        // The AI sets them up: the words go in the Git tab's Ask Claude box (not sent); it uses project_run.
        var ask = CrewButton("\uE99A", "Ask Claude", text: true);
        Hint(ask, "Sets up ▶, tests and commands");
        ask.Click += (_, _) => _host.Ask(
            $"Set up how {_name} runs in Crew. Read the project, then use Crew's project_run tool (get first) to set what ▶ runs " +
            "and where it opens, the test command, and the commands I'd use here (build, lint, migrate, deploy…; merge ones if the " +
            "project merges pull requests in a special way). Keep what's already right, and tell me what you set.");

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(-14, 0, 0, 0), Children = { add, found, ask } };
        _fills.Add(SyncCommands);
        return [new StackPanel { Padding = new Thickness(18, 14, 18, 10), Spacing = 8, Children = { _commandList, bar } }];
    }

    /// <summary>What the project's files offer that isn't here yet.</summary>
    private List<(string Title, string Command)> FoundLeft() =>
        _foundCommands.Where(f => !_edit.Commands.Any(c => c.Command.Trim() == f.Command)).ToList();

    private void AddFound(IEnumerable<(string Title, string Command)> picked)
    {
        foreach (var (title, command) in picked)
            if (!_edit.Commands.Any(c => c.Command.Trim() == command)) _edit.Commands.Add(new ProjectCommand { Title = title, Command = command });
        Changed();
        Fill();
    }

    private void SyncCommands()
    {
        var ids = _edit.Commands.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _commandRows.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            _commandList.Children.Remove(_commandRows[gone].Row);
            _commandRows.Remove(gone);
        }
        for (var i = 0; i < _edit.Commands.Count; i++)
        {
            var c = _edit.Commands[i];
            if (!_commandRows.TryGetValue(c.Id, out var row)) _commandRows[c.Id] = row = CommandRow(c.Id);
            if (row.Title.Text != c.Title) row.Title.Text = c.Title;
            if (row.Command.Text != c.Command) row.Command.Text = c.Command;
            if (row.Program.Selected != c.Program) row.Program.Set(Programs(), c.Program);
            if (row.Merge.IsChecked != c.Merge) row.Merge.IsChecked = c.Merge;
            var at = _commandList.Children.IndexOf(row.Row);
            if (at == i) continue;
            if (at >= 0) _commandList.Children.RemoveAt(at);
            _commandList.Children.Insert(i, row.Row);
        }
    }

    private static List<SearchPicker.Choice> Programs() =>
        CommandRunner.Programs.Select(p => new SearchPicker.Choice(p.Id, p.Label)).ToList();

    /// <summary>A command: its name, its text ("{" offers the inputs), where it runs, Merge, and a bin.</summary>
    private (Grid Row, TextBox Title, TextBox Command, SearchPicker Program, FlagToggle Merge) CommandRow(string id)
    {
        var title = new TextBox { PlaceholderText = "Name" };
        Named(title, "Command name");
        var command = new TextBox { PlaceholderText = "Command", FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") };
        Named(command, "Command");
        var program = new SearchPicker("\uE756", "Search") { Placeholder = "Runs in", GroupInLabel = false };
        program.Set(Programs(), CommandOf(id)?.Program ?? "terminal");
        var programBox = (FrameworkElement)program.Root;
        programBox.Width = 150;
        var merge = new FlagToggle(MergeDialog.Glyph, "Offer on the merge button", CommandOf(id)?.Merge == true);
        MentionPopup.AttachPlaceholders(command, () => CommandRunner.Placeholders(merge.IsChecked == true));
        var remove = IconButton("\uE74D", "Remove");

        title.TextChanged += (_, _) => { if (!_filling && CommandOf(id) is { } c && c.Title != title.Text) { c.Title = title.Text; Changed(); } };
        command.TextChanged += (_, _) => { if (!_filling && CommandOf(id) is { } c && c.Command != command.Text) { c.Command = command.Text; Changed(); } };
        void Hint() => command.PlaceholderText = CommandRunner.IsAgent(program.Selected) ? "First message (optional)" : "Command";
        program.Changed += v =>
        {
            Hint();
            if (_filling || CommandOf(id) is not { } c || c.Program == v) return;
            c.Program = v;
            Changed();
        };
        Hint();
        merge.Toggled += on => { if (CommandOf(id) is { } c) { c.Merge = on; Changed(); } };
        remove.Click += (_, _) =>
        {
            _edit.Commands.RemoveAll(c => c.Id == id);
            Changed();
            Fill();
        };

        var row = new Grid { ColumnSpacing = 8 };
        foreach (var w in new[] { new GridLength(150), new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        FrameworkElement[] cells = [title, command, programBox, merge.Root, remove];
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[i], i);
            row.Children.Add(cells[i]);
        }
        return (row, title, command, program, merge);
    }

    // ---- Defaults for new run configurations ---------------------------------------------------------------------

    private UIElement[] DefaultRows(bool python, bool node)
    {
        var rows = new List<UIElement>();
        if (python)
        {
            var (picker, refresh) = InterpreterPicker.Create("\uE943", "Auto",
                () => [new SearchPicker.Choice("", "Auto", Sub: _venv ?? "python on PATH"), .. _pythons.Select(x => new SearchPicker.Choice(x.Path, x.Label, Sub: x.Path))],
                () => _edit.PythonInterpreter,
                v =>
                {
                    if (_edit.PythonInterpreter == v) return;
                    _edit.PythonInterpreter = v;
                    Changed();
                });
            _fills.Add(refresh);
            rows.Add(Row("Python", "New run configurations start with it", picker).Root);
        }
        if (node)
        {
            var (picker, refresh) = InterpreterPicker.Create("\uE943", "Auto",
                () => [new SearchPicker.Choice("", "Auto", Sub: "node, tsx for TypeScript"), .. InterpreterPicker.NodeRunners],
                () => _edit.NodeRunner,
                v =>
                {
                    if (_edit.NodeRunner == v) return;
                    _edit.NodeRunner = v;
                    Changed();
                });
            _fills.Add(refresh);
            rows.Add(Row("Node runner", "New run configurations start with it", picker).Root);
        }
        return [.. rows];
    }

    // ---- Environment ---------------------------------------------------------------------------------------------

    private UIElement[] EnvironmentRows()
    {
        // The shared environment editor (a run configuration's too), with the lock: a secret stays in Credential Manager.
        var env = _env = new EnvEditor(_repo, Root, () => _edit.EnvFiles, v => _edit.EnvFiles = v, _vars, () =>
            {
                _edit.Variables = _vars.Select(r => r.Var).ToList();
                Changed();
            },
            filesHelp: _envFound.Count > 0 ? "Found " + string.Join(", ", _envFound) : null,
            variablesHelp: "After the files; a locked one stays in Credential Manager",
            secret: name => _store.ProjectSecret(_repo, name), gone: _gone);
        _fills.Add(env.Fill);
        var addFound = CrewButton("\uE710", "Add found", text: true);
        addFound.Click += (_, _) =>
        {
            _edit.EnvFiles = [.. _edit.EnvFiles.Concat(_envFound).Distinct(StringComparer.OrdinalIgnoreCase)];
            Changed();
            Fill();
        };
        _fills.Add(() => addFound.Visibility = _envFound.Any(f => !_edit.EnvFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) ? Visibility.Visible : Visibility.Collapsed);
        env.Files.Under(addFound);
        addFound.HorizontalAlignment = HorizontalAlignment.Left;
        addFound.Margin = new Thickness(-14, 0, 0, 0); // its icon under the row's text, not its padding

        var folder = Box("Working folder", BoxWidth, () => _edit.WorkDir, v => _edit.WorkDir = v, () => "Repository");
        var browse = InterpreterPicker.BrowseButton("Browse", async () =>
        {
            if (await InterpreterPicker.PickFolderAsync() is not { } path) return;
            folder.Text = RepoFileOps.Rel(_repo, path) ?? path;
        });
        var work = Row("Working folder", "Where ▶, Run tests and runs start", folder, browse);
        return [env.Files.Root, env.Variables, work.Root];
    }

    // ---- Terminal, Format, Code ------------------------------------------------------------------------------------

    private UIElement TerminalRow()
    {
        var on = SettingsKit.Switch(new ToggleSwitch(), "Activate tools");
        on.Toggled += (_, _) =>
        {
            if (_filling || on.IsOn == _edit.ActivateTools) return;
            _edit.ActivateTools = on.IsOn;
            Changed();
        };
        _fills.Add(() => on.IsOn = _edit.ActivateTools);
        var what = _venv is not null ? Path.GetFileName(_venv) + " active" : "The project's venv active";
        if (_info.Is(ProjectKinds.Node)) what += ", node_modules/.bin on PATH";
        return Row("Activate tools", what + " in Open in terminal, ▶ and Run tests", on).Root;
    }

    private UIElement[] FormatRows(IReadOnlyList<string> formatters)
    {
        static string Label(string f) => f switch
        {
            "" => "Auto",
            ProjectSettings.Ruff => "Ruff",
            ProjectSettings.Black => "Black",
            ProjectSettings.Prettier => "Prettier",
            _ => f,
        };
        var (choice, pick) = SettingsKit.Segmented(formatters.Select(f => (f, Label(f))).ToList(), _edit.Formatter, f =>
        {
            if (_filling || f == _edit.Formatter) return;
            _edit.Formatter = f;
            Changed();
        });
        _fills.Add(() => pick(formatters.Contains(_edit.Formatter) ? _edit.Formatter : ""));
        var onSave = SettingsKit.Switch(new ToggleSwitch(), "Format on save");
        onSave.Toggled += (_, _) =>
        {
            if (_filling || onSave.IsOn == _edit.FormatOnSave) return;
            _edit.FormatOnSave = onSave.IsOn;
            Changed();
        };
        _fills.Add(() => onSave.IsOn = _edit.FormatOnSave);
        return
        [
            Row("Formatter", "First pick for Format; Auto: the project's own setup", choice).Root,
            Row("Format on save", "Ctrl+S formats first; auto-save doesn't", onSave).Root,
        ];
    }

    private UIElement SourceRow() =>
        Row("Source folders", _ideaRoots.Count > 0 ? "On PYTHONPATH, with PyCharm's " + string.Join(", ", _ideaRoots.Select(r => RepoFileOps.Rel(_repo, r) ?? r)) : "On PYTHONPATH for runs",
            Paths("Add folder", outside: true, () => _edit.SourceFolders, v => _edit.SourceFolders = v)).Root;

    // ---- Files -----------------------------------------------------------------------------------------------------

    private UIElement HiddenRow()
    {
        var row = Row("Hidden", "Left out of Files and search",
            Paths("Add folder", outside: false, () => _hidden, v => _hidden = [.. v.Order(StringComparer.Ordinal)]));
        if (_suggest.Count > 0)
        {
            var suggestions = new PullRequestsPage.WrapRow { Spacing = 4, LineSpacing = 4 };
            foreach (var folder in _suggest)
            {
                var b = CrewButton("\uED1A", folder, text: true);
                Hint(b, "Hide it");
                b.Click += (_, _) =>
                {
                    if (_hidden.Contains(folder)) return;
                    _hidden = [.. _hidden.Append(folder).Order(StringComparer.Ordinal)];
                    Changed();
                    Fill();
                };
                _fills.Add(() => b.Visibility = _hidden.Contains(folder) ? Visibility.Collapsed : Visibility.Visible);
                suggestions.Children.Add(b);
            }
            row.Under(suggestions);
        }
        return row.Root;
    }

    // ---- Colour ----------------------------------------------------------------------------------------------------

    private UIElement ColourRow()
    {
        var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
        var colour = CrewButton("\uE790", "Colour");
        colour.IsEnabled = _name.Length > 0;
        colour.Click += (_, _) => ProjectColorPicker.Show(colour, _name, _colour, hex =>
        {
            _colour = hex;
            Changed();
            Fill();
        });
        var row = Row("Colour", "How it shows on issues, the board and here", dot, colour);
        _fills.Add(() =>
        {
            dot.Background = Theme.B(_colour ?? Theme.Auto(_name));
            row.Help.Text = _colour is null ? "Auto · how it shows on issues, the board and here" : "How it shows on issues, the board and here";
        });
        return row.Root;
    }

    // ---- Saving ------------------------------------------------------------------------------------------------------

    private void Changed() => SetDirty(
        !_edit.SameAs(_saved)
        || !string.Equals(_colour, _colourSaved, StringComparison.OrdinalIgnoreCase)
        || !_hidden.SequenceEqual(_hiddenSaved)
        || _vars.Any(v => v.Typed is not null));

    private void SetDirty(bool dirty)
    {
        if (_dirty == dirty) return;
        _dirty = dirty;
        _save.IsEnabled = dirty;
        DirtyChanged?.Invoke();
    }

    /// <summary>
    /// Save's work: null when it's all kept, else what went wrong (one line). Each step counts as done once it is (the
    /// settings, each secret, ▶ and the colour, Hidden), so Save tried again after a failure does only what's left: a
    /// secret it already moved is never moved again, which would take its value away.
    /// </summary>
    private string? SaveCore()
    {
        _saving = true;
        try { return SaveSteps(); }
        finally { _saving = false; }
    }

    private string? SaveSteps()
    {
        var rows = _vars.Where(r => r.Var.Name.Trim().Length > 0).ToList();
        foreach (var r in rows) r.Var.Name = r.Var.Name.Trim();
        if (EnvEditor.Problem(rows) is { } problem) return problem; // names in any case: Windows and the locker take TOKEN and token as one

        var next = _edit.Copy();
        next.Variables = rows.Select(r => r.Var.Copy()).ToList();
        next.PackageManager = next.PackageManager.Trim();
        next.TestCommand = next.TestCommand.Trim();
        next.RunCommand = next.RunCommand.Trim();
        next.RunAddress = next.RunAddress.Trim();
        next.PythonInterpreter = next.PythonInterpreter.Trim();
        next.NodeRunner = next.NodeRunner.Trim();
        next.WorkDir = next.WorkDir.Trim();
        next.Normalize();
        foreach (var path in next.EnvFiles.Concat(next.SourceFolders).Prepend(next.WorkDir))
            if (RepoFileOps.PathProblem(path) is { } bad) return bad; // "C:x", "NUL": not a path Crew can use

        // 1. The settings, in the run configurations' file, with where each secret's value is now (names only): until
        // the values are all moved, runs read them through it, and the tab finishes the Save when it opens again.
        foreach (var v in _saved.Variables.Where(v => v.Secret)) _gone.Add(v.Name); // removed below unless a secret still answers to it
        var runs = _store.For(_repo);
        var (was, wasJournal) = (runs.Project, runs.SecretSave);
        runs.Project = next.Copy();
        runs.SecretSave = ProjectSecrets.Journal(_vars, _gone);
        if (!_store.Save(_repo))
        {
            (runs.Project, runs.SecretSave) = (was, wasJournal);
            return "Couldn't save the project settings";
        }
        _saved = next.Copy();

        // 2. Secret values, in Credential Manager (a renamed one moves; one no longer secret, or gone, is removed), the
        // journal kept up to date after each step and cleared at the end.
        try
        {
            ProjectSecrets.Save(_store, _repo, _vars, _gone);
        }
        catch (IOException ex)
        {
            return First(ex.Message);
        }
        catch (Exception ex)
        {
            return "Couldn't keep a secret in Credential Manager: " + First(ex.Message);
        }

        // 3. The colour, in Settings (the same entry Settings → Projects shows).
        if (!string.Equals(_colour, _colourSaved, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var colour = _colour;
                AppHost.Instance.SaveProjectEdits(s =>
                {
                    if (colour is null) s.ProjectColors.Remove(_name);
                    else s.ProjectColors[_name] = colour;
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "Couldn't save the settings: " + First(ex.Message);
            }
        }
        _colourSaved = _colour;

        // 4. The hidden folders, Files' own list: only what was added and removed here, onto the list as it is now (a
        // Hide or Unhide in Files meanwhile stays).
        if (!_hidden.SequenceEqual(_hiddenSaved)) _host.SetHidden(SettingsEdit.Apply(_host.Hidden(), _hiddenSaved, _hidden, StringComparer.Ordinal));
        _hiddenSaved = SortedHidden();
        _hidden = [.. _hiddenSaved];

        // All kept: what shows is what's saved.
        if (_env is not null) _env.Saved(); // rows with no name go, a secret kept shows as Saved
        else _vars.RemoveAll(r => r.Var.Name.Trim().Length == 0);
        _edit = next.Copy();
        _edit.Variables = _vars.Select(r => r.Var).ToList();
        Fill();
        SetDirty(false);
        _host.Saved();
        return null;
    }

    private static string First(string text) => text.Split('\n')[0].Trim();
}
