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
    }

    /// <summary>A variable as edited (<see cref="VariableEdit"/>: the name its secret is kept under now, a secret value typed) and its row.</summary>
    private sealed class VarRow
    {
        public required VariableEdit Edit;
        public ProjectVariable Var => Edit.Var;
        public string? Kept { get => Edit.Kept; set => Edit.Kept = value; }
        public string? Typed { get => Edit.Typed; set => Edit.Typed = value; }
        public FrameworkElement Root = null!;
        public TextBox NameBox = null!;
        public Action Show = () => { };
    }

    private readonly string _repo;
    /// <summary>The folder's name: the project's name in Settings (its colour is kept under it).</summary>
    private readonly string _name;
    private readonly RunConfigStore _store;
    private readonly Host _host;

    // As saved, and as edited here.
    private ProjectSettings _saved = new();
    private ProjectSettings _edit = new();
    private string _runSaved = "", _run = "";
    private string? _colourSaved, _colour;
    private List<string> _hiddenSaved = [], _hidden = [];
    private readonly List<VarRow> _vars = [];
    /// <summary>Secret names to take out of Credential Manager at the next Save (a removed variable's), until done.</summary>
    private readonly HashSet<string> _gone = new(ProjectSecrets.Names);
    private bool _dirty, _filling, _looked, _saving;
    private string? _pendingSection;

    // What the project has, read the first time the tab shows (off the UI thread).
    private ProjectInfo _info = new(ProjectKinds.None, "project");
    private IReadOnlyList<(string Path, string Label)> _pythons = [];
    private IReadOnlyList<(string Name, string Command)> _scripts = [];
    private string _guessManager = NodeProject.Npm;
    private string _guessTest = "";
    private IReadOnlyList<string> _envFound = [];
    private IReadOnlyList<string> _ideaRoots = [];
    private IReadOnlyList<string> _suggest = [];
    private string? _venv;

    private readonly Border _headHost = new();
    private readonly TextBlock _sub;
    private readonly Button _save;
    private readonly Border _tabsHost = new();
    private readonly Grid _body = new();
    private readonly StackPanel _column = new() { MaxWidth = 820, Padding = new Thickness(28, 4, 28, 28), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly List<Action> _fills = [];
    private readonly Dictionary<string, FrameworkElement> _sections = new(StringComparer.OrdinalIgnoreCase);
    private readonly StackPanel _varsPanel = new() { Spacing = 6, Padding = new Thickness(18, 0, 18, 12) };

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

        var top = new StackPanel { MaxWidth = 820, Padding = new Thickness(28, 18, 28, 4), Spacing = 10, HorizontalAlignment = HorizontalAlignment.Stretch, Children = { _headHost, _tabsHost } };
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.Children.Add(top);
        Grid.SetRow(_body, 1);
        Root.Children.Add(_body);
        // Skeleton until what the project has is read.
        _body.Children.Add(new StackPanel { MaxWidth = 820, Padding = new Thickness(28, 18, 28, 28), HorizontalAlignment = HorizontalAlignment.Stretch, Children = { SkeletonLines(8) } });

        LoadSaved();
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

    public void Closed() { }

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
        _vars.Clear();
        foreach (var v in _edit.Variables) _vars.Add(new VarRow { Edit = new VariableEdit { Var = v, Kept = v.Secret ? v.Name : null } });
        LoadOutside();
    }

    /// <summary>What other places keep: the ▶ command and colour (Settings), the hidden folders (Files).</summary>
    private void LoadOutside()
    {
        var s = AppHost.Instance.Settings;
        _runSaved = _run = ProjectRuns.OwnRun(s.ProjectCommands, _repo)?.Command.Trim() ?? "";
        _colourSaved = _colour = s.ProjectColors.TryGetValue(_name, out var hex) ? hex : null;
        _hiddenSaved = SortedHidden();
        _hidden = [.. _hiddenSaved];
    }

    private List<string> SortedHidden() => [.. _host.Hidden().Where(h => h.Length > 0).Order(StringComparer.Ordinal)];

    private async Task LookAsync()
    {
        var (repo, picked, hidden, settings) = (_repo, _edit.PackageManager, _hidden.ToList(), _edit.Copy());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var look = await Task.Run(() =>
            {
                var info = ProjectDetector.Detect(repo);
                var package = Read(Path.Combine(repo, "package.json"));
                var guess = NodeProject.GuessManager(repo, File.Exists, package);
                var manager = picked.Length > 0 && NodeProject.Managers.Contains(picked) ? picked : guess;
                var pythons = info.Is(ProjectKinds.Python)
                    ? RunConfigs.PythonInterpreters(repo, Directory.Exists(repo) ? Directory.EnumerateDirectories(repo).Select(d => Path.GetFileName(d)!) : [],
                        File.Exists, CodeFormat.OnPath, Environment.GetEnvironmentVariable("VIRTUAL_ENV"))
                    : [];
                return (Info: info, Guess: guess, Pythons: pythons, Scripts: NodeProject.Scripts(package),
                    Test: ProjectRuns.GuessTest(repo, info, Read, manager), Env: ProjectDetector.EnvFiles(repo),
                    Idea: GitPage.SourceRoots(repo), Suggest: ProjectDetector.HideSuggestions(repo, info, hidden),
                    Venv: ProjectRuns.Tools(repo, settings, f => File.Exists(f) || Directory.Exists(f)).Venv);
            });
            (_info, _guessManager, _pythons, _scripts, _guessTest, _envFound, _ideaRoots, _suggest, _venv) =
                (look.Info, look.Guess, look.Pythons, look.Scripts, look.Test, look.Env, look.Idea, look.Suggest, look.Venv);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("project settings: look: " + ex.Message); }
        Build();
        Fill();
        Log.Write($"timing: project settings: {_name} read and drawn in {watch.ElapsedMilliseconds} ms");
        if (_pendingSection is { } section) Root.DispatcherQueue.TryEnqueue(() => Show(section));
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

    /// <summary>A list as chips (the shared ChipList) with Browse for a folder or file in the repo.</summary>
    private UIElement[] Chips(string placeholder, Func<List<string>> read, Action<List<string>> write, bool folder)
    {
        var backing = new TextBox();
        var chips = new ChipList(backing, placeholder, width: 300);
        backing.TextChanged += (_, _) =>
        {
            var list = backing.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.SequenceEqual(read())) return;
            write(list);
            Changed();
        };
        _fills.Add(() =>
        {
            var text = string.Join(", ", read());
            if (backing.Text != text) backing.Text = text;
        });
        var browse = InterpreterPicker.BrowseButton("Browse", async () =>
        {
            var path = folder ? await InterpreterPicker.PickFolderAsync() : await InterpreterPicker.PickFileAsync(["*"]);
            if (path is null) return;
            if (RepoFileOps.Rel(_repo, path) is not { Length: > 0 } rel)
            {
                Toast(Root, "Pick one inside the repository", error: true);
                return;
            }
            backing.Text = string.Join(", ", read().Append(rel).Distinct(StringComparer.OrdinalIgnoreCase));
        });
        return [chips.Root, browse];
    }

    // ---- Run -----------------------------------------------------------------------------------------------------

    private string Manager() => _edit.PackageManager is { Length: > 0 } m && NodeProject.Managers.Contains(m) ? m : _guessManager;

    private UIElement[] RunRows(bool node)
    {
        var rows = new List<UIElement>();
        var run = Box("Run command", 360, () => _run, v => _run = v, () =>
            ProjectCommand.RunFor(AppHost.Instance.Settings.ProjectCommands.Where(c => c.ForCurrentProject), _repo)?.Command is { Length: > 0 } any ? any : "None");
        var commands = ToolButton("\uE713", "Settings → Commands");
        commands.Click += (_, _) => App.ShowSettings("Commands");
        var runRow = Row("▶ Run", "What ▶ runs, in the project's folder", run, commands);
        _fills.Add(() =>
        {
            var own = ProjectRuns.OwnRun(AppHost.Instance.Settings.ProjectCommands, _repo);
            runRow.Help.Text = own is { Program: { Length: > 0 } program } && program != "terminal"
                ? $"What ▶ runs, in {CommandRunner.Label(program)}" : "What ▶ runs, in a terminal";
        });
        rows.Add(runRow.Root);

        if (node)
        {
            // A package.json script for ▶, run with the project's package manager.
            var script = new SearchPicker("\uE768", "Search scripts") { Placeholder = "Script", GroupInLabel = false };
            script.Changed += name =>
            {
                if (_filling || name.Length == 0 || NodeProject.ScriptOf(_run)?.Script == name) return;
                _run = NodeProject.ScriptCommand(Manager(), name);
                Changed();
                Fill();
            };
            _fills.Add(() => script.Set(_scripts.Select(x => new SearchPicker.Choice(x.Name, x.Name, Sub: x.Command)).ToList(), NodeProject.ScriptOf(_run)?.Script ?? ""));
            rows.Add(Row("Script", _scripts.Count == 0 ? "package.json has none" : "From package.json", script.Root).Root);

            var (managers, pick) = SettingsKit.Segmented(NodeProject.Managers.Select(m => (m, m)).ToList(), Manager(), m =>
            {
                if (_filling || m == Manager()) return;
                _edit.PackageManager = m == _guessManager ? "" : m; // the guess: follows the lock file
                if (NodeProject.ScriptOf(_run) is not null) _run = NodeProject.WithManager(_run, m);
                if (NodeProject.ScriptOf(_edit.TestCommand) is not null) _edit.TestCommand = NodeProject.WithManager(_edit.TestCommand, m);
                if (NodeProject.ScriptOf(_guessTest) is not null) _guessTest = NodeProject.WithManager(_guessTest, m);
                Changed();
                Fill();
            });
            _fills.Add(() => pick(Manager()));
            rows.Add(Row("Package manager", $"{_guessManager} by its lock file", managers).Root);
        }

        var test = Box("Test command", 360, () => _edit.TestCommand, v => _edit.TestCommand = v, () => _guessTest.Length > 0 ? _guessTest : "None");
        rows.Add(Row("Tests", "Files ⋯ → Run tests", test).Root);
        return [.. rows];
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
        var files = Row(".env files", _envFound.Count > 0 ? "Found " + string.Join(", ", _envFound) : "Read in order, later ones win",
            Chips("Add file", () => _edit.EnvFiles, v => _edit.EnvFiles = v, folder: false));
        var addFound = CrewButton("\uE710", "Add found", text: true);
        addFound.Click += (_, _) =>
        {
            _edit.EnvFiles = [.. _edit.EnvFiles.Concat(_envFound).Distinct(StringComparer.OrdinalIgnoreCase)];
            Changed();
            Fill();
        };
        _fills.Add(() => addFound.Visibility = _envFound.Any(f => !_edit.EnvFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) ? Visibility.Visible : Visibility.Collapsed);
        files.Under(addFound);
        addFound.HorizontalAlignment = HorizontalAlignment.Left;

        var add = CrewButton("\uE710", "Add");
        add.Click += (_, _) =>
        {
            var v = new ProjectVariable();
            _edit.Variables.Add(v);
            var row = AddVarRow(new VarRow { Edit = new VariableEdit { Var = v } });
            Changed();
            row.NameBox.Focus(FocusState.Programmatic);
        };
        var variables = Row("Variables", "After the files; a locked one stays in Credential Manager", add);
        foreach (var r in _vars) AddVarRow(r);
        var varsBlock = new StackPanel { Children = { variables.Root, _varsPanel } };

        var folder = Box("Working folder", 300, () => _edit.WorkDir, v => _edit.WorkDir = v, () => "Repository");
        var browse = InterpreterPicker.BrowseButton("Browse", async () =>
        {
            if (await InterpreterPicker.PickFolderAsync() is not { } path) return;
            folder.Text = RepoFileOps.Rel(_repo, path) ?? path;
        });
        var work = Row("Working folder", "Where ▶, Run tests and runs start", folder, browse);
        return [files.Root, varsBlock, work.Root];
    }

    /// <summary>A variable's row: name, value (hidden), lock (kept in Credential Manager), remove. Built once, kept.</summary>
    private VarRow AddVarRow(VarRow r)
    {
        var p = Theme.Current;
        if (!_vars.Contains(r)) _vars.Add(r);
        var name = new TextBox { Text = r.Var.Name, PlaceholderText = "NAME", FontFamily = SettingsKit.Mono, Width = 200 };
        Named(name, "Variable name");
        r.NameBox = name;
        var value = new PasswordBox { PasswordRevealMode = PasswordRevealMode.Peek, MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Stretch };
        Named(value, "Value");
        var lockIcon = new FontIcon { FontSize = 13 };
        var lockButton = ToolButton(lockIcon, "Secret");
        var remove = ToolButton("\uE74D", "Remove");

        r.Show = () =>
        {
            var was = _filling;
            _filling = true;
            try
            {
                var shown = r.Var.Secret ? r.Typed ?? "" : r.Var.Value;
                if (value.Password != shown) value.Password = shown;
                value.PlaceholderText = r.Var.Secret && r.Kept is not null && r.Typed is null ? "Saved" : "Value";
            }
            finally { _filling = was; }
            lockIcon.Glyph = r.Var.Secret ? "\uE72E" : "\uE785";
            lockIcon.Foreground = Theme.B(r.Var.Secret ? p.AccentText : p.Text2);
            Named(lockButton, r.Var.Secret ? "Secret: in Credential Manager" : "Keep in Credential Manager");
        };
        name.TextChanged += (_, _) =>
        {
            if (name.Text == r.Var.Name) return;
            r.Var.Name = name.Text;
            Changed();
        };
        value.PasswordChanged += (_, _) =>
        {
            if (_filling) return;
            if (r.Var.Secret) r.Typed = value.Password.Length > 0 ? value.Password : null; // cleared: the saved one stays
            else r.Var.Value = value.Password;
            r.Show();
            Changed();
        };
        lockButton.Click += (_, _) =>
        {
            if (!r.Var.Secret)
            {
                // Into the locker at Save; the settings file keeps no value.
                r.Typed = r.Var.Value.Length > 0 ? r.Var.Value : null;
                r.Var.Value = "";
                r.Var.Secret = true;
            }
            else
            {
                r.Var.Value = r.Typed ?? (r.Kept is { } kept ? _store.ProjectSecret(_repo, kept) ?? "" : "");
                r.Typed = null;
                r.Var.Secret = false;
            }
            r.Show();
            Changed();
        };
        remove.Click += (_, _) =>
        {
            if (r.Kept is { } kept) _gone.Add(kept); // its secret goes at Save
            _vars.Remove(r);
            _edit.Variables.Remove(r.Var);
            _varsPanel.Children.Remove(r.Root);
            Changed();
        };

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(name);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        Grid.SetColumn(lockButton, 2);
        grid.Children.Add(lockButton);
        Grid.SetColumn(remove, 3);
        grid.Children.Add(remove);
        r.Root = grid;
        r.Show();
        _varsPanel.Children.Add(grid);
        return r;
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
            Chips("Add folder", () => _edit.SourceFolders, v => _edit.SourceFolders = v, folder: true)).Root;

    // ---- Files -----------------------------------------------------------------------------------------------------

    private UIElement HiddenRow()
    {
        var row = Row("Hidden", "Left out of Files and search",
            Chips("Add folder", () => _hidden, v => _hidden = [.. v.Order(StringComparer.Ordinal)], folder: true));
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
        || _run.Trim() != _runSaved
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
        if (ProjectSecrets.Twice(rows.Select(r => r.Var.Name)) is { } twice) // in any case: Windows and the locker take TOKEN and token as one
            return $"Two variables are named {twice}";

        var next = _edit.Copy();
        next.Variables = rows.Select(r => r.Var.Copy()).ToList();
        next.PackageManager = next.PackageManager.Trim();
        next.TestCommand = next.TestCommand.Trim();
        next.PythonInterpreter = next.PythonInterpreter.Trim();
        next.NodeRunner = next.NodeRunner.Trim();
        next.WorkDir = next.WorkDir.Trim();
        next.Normalize();

        // 1. The settings, in the run configurations' file.
        var runs = _store.For(_repo);
        var was = runs.Project;
        runs.Project = next.Copy();
        if (!_store.Save(_repo))
        {
            runs.Project = was;
            return "Couldn't save the project settings";
        }
        foreach (var v in _saved.Variables.Where(v => v.Secret)) _gone.Add(v.Name); // removed below unless a secret still answers to it
        _saved = next.Copy();

        // 2. Secret values, in Credential Manager (a renamed one moves; one no longer secret, or gone, is removed).
        try
        {
            ProjectSecrets.Keep(_store, _repo, _vars.Select(r => r.Edit).ToList(), _gone);
        }
        catch (Exception ex)
        {
            return "Couldn't keep a secret in Credential Manager: " + First(ex.Message);
        }

        // 3. ▶ and the colour, in Settings (the same entries Settings → Commands and Projects show).
        var run = _run.Trim();
        var (runChanged, colourChanged) = (run != _runSaved, !string.Equals(_colour, _colourSaved, StringComparison.OrdinalIgnoreCase));
        if (runChanged || colourChanged)
        {
            try
            {
                var colour = _colour;
                AppHost.Instance.SaveProjectEdits(s =>
                {
                    if (runChanged) ProjectRuns.SetRun(s.ProjectCommands, _repo, run);
                    if (!colourChanged) return;
                    if (colour is null) s.ProjectColors.Remove(_name);
                    else s.ProjectColors[_name] = colour;
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "Couldn't save the settings: " + First(ex.Message);
            }
        }
        _runSaved = _run = run;
        _colourSaved = _colour;

        // 4. The hidden folders, Files' own list: only what was added and removed here, onto the list as it is now (a
        // Hide or Unhide in Files meanwhile stays).
        if (!_hidden.SequenceEqual(_hiddenSaved)) _host.SetHidden(SettingsEdit.Apply(_host.Hidden(), _hiddenSaved, _hidden, StringComparer.Ordinal));
        _hiddenSaved = SortedHidden();
        _hidden = [.. _hiddenSaved];

        // All kept: what shows is what's saved.
        foreach (var r in _vars.Where(r => r.Var.Name.Trim().Length == 0).ToList())
        {
            _vars.Remove(r);
            _varsPanel.Children.Remove(r.Root);
        }
        _edit = next.Copy();
        _edit.Variables = _vars.Select(r => r.Var).ToList();
        foreach (var r in _vars) r.Show();
        Fill();
        SetDirty(false);
        _host.Saved();
        return null;
    }

    private static string First(string text) => text.Split('\n')[0].Trim();
}
