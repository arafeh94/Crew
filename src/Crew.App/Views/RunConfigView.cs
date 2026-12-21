using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Projects;
using Crew.Core.Runs;
using Crew.Core.Sql;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's Run configuration tab: a file's ways to run on the left (New, Duplicate, Rename, Delete; the one used
/// last first: plain Run uses it), the picked one's form on the right. A program's: what runs it (Python's interpreter
/// from the project's venvs, or any), its arguments, working folder, .env files and variables. A .sql file's: the
/// database (the repo's connections, the ones the project names, or a new one, with its form and Test), how it runs,
/// the row limit, commit or roll back, a time limit. Edits stay here until Save (Run and closing the tab save first);
/// the tab shows ● meanwhile. Delete and Remove ask in place first. Database passwords go to the credential locker,
/// never to the configurations' file.
/// </summary>
internal sealed class RunConfigView : ITabPage
{
    /// <summary>Run configurations' icon (sliders): the tab, Run with….</summary>
    public const string Glyph = "\uE9E9";
    public const string DatabaseGlyph = SqlResultsView.Glyph;

    public static string KindGlyph(string kind) => kind == RunKinds.Sql ? DatabaseGlyph : "\uE768";

    /// <summary>A configuration in a few words: its database (and environment), or what runs it.</summary>
    public static string Describe(RunConfig c, RepoRuns runs) => Describe(c, runs.Connections);

    private static string Describe(RunConfig c, IReadOnlyList<SqlConnectionInfo> connections)
    {
        string More(string s) => c.Args.Trim().Length > 0 ? s + " " + c.Args.Trim() : s;
        return c.Kind switch
        {
            RunKinds.Sql => connections.FirstOrDefault(x => x.Id == c.Connection) is { } x
                ? x.Name + (x.Environment.Length > 0 ? " · " + x.Environment : "") : "No database",
            RunKinds.Python => More(ProgramName(c.Interpreter, "python") + (c.TestRunner is "pytest" or "unittest" ? " · " + c.TestRunner : "")),
            RunKinds.Node => More(ProgramName(c.Interpreter, "node")),
            RunKinds.PowerShell => More(ProgramName(c.Interpreter, "powershell")),
            RunKinds.Shell => More(ProgramName(c.Interpreter, "bash")),
            RunKinds.Go => More("go run"),
            _ => More(RunKinds.Label(c.Kind)),
        };
    }

    /// <summary>A program's short name (<see cref="InterpreterPicker.Name"/>).</summary>
    private static string ProgramName(string program, string fallback) => InterpreterPicker.Name(program, fallback);

    private readonly string _repo;
    private string _file;
    private readonly RunConfigStore _store;
    /// <summary>The file's configurations and the repo's connections as edited here (copies: the store's change at Save).</summary>
    private readonly List<RunConfig> _configs;
    private List<SqlConnectionInfo> _connections;
    /// <summary>Passwords typed, by connection, until Save puts them in the credential locker ("" removes one).</summary>
    private readonly Dictionary<string, string> _passwords = [];
    private readonly HashSet<string> _removed = [];
    private IReadOnlyList<FoundConnection> _found = [];
    private IReadOnlyList<(string Path, string Label)> _pythons = [];
    private bool _looked, _lookDone, _filling, _saving, _dirty;
    private string? _picked;
    /// <summary>The configuration whose row shows the picked mark: a pick changes only that row and the new one.</summary>
    private string? _marked;
    /// <summary>A row's name being renamed in place.</summary>
    private InlineRename? _renaming;

    private readonly Dictionary<string, Row> _rows = [];
    private readonly Dictionary<string, Form> _forms = [];
    /// <summary>A program configuration's environment editor and its variables' rows, by configuration (its form's).</summary>
    private readonly Dictionary<string, (EnvEditor Editor, List<VariableEdit> Rows)> _envs = [];
    private readonly StackPanel _list = new() { Spacing = 2, Padding = new Thickness(8, 0, 8, 12) };
    private readonly Border _formHost = new();
    /// <summary>The list's header (Configurations, New …): where a close that couldn't save asks when no form shows.</summary>
    private readonly Border _listHead = new();
    private readonly List<Button> _saveButtons = [];
    private readonly Button _duplicate, _rename, _delete;
    private FrameworkElement? _empty;

    public Grid Root { get; } = new();
    public bool Dirty => _dirty;
    public event Action? DirtyChanged;
    /// <summary>Saved: the file's Run may say something else now (Run tests).</summary>
    public event Action? Saved;
    /// <summary>Run picked (after Save): the configuration, as kept.</summary>
    public Action<RunConfig>? Run { get; set; }

    private sealed class Row
    {
        public required Border Root;
        public required Grid Mark;
        public required TextBlock Name, Sub;
        /// <summary>What it shows (its name, the line under it and that line's colour): a repaint that changes nothing is skipped.</summary>
        public (string Name, string Sub, string Tone)? Shown;
    }

    /// <summary>
    /// Gives its child exactly the width it has. A form row wider than the tab made the form ask for its whole
    /// MaxWidth, and WinUI then laid the view out at that width and cut its right side off (the SQL form in a narrow
    /// tab): bounded here, the form fits and its rows fit in it.
    /// </summary>
    /// <summary>A form's column at most: wider, its rows' labels and controls drift too far apart.</summary>
    private const double ColumnWidth = 820;

    private sealed class FitWidth : Panel
    {
        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
        {
            var size = new Windows.Foundation.Size();
            foreach (var child in Children)
            {
                if (child is FrameworkElement fe) fe.MaxWidth = double.IsInfinity(available.Width) ? double.PositiveInfinity : available.Width;
                child.Measure(available);
                size.Width = Math.Max(size.Width, child.DesiredSize.Width);
                size.Height = Math.Max(size.Height, child.DesiredSize.Height);
            }
            if (!double.IsInfinity(available.Width)) size.Width = Math.Min(size.Width, available.Width);
            return size;
        }

        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size final)
        {
            foreach (var child in Children) child.Arrange(new Windows.Foundation.Rect(0, 0, final.Width, final.Height));
            return final;
        }
    }

    private sealed class Form
    {
        public required FrameworkElement Root;
        public required TextBlock Title;
        public required TextBlock Sub;
        /// <summary>The form's header (name, Save, Run): where a close that couldn't save asks.</summary>
        public required Border Head;
        /// <summary>Shows the configuration's values again (a connection changed in another form, lists read).</summary>
        public required Action Fill;
    }

    public RunConfigView(string repo, string file, RunConfigStore store)
    {
        (_repo, _file, _store) = (repo, file, store);
        var runs = store.For(repo);
        _configs = runs.For(file).Select(c => c.Copy()).ToList();
        _connections = runs.Connections.Select(c => c.Copy()).ToList();
        store.Changed += StoreChanged;

        var p = Theme.Current;
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: the configurations, with New, Duplicate, Rename, Delete over them.
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        Button Tool(string glyph, string name, Action run)
        {
            var b = ToolButton(glyph, name);
            b.Click += (_, _) => run();
            tools.Children.Add(b);
            return b;
        }
        Tool("\uE710", "New", AddNew);
        _duplicate = Tool("\uE8C8", "Duplicate", Duplicate);
        _rename = Tool("\uE8AC", "Rename", Rename);
        _delete = Tool("\uE74D", "Delete", Delete);
        var head = new Grid { Padding = new Thickness(16, 10, 8, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = SettingsKit.SectionLabel("Configurations");
        label.Margin = new Thickness(0);
        label.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(label);
        Grid.SetColumn(tools, 1);
        head.Children.Add(tools);
        _listHead.Child = head;
        var listScroll = new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var left = new Grid { BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 1, 0) };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(listScroll, 1);
        left.Children.Add(_listHead);
        left.Children.Add(listScroll);
        Root.Children.Add(left);
        Grid.SetColumn(_formHost, 1);
        Root.Children.Add(_formHost);

        foreach (var c in _configs) _list.Children.Add(BuildRow(c).Root);
        _picked = _configs.FirstOrDefault()?.Id;
        ShowPicked();
    }

    // ---- What the Git tab asks -----------------------------------------------------------------------------------

    /// <summary>The tab shows: the venvs and the project's databases are read the first time (off the UI thread).</summary>
    public void Shown()
    {
        if (_looked) return;
        _looked = true;
        _ = LookAsync();
    }

    private async Task LookAsync()
    {
        var repo = _repo;
        var kind = RunKinds.Of(_file);
        try
        {
            if (kind == RunKinds.Python)
                _pythons = await Task.Run(() => RunConfigs.PythonInterpreters(repo,
                    Directory.Exists(repo) ? Directory.EnumerateDirectories(repo).Select(d => Path.GetFileName(d)!) : [],
                    File.Exists, CodeFormat.OnPath, Environment.GetEnvironmentVariable("VIRTUAL_ENV")));
            if (kind == RunKinds.Sql)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                _found = await Task.Run(() => SqlDiscovery.Find(repo));
                Log.Write($"timing: sql: {_found.Count} databases found in {Path.GetFileName(repo.TrimEnd('\\', '/'))} in {watch.ElapsedMilliseconds} ms");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("run configs: look: " + ex.Message); }
        _lookDone = true; // the pickers lose their skeleton row
        FillPicked();
    }

    /// <summary>Picks a configuration (Run with… → Edit, a run that needs one).</summary>
    public void Select(string id)
    {
        if (_configs.All(c => c.Id != id)) return;
        _picked = id;
        ShowPicked();
    }

    /// <summary>A new configuration, from what the project has (Python in its venv …); a .sql file's needs its database.</summary>
    public void AddNew()
    {
        var c = Crew.Core.Projects.ProjectRuns.Detect(_repo, _file, File.Exists, CodeFormat.OnPath, _store.For(_repo).Project) // the project's defaults
            ?? new RunConfig { File = _file, Kind = RunKinds.Of(_file) ?? "", Name = RepoFileOps.NameOf(_file) };
        c.Name = FreeName(c.Name);
        Add(c, _configs.Count);
    }

    /// <summary>Ctrl+Shift+F10 or Run: saves, then runs the picked configuration.</summary>
    public void RunPicked()
    {
        if (Picked() is not { } c) return;
        if (_dirty && !Save()) return;
        if (_store.For(_repo).Configs.FirstOrDefault(x => x.Id == c.Id) is { } kept) Run?.Invoke(kept);
    }

    /// <summary>The file moved or was renamed: its configurations follow (the store's moved already).</summary>
    public void Moved(string rel)
    {
        foreach (var c in _configs) c.File = rel;
        _file = rel;
        foreach (var (id, form) in _forms) if (_configs.FirstOrDefault(c => c.Id == id) is { } c) form.Sub.Text = SubTitle(c);
    }

    /// <summary>The tab closed.</summary>
    public void Closed() => _store.Changed -= StoreChanged;

    /// <summary>
    /// Puts the edits in the store: the file's configurations, the repo's connections, the passwords typed (in the
    /// credential locker). False: the file couldn't be written (said).
    /// </summary>
    public bool Save()
    {
        if (SaveCore() is not { } error) return true;
        Toast(Root, error, error: true);
        return false;
    }

    /// <summary>
    /// The tab closes: its edits are saved, as a file's are. False: they couldn't be, and the tab stays open with why in
    /// its header, Discard (<paramref name="discard"/>: closes it without them) and Cancel.
    /// </summary>
    public bool SaveOnClose(Action discard)
    {
        if (!_dirty || SaveCore() is not { } error) return true;
        _ = AskDiscardAsync(error, discard);
        return false;
    }

    private async Task AskDiscardAsync(string error, Action discard)
    {
        var host = _picked is { } id && _forms.TryGetValue(id, out var form) ? form.Head : _listHead;
        if (await InlineConfirm.InPlaceAsync(host, error, "Discard")) discard();
    }

    /// <summary>Save's work: null when it's all kept, else what went wrong (one line).</summary>
    private string? SaveCore()
    {
        foreach (var c in _configs)
        {
            if (_envs.TryGetValue(c.Id, out var e) && EnvEditor.Problem(e.Rows) is { } problem) return $"{c.Name}: {problem}";
            foreach (var path in c.EnvFiles.Prepend(c.WorkDir))
                if (RepoFileOps.PathProblem(path) is { } bad) return $"{c.Name}: {bad}"; // "C:x", "NUL": not a path Crew can use
        }
        var runs = _store.For(_repo);
        // What the store had: back in it when the file can't be written (so a close that then discards leaves it so).
        var (configsWere, connectionsWere) = (runs.Configs.ToList(), runs.Connections.ToList());
        var before = runs.Configs.Where(c => SameFile(c.File)).ToDictionary(c => c.Id);
        runs.Configs.RemoveAll(c => SameFile(c.File));
        foreach (var c in _configs)
        {
            if (c.Name.Trim().Length == 0) c.Name = FreeName(RepoFileOps.NameOf(_file));
            var copy = c.Copy();
            // It ran meanwhile (Run with…): that stays its last use.
            if (before.TryGetValue(c.Id, out var old) && old.LastUsed > copy.LastUsed) copy.LastUsed = c.LastUsed = old.LastUsed;
            runs.Configs.Add(copy);
        }
        foreach (var id in _removed) runs.Connections.RemoveAll(x => x.Id == id);
        foreach (var x in _connections)
        {
            var at = runs.Connections.FindIndex(o => o.Id == x.Id);
            if (at >= 0) runs.Connections[at] = x.Copy();
            else runs.Connections.Add(x.Copy());
        }
        _saving = true;
        bool written;
        try { written = _store.Save(_repo); }
        finally { _saving = false; }
        if (!written)
        {
            runs.Configs.Clear();
            runs.Configs.AddRange(configsWere);
            runs.Connections.Clear();
            runs.Connections.AddRange(connectionsWere);
            return "Couldn't save the run configurations";
        }
        // The passwords once the connections are kept (a retry sets them again; the tab stays unsaved meanwhile).
        try
        {
            foreach (var id in _removed) _store.SetPassword(id, null);
            foreach (var (id, password) in _passwords) if (!_removed.Contains(id)) _store.SetPassword(id, password);
        }
        catch (Exception ex)
        {
            return "Couldn't keep the password in the credential locker: " + ex.Message;
        }
        _passwords.Clear();
        _removed.Clear();
        foreach (var (editor, _) in _envs.Values) editor.Saved(); // rows with no name go
        SetDirty(false);
        FillPicked(); // a password now saved shows as Saved
        Saved?.Invoke();
        return null;
    }

    private bool SameFile(string file) => string.Equals(file, _file, StringComparison.OrdinalIgnoreCase);

    /// <summary>Saved elsewhere (another file's tab, a connection, a run): taken in here unless this one has edits.</summary>
    private void StoreChanged(string repo)
    {
        if (_saving || _dirty || !string.Equals(repo, _repo, StringComparison.OrdinalIgnoreCase)) return;
        Root.DispatcherQueue.TryEnqueue(() =>
        {
            if (_dirty) return;
            var runs = _store.For(_repo);
            _connections = runs.Connections.Select(c => c.Copy()).ToList();
            foreach (var c in _configs)
                if (runs.Configs.FirstOrDefault(x => x.Id == c.Id) is { } kept) c.LastUsed = kept.LastUsed;
            // Only the rows whose line changed (their connection's name or environment): PaintRow skips the others.
            foreach (var c in _configs) if (_rows.TryGetValue(c.Id, out var row)) PaintRow(row, c);
            FillPicked();
        });
    }

    // ---- The list ------------------------------------------------------------------------------------------------

    private RunConfig? Picked() => _configs.FirstOrDefault(c => c.Id == _picked);

    private string FreeName(string wanted)
    {
        var taken = _configs.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(wanted)) return wanted;
        for (var n = 2; ; n++)
            if (!taken.Contains($"{wanted} ({n})")) return $"{wanted} ({n})";
    }

    private void Add(RunConfig c, int at)
    {
        _configs.Insert(at, c);
        _list.Children.Insert(at, BuildRow(c).Root);
        _picked = c.Id;
        ShowPicked();
        SetDirty(true);
    }

    private void Duplicate()
    {
        if (Picked() is not { } c) return;
        var copy = c.Copy();
        copy.Id = Guid.NewGuid().ToString("N")[..12];
        copy.Name = FreeName(c.Name);
        copy.LastUsed = null;
        Add(copy, _configs.IndexOf(c) + 1);
    }

    /// <summary>Rename (the list's button, a row's menu or double-click): the picked row's name turns into a box in place.</summary>
    private void Rename()
    {
        if (_renaming is not null || Picked() is not { } c || !_rows.TryGetValue(c.Id, out var row)) return;
        var edit = InlineRename.Start(row.Name, name =>
            {
                c.Name = name;
                Changed(c);
                return Task.FromResult(true);
            },
            problem: name => _configs.Any(o => o != c && o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? "Another one has that name" : null,
            name: c.Name);
        if (edit is null) return;
        _renaming = edit;
        edit.Ended += () => { if (_renaming == edit) _renaming = null; };
    }

    /// <summary>Delete (the list's button, a row's menu): asked at the configuration's row first.</summary>
    private async void Delete()
    {
        if (Picked() is not { } c) return;
        FrameworkElement where = _rows.TryGetValue(c.Id, out var shown) ? shown.Root : _delete;
        if (!await InlineConfirm.AtAsync(where, $"Delete {c.Name}?", "Delete") || !_configs.Contains(c)) return;
        _renaming?.Cancel();
        var at = _configs.IndexOf(c);
        _configs.RemoveAt(at);
        if (_rows.Remove(c.Id, out var row)) _list.Children.Remove(row.Root);
        _forms.Remove(c.Id);
        _envs.Remove(c.Id);
        _picked = _configs.Count == 0 ? null : _configs[Math.Min(at, _configs.Count - 1)].Id;
        ShowPicked();
        SetDirty(true);
    }

    private Row BuildRow(RunConfig c)
    {
        var p = Theme.Current;
        var mark = PickedMark(); // as the Git tab's branches and pull requests show theirs
        var name = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var sub = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        var icon = new FontIcon { Glyph = KindGlyph(c.Kind), FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 6, 10, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // The name in a cell of its own: Rename's box (InlineRename) takes its place there, and the row keeps its height.
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { new Grid { Children = { name } }, sub } };
        Grid.SetColumn(text, 1);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        var root = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = new Grid { Children = { mark, grid } } };
        var row = new Row { Root = root, Mark = mark, Name = name, Sub = sub };
        Pressable(root, () => Select(c.Id));
        root.DoubleTapped += (_, e) =>
        {
            if (InlineRename.IsBox(e.OriginalSource)) return;
            Select(c.Id);
            Rename();
        };
        root.RightTapped += (_, e) =>
        {
            e.Handled = true;
            if (InlineRename.IsBox(e.OriginalSource)) return;
            Select(c.Id);
            var menu = new MenuFlyout
            {
                Items =
                {
                    MenuItem("Run", "\uE768", RunPicked, "Ctrl+Shift+F10"),
                    new MenuFlyoutSeparator(),
                    MenuItem("Duplicate", "\uE8C8", Duplicate),
                    MenuItem("Rename", "\uE8AC", Rename),
                    Danger(MenuItem("Delete", "\uE74D", Delete)),
                },
            };
            menu.ShowAt(root, e.GetPosition(root));
        };
        _rows[c.Id] = row;
        PaintRow(row, c);
        return row;
    }

    /// <summary>A row says its configuration's name and what it runs on; nothing is touched when that's what it shows.</summary>
    private void PaintRow(Row row, RunConfig c)
    {
        var p = Theme.Current;
        var missing = c.Kind == RunKinds.Sql && _connections.All(x => x.Id != c.Connection);
        var env = c.Kind == RunKinds.Sql ? _connections.FirstOrDefault(x => x.Id == c.Connection)?.Environment ?? "" : "";
        var shown = (c.Name, Describe(c, _connections), missing ? p.WarningText : env.Length > 0 ? SqlResultsView.EnvColor(env) : p.Text3);
        if (row.Shown == shown) return;
        row.Shown = shown;
        row.Name.Text = shown.Name;
        row.Sub.Text = shown.Item2;
        row.Sub.Foreground = Theme.B(shown.Item3);
    }

    /// <summary>Shows the picked configuration's form (built the first time, then kept), or New when there are none.</summary>
    private void ShowPicked()
    {
        // The mark moves: only the row that had it and the one that gets it change.
        if (_marked != _picked)
        {
            if (_marked is { } was && _rows.TryGetValue(was, out var old)) old.Mark.Visibility = Visibility.Collapsed;
            if (_picked is { } now && _rows.TryGetValue(now, out var row)) row.Mark.Visibility = Visibility.Visible;
            _marked = _picked;
        }
        var picked = Picked();
        _duplicate.IsEnabled = _rename.IsEnabled = _delete.IsEnabled = picked is not null;
        if (picked is null)
        {
            _formHost.Child = _empty ??= Empty();
            return;
        }
        if (!_forms.TryGetValue(picked.Id, out var form)) _forms[picked.Id] = form = BuildForm(picked);
        _formHost.Child = form.Root;
        Fill(form);
    }

    private void FillPicked()
    {
        if (_picked is { } id && _forms.TryGetValue(id, out var form)) Fill(form);
    }

    private void Fill(Form form)
    {
        _filling = true;
        try { form.Fill(); }
        finally { _filling = false; }
    }

    private FrameworkElement Empty()
    {
        var p = Theme.Current;
        var add = CrewButton("\uE710", "New", primary: true);
        add.HorizontalAlignment = HorizontalAlignment.Center;
        add.Click += (_, _) => AddNew();
        return new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = Glyph, FontSize = 36, Foreground = Theme.B(p.Text3) },
                new TextBlock { Text = "No configurations", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center },
                add,
            },
        };
    }

    private void SetDirty(bool dirty)
    {
        foreach (var b in _saveButtons) b.IsEnabled = dirty;
        if (_dirty == dirty) return;
        _dirty = dirty;
        DirtyChanged?.Invoke();
    }

    /// <summary>An edit (not while a form is filled): the tab has unsaved changes, the row says the new values.</summary>
    private void Changed(RunConfig c)
    {
        if (_filling) return;
        if (_rows.TryGetValue(c.Id, out var row)) PaintRow(row, c);
        if (_forms.TryGetValue(c.Id, out var form)) form.Title.Text = c.Name;
        SetDirty(true);
    }

    private string SubTitle(RunConfig c) => RunKinds.Label(c.Kind) + " · " + _file;

    // ---- The form ------------------------------------------------------------------------------------------------

    private Form BuildForm(RunConfig c)
    {
        var p = Theme.Current;
        var title = new TextBlock { Text = c.Name, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var sub = new TextBlock { Text = SubTitle(c), FontSize = 12.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        var save = CrewButton("\uE74E", "Save");
        save.IsEnabled = _dirty;
        save.Click += (_, _) => Save();
        _saveButtons.Add(save);
        var run = CrewButton("\uE768", "Run", primary: true);
        run.Click += (_, _) => RunPicked();
        Hint(run, "Ctrl+Shift+F10");
        var head = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 4) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { save, run } };
        Grid.SetColumn(buttons, 1);
        head.Children.Add(new StackPanel { Spacing = 2, Children = { title, sub } });
        head.Children.Add(buttons);

        var column = new StackPanel { Padding = new Thickness(28, 18, 28, 28), HorizontalAlignment = HorizontalAlignment.Left };
        var headHost = new Border { Child = head };
        column.Children.Add(headHost);
        var fills = new List<Action>();
        if (c.Kind == RunKinds.Sql) SqlForm(c, column, fills);
        else ProgramForm(c, column, fills);
        var scroll = new ScrollViewer { Content = column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        // The column placed outright: at most 820 wide, never wider than what shows, its left margin half the room left.
        // Centred by WinUI (a MaxWidth and Stretch, or Center), it was centred in a slot wider than the tab (241 px in
        // where 53 was the middle), and the form ran off the right edge.
        scroll.SizeChanged += (_, e) =>
        {
            var view = Math.Max(0, e.NewSize.Width);
            var width = Math.Min(ColumnWidth, view);
            var left = Math.Floor((view - width) / 2);
            if (double.IsNaN(column.Width) || Math.Abs(column.Width - width) > 0.5) column.Width = width;
            if (Math.Abs(column.Margin.Left - left) > 0.5) column.Margin = new Thickness(left, 0, 0, 0);
        };
        return new Form { Root = new FitWidth { Children = { scroll } }, Title = title, Sub = sub, Head = headHost, Fill = () => { foreach (var f in fills) f(); } };
    }

    private static SettingRow RowOf(string label, params UIElement[] controls) => new(label, null, controls);

    private TextBox Box(string placeholder, double width, Func<string> read, Action<string> write, RunConfig c, List<Action> fills, bool mono = true)
    {
        var box = new TextBox { PlaceholderText = placeholder, Width = width };
        if (mono) box.FontFamily = SettingsKit.Mono;
        AutomationName(box, placeholder);
        box.TextChanged += (_, _) =>
        {
            // TextChanged comes after the setter returns, so a fill's arrives with _filling off: same text, no edit.
            if (_filling || box.Text == read()) return;
            write(box.Text);
            Changed(c);
        };
        fills.Add(() => { if (box.Text != read()) box.Text = read(); });
        return box;
    }

    private static void AutomationName(FrameworkElement e, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(e, name);

    private static Button BrowseButton(string name, Func<Task> pick) => InterpreterPicker.BrowseButton(name, pick);

    /// <summary>A program's form: what runs it, its arguments, working folder, .env files and variables.</summary>
    private void ProgramForm(RunConfig c, StackPanel column, List<Action> fills)
    {
        var rows = new List<UIElement>();
        switch (c.Kind)
        {
            case RunKinds.Python:
                rows.Add(RowOf("Interpreter", ProgramPicker(c, fills, "\uE943", "python",
                    () => _pythons.Select(x => new SearchPicker.Choice(x.Path, x.Label, Sub: x.Path)).ToList(), looking: () => !_lookDone)).Root);
                var (tests, pickTest) = SettingsKit.Segmented([("none", "Script"), ("pytest", "pytest"), ("unittest", "unittest")],
                    c.TestRunner is "pytest" or "unittest" ? c.TestRunner : "none", v => { if (c.TestRunner == v) return; c.TestRunner = v; Changed(c); });
                fills.Add(() => pickTest(c.TestRunner is "pytest" or "unittest" ? c.TestRunner : "none"));
                rows.Add(RowOf("Runs as", tests).Root);
                break;
            case RunKinds.Node:
                rows.Add(RowOf("Runner", ProgramPicker(c, fills, "\uE943", "node",
                    () => [.. InterpreterPicker.NodeRunners])).Root);
                break;
            case RunKinds.PowerShell:
                var (shell, pickShell) = SettingsKit.Segmented([("powershell", "Windows PowerShell"), ("pwsh", "PowerShell 7")],
                    c.Interpreter == "pwsh" ? "pwsh" : "powershell", v => { if (c.Interpreter == v) return; c.Interpreter = v; Changed(c); });
                fills.Add(() => pickShell(c.Interpreter == "pwsh" ? "pwsh" : "powershell"));
                rows.Add(RowOf("Program", shell).Root);
                break;
            case RunKinds.Shell:
                var bash = Box("bash", 300, () => c.Interpreter, v => c.Interpreter = v.Trim(), c, fills);
                rows.Add(RowOf("Program", bash, BrowseButton("Browse", async () =>
                {
                    if (await PickFileAsync([".exe"]) is { } path) bash.Text = path;
                })).Root);
                break;
        }
        rows.Add(RowOf("Arguments", Box("None", 360, () => c.Args, v => c.Args = v, c, fills)).Root);
        var folder = Box("Repository", 300, () => c.WorkDir, v => c.WorkDir = v.Trim(), c, fills);
        rows.Add(RowOf("Working folder", folder, BrowseButton("Browse", async () =>
        {
            if (await PickFolderAsync() is { } path) folder.Text = InRepo(path);
        })).Root);

        // .env files and variables: the shared environment editor (Project settings' too), without the lock (a run
        // configuration's values are kept in its file; secrets go in an .env file or Project settings).
        var vars = c.Env.Select(kv => new VariableEdit { Var = new ProjectVariable { Name = kv.Key, Value = kv.Value } }).ToList();
        var env = new EnvEditor(_repo, Root, () => c.EnvFiles, v => c.EnvFiles = v, vars, () =>
        {
            c.Env = EnvOf(vars);
            Changed(c);
        });
        _envs[c.Id] = (env, vars);
        fills.Add(env.Fill);
        rows.Add(env.Files.Root);
        rows.Add(env.Variables);

        column.Children.Add(SettingsKit.SectionLabel("Run"));
        column.Children.Add(SettingsKit.Group([.. rows]));
    }

    /// <summary>The variables' rows as a configuration keeps them: by name (trimmed), the ones with no name left out.</summary>
    private static Dictionary<string, string> EnvOf(IEnumerable<VariableEdit> rows)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in rows) if (r.Var.Name.Trim() is { Length: > 0 } name) env[name] = r.Var.Value;
        return env;
    }

    /// <summary>
    /// What runs the file: the choices found (venvs, PATH), what's set if it's another, and Browse (the shared
    /// <see cref="InterpreterPicker"/>). <paramref name="looking"/>: true while they're still being looked for (a
    /// skeleton row where they'll show).
    /// </summary>
    private UIElement ProgramPicker(RunConfig c, List<Action> fills, string glyph, string fallback, Func<List<SearchPicker.Choice>> found, Func<bool>? looking = null)
    {
        var (root, refresh) = InterpreterPicker.Create(glyph, fallback, found, () => c.Interpreter, looking: looking, set: tag =>
        {
            c.Interpreter = tag;
            Changed(c);
        });
        fills.Add(refresh);
        return root;
    }

    // ---- A .sql file's form ----------------------------------------------------------------------------------------

    // The form's short fixed choices (engine, SSL, environment, transaction, how it runs) are all SettingsKit.Segmented.
    private static readonly IReadOnlyList<(string Key, string Label)> Engines =
    [
        (nameof(SqlEngine.PostgreSql), "PostgreSQL"),
        (nameof(SqlEngine.MySql), "MySQL / MariaDB"),
        (nameof(SqlEngine.SqlServer), "SQL Server"),
        (nameof(SqlEngine.Sqlite), "SQLite"),
    ];

    private static readonly IReadOnlyList<(string Key, string Label)> SslChoices =
    [
        (nameof(SqlSsl.Default), "Default"),
        (nameof(SqlSsl.Disable), "Off"),
        (nameof(SqlSsl.Prefer), "Prefer"),
        (nameof(SqlSsl.Require), "Require"),
        (nameof(SqlSsl.VerifyFull), "Verify"),
    ];

    private static string? SslHint(string key) => key switch
    {
        nameof(SqlSsl.Default) => "The engine's own; Verify on Prod",
        nameof(SqlSsl.VerifyFull) => "Certificate and host checked",
        _ => null,
    };

    /// <summary>
    /// A .sql file's form: the database (the repo's connections, the ones the project names, New connection) and how
    /// it runs; under it the picked connection's own form (shared by every configuration that uses it), with Test.
    /// </summary>
    private void SqlForm(RunConfig c, StackPanel column, List<Action> fills)
    {
        var p = Theme.Current;
        SqlConnectionInfo? Conn() => _connections.FirstOrDefault(x => x.Id == c.Connection);

        var picker = new SearchPicker(DatabaseGlyph, "Search") { Placeholder = "Pick one", GroupInLabel = false, MoreCloses = true };
        const string Found = "Found in this project";
        void Choices()
        {
            picker.Loading(!_lookDone, Found); // the project's files are still being read: a skeleton row under Found
            var list = _connections.Select(x => new SearchPicker.Choice(x.Id, x.Name, "This repository",
                Note: x.Environment.Length > 0 ? x.Environment : null, Sub: SqlConnectionInfo.EngineName(x.Engine) + " · " + x.Where())).ToList();
            for (var i = 0; i < _found.Count; i++)
            {
                var f = _found[i];
                if (_connections.Any(x => x.SameAs(f.Connection))) continue;
                list.Add(new SearchPicker.Choice("found:" + i, f.Connection.Name, Found, Sub: f.Source + " · " + f.Connection.Where()));
            }
            picker.Set(list, c.Connection);
        }
        picker.Changed += tag =>
        {
            if (tag.StartsWith("found:", StringComparison.Ordinal) && int.TryParse(tag[6..], out var i) && i < _found.Count)
            {
                // A database the project names: it becomes one of the repo's connections (its password, if the file
                // has one, goes to the locker at Save).
                var f = _found[i];
                var x = f.Connection.Copy();
                x.Id = Guid.NewGuid().ToString("N")[..12];
                x.Name = FreeConnectionName(x.Name);
                _connections.Add(x);
                if (!string.IsNullOrEmpty(f.Password)) _passwords[x.Id] = f.Password;
                tag = x.Id;
            }
            c.Connection = tag;
            Changed(c);
            FillPicked();
        };
        picker.More = ("New connection", () =>
        {
            var x = new SqlConnectionInfo { Name = FreeConnectionName("Database"), Engine = SqlEngine.PostgreSql, Host = "localhost" };
            _connections.Add(x);
            c.Connection = x.Id;
            Changed(c);
            FillPicked();
        });
        fills.Add(Choices);

        var (mode, pickMode) = SettingsKit.Segmented([(nameof(SqlRunMode.Auto), "Statement"), (nameof(SqlRunMode.Script), "Script")],
            c.Mode.ToString(), v => { if (c.Mode.ToString() == v) return; c.Mode = Enum.Parse<SqlRunMode>(v); Changed(c); },
            hint: v => v == nameof(SqlRunMode.Auto) ? "The selection, else the statement at the cursor" : null);
        fills.Add(() => pickMode(c.Mode.ToString()));
        var limit = new NumberBox { Minimum = 1, Maximum = 1_000_000, SmallChange = 100, LargeChange = 1000, Width = 140, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        AutomationName(limit, "Row limit");
        limit.ValueChanged += (_, e) =>
        {
            if (_filling || double.IsNaN(e.NewValue) || (int)e.NewValue == c.RowLimit) return;
            c.RowLimit = (int)e.NewValue;
            Changed(c);
        };
        fills.Add(() => limit.Value = c.RowLimit);
        var (tx, pickTx) = SettingsKit.Segmented([("commit", "Commit"), ("rollback", "Roll back")], c.Rollback ? "rollback" : "commit",
            v => { if (c.Rollback == (v == "rollback")) return; c.Rollback = v == "rollback"; Changed(c); });
        fills.Add(() => pickTx(c.Rollback ? "rollback" : "commit"));
        var timeout = new NumberBox { Minimum = 0, Maximum = 86_400, SmallChange = 10, Width = 140, PlaceholderText = "None", SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        AutomationName(timeout, "Time limit in seconds");
        timeout.ValueChanged += (_, e) =>
        {
            var seconds = double.IsNaN(e.NewValue) ? 0 : (int)e.NewValue;
            if (_filling || seconds == c.TimeoutSeconds) return;
            c.TimeoutSeconds = seconds;
            Changed(c);
        };
        fills.Add(() => timeout.Value = c.TimeoutSeconds > 0 ? c.TimeoutSeconds : double.NaN);
        var seconds = new TextBlock { Text = "s", Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };

        column.Children.Add(SettingsKit.SectionLabel("Run"));
        column.Children.Add(SettingsKit.Group(
            RowOf("Database", picker.Root).Root,
            RowOf("Runs", mode).Root,
            RowOf("Row limit", limit).Root,
            RowOf("Transaction", tx).Root,
            RowOf("Time limit", timeout, seconds).Root));

        // The picked connection's form (hidden until one is picked).
        var card = ConnectionForm(c, Conn, fills);
        column.Children.Add(card);
    }

    private string FreeConnectionName(string wanted)
    {
        var taken = _connections.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(wanted)) return wanted;
        for (var n = 2; ; n++)
            if (!taken.Contains($"{wanted} ({n})")) return $"{wanted} ({n})";
    }

    /// <summary>The connection's own form: name, engine, where, who, SSL, its environment, read only; Test and Remove.</summary>
    private StackPanel ConnectionForm(RunConfig c, Func<SqlConnectionInfo?> conn, List<Action> fills)
    {
        var holder = new StackPanel();
        void Edit(Action<SqlConnectionInfo> change)
        {
            if (_filling || conn() is not { } x) return;
            change(x);
            Changed(c);
        }
        TextBox Field(string placeholder, double width, Func<SqlConnectionInfo, string> read, Action<SqlConnectionInfo, string> write)
        {
            var box = new TextBox { PlaceholderText = placeholder, Width = width };
            AutomationName(box, placeholder);
            box.TextChanged += (_, _) =>
            {
                var value = box.Text.Trim();
                if (conn() is { } now && value != read(now)) Edit(x => write(x, value));
            };
            fills.Add(() => { if (conn() is { } x && box.Text.Trim() != read(x)) box.Text = read(x); });
            return box;
        }

        var name = Field("Name", 300, x => x.Name, (x, v) => x.Name = v);
        // What the engine shows and hides (set once the rows below are built).
        Action<SqlEngine> showEngine = _ => { };
        var (engine, pickEngine) = SettingsKit.Segmented(Engines, nameof(SqlEngine.PostgreSql), v =>
        {
            if (conn() is not { } now || now.Engine.ToString() == v) return;
            Edit(x =>
            {
                x.Engine = Enum.Parse<SqlEngine>(v);
                showEngine(x.Engine);
            });
        });
        var host = Field("localhost", 230, x => x.Host, (x, v) => x.Host = v);
        var port = new NumberBox { Minimum = 0, Maximum = 65535, Width = 120, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        AutomationName(port, "Port");
        port.ValueChanged += (_, e) =>
        {
            var value = double.IsNaN(e.NewValue) ? 0 : (int)e.NewValue;
            if (conn()?.Port != value) Edit(x => x.Port = value);
        };
        var database = Field("Database", 300, x => x.Database, (x, v) => x.Database = v);
        var browseFile = BrowseButton("Browse", async () =>
        {
            if (await PickFileAsync([".db", ".sqlite", ".sqlite3", "*"]) is { } path) database.Text = InRepo(path);
        });
        var user = Field("User", 300, x => x.User, (x, v) => x.User = v);
        // The server's databases, once host and user are in: a list to pick from beside the box (typing stays free).
        var databases = new SearchPicker("\uE1D3", "Search databases") { Placeholder = "Database" };
        var listDatabases = ToolButton("\uE70D", "Databases on the server");
        listDatabases.Click += (_, _) =>
        {
            if (conn() is { } x && (x.Host.Trim().Length == 0 || x.User.Trim().Length == 0))
            {
                Toast(Root, "Fill in the host and user first", error: true);
                return;
            }
            databases.OpenAt(database);
        };
        databases.Opening += async () =>
        {
            if (conn() is not { } x) return;
            var password = _passwords.TryGetValue(x.Id, out var typed) ? typed : _store.Password(x.Id);
            var copy = x.Copy();
            databases.Set([], "");
            databases.Loading(true);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(SqlEngines.ConnectTimeout + 10));
            var (names, error) = await Task.Run(() => SqlEngines.DatabasesAsync(copy, password, _repo, cts.Token));
            databases.Loading(false);
            if (error is not null) Toast(Root, "Couldn't list the databases: " + error, error: true);
            databases.Set([.. names.Select(n => new SearchPicker.Choice(n, n))], database.Text);
        };
        databases.Changed += tag => { if (tag.Length > 0 && database.Text != tag) database.Text = tag; };
        var password = new PasswordBox { Width = 300 };
        AutomationName(password, "Password");
        password.PasswordChanged += (_, _) =>
        {
            if (_filling || conn() is not { } x || password.Password == (_passwords.TryGetValue(x.Id, out var typed) ? typed : "")) return;
            _passwords[x.Id] = password.Password;
            Changed(c);
        };
        var (ssl, pickSsl) = SettingsKit.Segmented(SslChoices, nameof(SqlSsl.Default),
            v => { if (conn()?.Ssl.ToString() != v) Edit(x => x.Ssl = Enum.Parse<SqlSsl>(v)); }, hint: SslHint);
        var (env, pickEnv) = SettingsKit.Segmented([("", "None"), (SqlConnectionInfo.Dev, "Dev"), (SqlConnectionInfo.Staging, "Staging"), (SqlConnectionInfo.Prod, "Prod")],
            "", v => { if (conn()?.Environment != v) Edit(x => x.Environment = v); });
        var readOnly = SettingsKit.Switch(new ToggleSwitch(), "Read only");
        readOnly.Toggled += (_, _) => { if (conn()?.ReadOnly != readOnly.IsOn) Edit(x => x.ReadOnly = readOnly.IsOn); };
        var test = CrewButton("\uE9D9", "Test");
        test.Click += async (_, _) => { if (conn() is { } x) await TestAsync(x, test); };
        var remove = CrewButton("\uE74D", "Remove", text: true);
        remove.Click += async (_, _) =>
        {
            if (conn() is not { } x) return;
            var others = _store.For(_repo).Configs.Count(o => o.Connection == x.Id && !SameFile(o.File));
            var note = others switch
            {
                0 => null,
                1 => "1 configuration of another file uses it",
                _ => $"{others} configurations of other files use it",
            };
            if (!await InlineConfirm.AtAsync(remove, $"Remove {x.Name}?", "Remove", note) || !_connections.Contains(x)) return;
            _connections.Remove(x);
            _passwords.Remove(x.Id);
            _removed.Add(x.Id);
            Changed(c);
            FillPicked();
        };

        var hostRow = RowOf("Host", host, port);
        var databaseRow = RowOf("Database", database, browseFile, listDatabases);
        var userRow = RowOf("User", user);
        var passwordRow = RowOf("Password", password);
        var sslRow = RowOf("SSL", ssl);
        var readOnlyRow = RowOf("Read only", readOnly);
        showEngine = e =>
        {
            var file = e == SqlEngine.Sqlite;
            // SQL Server has no read-only session: its Read only is a run rolled back at the end (and Prod still asks).
            Hint(readOnlyRow.Root, SqlGuard.HasReadOnlySession(e) ? "Can't write, and rolled back at the end" : "SQL Server has no read-only session: only rolled back at the end");
            // Each row's divider border when it has one (every row of a group but the first), else the row itself.
            foreach (var r in new[] { hostRow, userRow, passwordRow, sslRow })
                ((r.Root.Parent as FrameworkElement) ?? r.Root).Visibility = file ? Visibility.Collapsed : Visibility.Visible;
            databaseRow.Label.Text = file ? "File" : "Database";
            database.PlaceholderText = file ? "app.db" : "Database";
            browseFile.Visibility = file ? Visibility.Visible : Visibility.Collapsed;
            listDatabases.Visibility = file ? Visibility.Collapsed : Visibility.Visible;
            port.PlaceholderText = file ? "" : SqlConnectionInfo.DefaultPort(e).ToString(System.Globalization.CultureInfo.InvariantCulture);
        };

        var group = SettingsKit.Group(
            RowOf("Name", name).Root,
            RowOf("Engine", engine).Root,
            hostRow.Root,
            databaseRow.Root,
            userRow.Root,
            passwordRow.Root,
            sslRow.Root,
            RowOf("Environment", env).Root,
            readOnlyRow.Root);
        holder.Children.Add(SettingsKit.SectionLabel("Connection"));
        holder.Children.Add(group);
        holder.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { remove, test },
        });
        fills.Add(() =>
        {
            if (conn() is not { } x)
            {
                holder.Visibility = Visibility.Collapsed;
                return;
            }
            holder.Visibility = Visibility.Visible;
            pickEngine(x.Engine.ToString());
            showEngine(x.Engine);
            port.Value = x.Port > 0 ? x.Port : double.NaN;
            pickSsl(x.Ssl.ToString());
            pickEnv(x.Environment);
            readOnly.IsOn = x.ReadOnly;
            // The password itself never shows: whether one is kept (or typed, not saved yet).
            var typed = _passwords.TryGetValue(x.Id, out var t) ? t : null;
            if (password.Password != (typed ?? "")) password.Password = typed ?? "";
            password.PlaceholderText = typed is { Length: > 0 } ? "Not saved yet" : _store.Password(x.Id) is { Length: > 0 } ? "Saved" : "None";
        });
        return holder;
    }

    /// <summary>Test: connects with the form's values (the password typed, else the one kept) and says what answered.</summary>
    private async Task TestAsync(SqlConnectionInfo x, Button button)
    {
        button.IsEnabled = false;
        var password = _passwords.TryGetValue(x.Id, out var typed) ? typed : _store.Password(x.Id);
        var copy = x.Copy();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(SqlEngines.ConnectTimeout + 10));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (ok, text) = await Task.Run(() => SqlEngines.TestAsync(copy, password, _repo, cts.Token));
            Log.Write($"sql: test {copy.Name} ({SqlConnectionInfo.EngineName(copy.Engine)}) in {watch.ElapsedMilliseconds} ms: {(ok ? "ok" : "failed")}");
            Toast(Root, ok ? $"Connected · {text}" : $"Couldn't connect: {text}", error: !ok);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or ArgumentException)
        {
            Toast(Root, "Couldn't connect: " + ex.Message, error: true);
        }
        finally { button.IsEnabled = true; }
    }

    // ---- Pickers ---------------------------------------------------------------------------------------------------

    /// <summary>A path inside the repo from its top with "/", else the full path.</summary>
    private string InRepo(string full) => RepoFileOps.Rel(_repo, full) is { } rel ? rel.Replace('\\', '/') : full;

    private static Task<string?> PickFileAsync(IReadOnlyList<string> types) => InterpreterPicker.PickFileAsync(types);

    private static Task<string?> PickFolderAsync() => InterpreterPicker.PickFolderAsync();
}
