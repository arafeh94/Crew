using Crew.App.Services;
using Crew.Core.Git;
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
internal sealed class RunConfigView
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

    /// <summary>A program's short name: a venv's folder (.venv), else the file's name without .exe.</summary>
    private static string ProgramName(string program, string fallback)
    {
        var p = program.Trim();
        if (p.Length == 0) return fallback;
        var dir = Path.GetDirectoryName(p);
        if (dir is { Length: > 0 } && Path.GetFileName(dir) is "Scripts" or "bin" && Path.GetFileName(Path.GetDirectoryName(dir)) is { Length: > 0 } venv) return venv;
        return Path.GetFileNameWithoutExtension(p);
    }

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
    private bool _looked, _filling, _saving, _dirty;
    private string? _picked;

    private readonly Dictionary<string, Row> _rows = [];
    private readonly Dictionary<string, Form> _forms = [];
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
        public required Border Bar;
        public required TextBlock Name, Sub;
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
        Button Tool(string glyph, string name, Action<Button> run)
        {
            var b = IconButton(new FontIcon { Glyph = glyph, FontSize = 13 }, name);
            b.Width = b.Height = 28;
            b.CornerRadius = new CornerRadius(6);
            b.Click += (_, _) => run(b);
            tools.Children.Add(b);
            return b;
        }
        Tool("\uE710", "New", _ => AddNew());
        _duplicate = Tool("\uE8C8", "Duplicate", _ => Duplicate());
        _rename = Tool("\uE8AC", "Rename", Rename);
        _delete = Tool("\uE74D", "Delete", _ => Delete());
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
        var c = RunConfigs.Detect(_repo, _file, File.Exists, CodeFormat.OnPath)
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

    private void Rename(FrameworkElement at)
    {
        if (Picked() is not { } c) return;
        var box = new NameBox("Rename", "Name", "Rename",
            name => _configs.Any(o => o != c && o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? "Another one has that name" : null);
        box.Done = name =>
        {
            c.Name = name;
            Changed(c);
            return Task.CompletedTask;
        };
        box.ShowAt(_rows.TryGetValue(c.Id, out var row) ? row.Root : at, c.Name);
    }

    /// <summary>Delete (the list's button, a row's menu): asked at the configuration's row first.</summary>
    private async void Delete()
    {
        if (Picked() is not { } c) return;
        FrameworkElement where = _rows.TryGetValue(c.Id, out var shown) ? shown.Root : _delete;
        if (!await InlineConfirm.AtAsync(where, $"Delete {c.Name}?", "Delete") || !_configs.Contains(c)) return;
        var at = _configs.IndexOf(c);
        _configs.RemoveAt(at);
        if (_rows.Remove(c.Id, out var row)) _list.Children.Remove(row.Root);
        _forms.Remove(c.Id);
        _picked = _configs.Count == 0 ? null : _configs[Math.Min(at, _configs.Count - 1)].Id;
        ShowPicked();
        SetDirty(true);
    }

    private Row BuildRow(RunConfig c)
    {
        var p = Theme.Current;
        var bar = new Border { Width = 3, CornerRadius = new CornerRadius(2), Background = Theme.B(p.Accent), Margin = new Thickness(0, 4, 0, 4) };
        var name = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        var sub = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        var icon = new FontIcon { Glyph = KindGlyph(c.Kind), FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, sub } };
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(text, 2);
        grid.Children.Add(bar);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        var root = new Border { Padding = new Thickness(4, 6, 10, 6), CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = grid };
        var row = new Row { Root = root, Bar = bar, Name = name, Sub = sub };
        Pressable(root, () => Select(c.Id));
        root.DoubleTapped += (_, _) => { Select(c.Id); Rename(root); };
        root.RightTapped += (_, e) =>
        {
            e.Handled = true;
            Select(c.Id);
            var menu = new MenuFlyout();
            void Item(string label, string glyph, Action run)
            {
                var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph } };
                item.Click += (_, _) => run();
                menu.Items.Add(item);
            }
            Item("Run", "\uE768", RunPicked);
            menu.Items.Add(new MenuFlyoutSeparator());
            Item("Duplicate", "\uE8C8", Duplicate);
            Item("Rename", "\uE8AC", () => Rename(root));
            Item("Delete", "\uE74D", Delete);
            menu.ShowAt(root, e.GetPosition(root));
        };
        _rows[c.Id] = row;
        PaintRow(row, c);
        return row;
    }

    private void PaintRow(Row row, RunConfig c)
    {
        var p = Theme.Current;
        var on = c.Id == _picked;
        row.Bar.Opacity = on ? 1 : 0;
        row.Name.Text = c.Name;
        row.Name.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        row.Name.Foreground = Theme.B(on ? p.Text1 : p.Text2);
        row.Sub.Text = Describe(c, _connections);
        var missing = c.Kind == RunKinds.Sql && _connections.All(x => x.Id != c.Connection);
        var env = c.Kind == RunKinds.Sql ? _connections.FirstOrDefault(x => x.Id == c.Connection)?.Environment ?? "" : "";
        row.Sub.Foreground = Theme.B(missing ? p.WarningText : env.Length > 0 ? SqlResultsView.EnvColor(env) : p.Text3);
    }

    /// <summary>Shows the picked configuration's form (built the first time, then kept), or New when there are none.</summary>
    private void ShowPicked()
    {
        foreach (var c in _configs) if (_rows.TryGetValue(c.Id, out var row)) PaintRow(row, c);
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

        var column = new StackPanel { MaxWidth = 820, Padding = new Thickness(28, 18, 28, 28), HorizontalAlignment = HorizontalAlignment.Stretch };
        var headHost = new Border { Child = head };
        column.Children.Add(headHost);
        var fills = new List<Action>();
        if (c.Kind == RunKinds.Sql) SqlForm(c, column, fills);
        else ProgramForm(c, column, fills);
        var scroll = new ScrollViewer { Content = column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return new Form { Root = scroll, Title = title, Sub = sub, Head = headHost, Fill = () => { foreach (var f in fills) f(); } };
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

    private Button BrowseButton(string name, Func<Task> pick)
    {
        var b = IconButton(new FontIcon { Glyph = "\uE838", FontSize = 13 }, name);
        b.Width = b.Height = 32;
        b.CornerRadius = new CornerRadius(6);
        b.Click += async (_, _) => await pick();
        return b;
    }

    /// <summary>A program's form: what runs it, its arguments, working folder, .env files and variables.</summary>
    private void ProgramForm(RunConfig c, StackPanel column, List<Action> fills)
    {
        var rows = new List<UIElement>();
        switch (c.Kind)
        {
            case RunKinds.Python:
                rows.Add(RowOf("Interpreter", ProgramPicker(c, fills, "\uE943", "python",
                    () => _pythons.Select(x => new SearchPicker.Choice(x.Path, x.Label, Sub: x.Path)).ToList())).Root);
                var (tests, pickTest) = SettingsKit.Segmented([("none", "Script"), ("pytest", "pytest"), ("unittest", "unittest")],
                    c.TestRunner is "pytest" or "unittest" ? c.TestRunner : "none", v => { if (c.TestRunner == v) return; c.TestRunner = v; Changed(c); });
                fills.Add(() => pickTest(c.TestRunner is "pytest" or "unittest" ? c.TestRunner : "none"));
                rows.Add(RowOf("Runs as", tests).Root);
                break;
            case RunKinds.Node:
                rows.Add(RowOf("Runner", ProgramPicker(c, fills, "\uE943", "node",
                    () => [new("node", "node", Sub: "Node.js"), new("tsx", "tsx", Sub: "TypeScript, through npx")])).Root);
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

        // .env files: chips over a hidden box (the shared ChipList), in order.
        var envBacking = new TextBox();
        var chips = new ChipList(envBacking, "Add file", width: 300);
        envBacking.TextChanged += (_, _) =>
        {
            var files = envBacking.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (_filling || files.SequenceEqual(c.EnvFiles)) return;
            c.EnvFiles = files;
            Changed(c);
        };
        fills.Add(() =>
        {
            var text = string.Join(", ", c.EnvFiles);
            if (envBacking.Text != text) envBacking.Text = text;
        });
        rows.Add(RowOf(".env files", chips.Root, BrowseButton("Browse", async () =>
        {
            if (await PickFileAsync(["*"]) is { } path)
                envBacking.Text = string.Join(", ", c.EnvFiles.Append(InRepo(path)).Distinct(StringComparer.OrdinalIgnoreCase));
        })).Root);

        var vars = new TextBox
        {
            PlaceholderText = "NAME=value",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Width = 360,
            MinHeight = 76,
            FontFamily = SettingsKit.Mono,
        };
        AutomationName(vars, "Variables");
        string VarsText() => string.Join("\r", c.Env.Select(kv => kv.Key + "=" + kv.Value));
        vars.TextChanged += (_, _) =>
        {
            if (_filling) return;
            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in vars.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = line.IndexOf('=');
                if (eq > 0) env[line[..eq].Trim()] = line[(eq + 1)..];
            }
            if (env.OrderBy(k => k.Key).SequenceEqual(c.Env.OrderBy(k => k.Key))) return;
            c.Env = env;
            Changed(c);
        };
        fills.Add(() =>
        {
            // Only when it says something else (typing keeps its own text, a half-typed line included).
            var now = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in vars.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                if (line.IndexOf('=') is > 0 and var eq) now[line[..eq].Trim()] = line[(eq + 1)..];
            if (!now.OrderBy(k => k.Key).SequenceEqual(c.Env.OrderBy(k => k.Key))) vars.Text = VarsText();
        });
        rows.Add(RowOf("Variables", vars).Root);

        column.Children.Add(SettingsKit.SectionLabel("Run"));
        column.Children.Add(SettingsKit.Group([.. rows]));
    }

    /// <summary>What runs the file: the choices found (venvs, PATH), what's set if it's another, and Browse.</summary>
    private UIElement ProgramPicker(RunConfig c, List<Action> fills, string glyph, string fallback, Func<List<SearchPicker.Choice>> found)
    {
        var picker = new SearchPicker(glyph, "Search") { Placeholder = fallback, GroupInLabel = false, MoreCloses = true };
        void Choices()
        {
            var list = found();
            var now = c.Interpreter.Trim();
            if (now.Length > 0 && list.All(x => !x.Tag.Equals(now, StringComparison.OrdinalIgnoreCase)))
                list.Insert(0, new SearchPicker.Choice(now, ProgramName(now, fallback), Sub: now));
            picker.Set(list, now);
        }
        picker.Changed += tag =>
        {
            c.Interpreter = tag;
            Changed(c);
        };
        picker.More = ("Browse", async () =>
        {
            if (await PickFileAsync([".exe", ".cmd", ".bat"]) is not { } path) return;
            c.Interpreter = path;
            Changed(c);
            Choices();
        });
        fills.Add(Choices);
        return picker.Root;
    }

    // ---- A .sql file's form ----------------------------------------------------------------------------------------

    private static readonly IReadOnlyList<(string Tag, string Label, string Glyph)> Engines =
    [
        (nameof(SqlEngine.PostgreSql), "PostgreSQL", DatabaseGlyph),
        (nameof(SqlEngine.MySql), "MySQL / MariaDB", DatabaseGlyph),
        (nameof(SqlEngine.SqlServer), "SQL Server", DatabaseGlyph),
        (nameof(SqlEngine.Sqlite), "SQLite", "\uE8A5"),
    ];

    private static readonly IReadOnlyList<SearchPicker.Choice> SslChoices =
    [
        new(nameof(SqlSsl.Default), "Default", Sub: "The engine's own"),
        new(nameof(SqlSsl.Disable), "Off"),
        new(nameof(SqlSsl.Prefer), "Prefer"),
        new(nameof(SqlSsl.Require), "Require"),
        new(nameof(SqlSsl.VerifyFull), "Verify", Sub: "Certificate and host checked"),
    ];

    /// <summary>
    /// A .sql file's form: the database (the repo's connections, the ones the project names, New connection) and how
    /// it runs; under it the picked connection's own form (shared by every configuration that uses it), with Test.
    /// </summary>
    private void SqlForm(RunConfig c, StackPanel column, List<Action> fills)
    {
        var p = Theme.Current;
        SqlConnectionInfo? Conn() => _connections.FirstOrDefault(x => x.Id == c.Connection);

        var picker = new SearchPicker(DatabaseGlyph, "Search") { Placeholder = "Pick one", GroupInLabel = false, MoreCloses = true };
        void Choices()
        {
            var list = _connections.Select(x => new SearchPicker.Choice(x.Id, x.Name, "This repository",
                Note: x.Environment.Length > 0 ? x.Environment : null, Sub: SqlConnectionInfo.EngineName(x.Engine) + " · " + x.Where())).ToList();
            for (var i = 0; i < _found.Count; i++)
            {
                var f = _found[i];
                if (_connections.Any(x => x.SameAs(f.Connection))) continue;
                list.Add(new SearchPicker.Choice("found:" + i, f.Connection.Name, "Found in this project", Sub: f.Source + " · " + f.Connection.Where()));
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

        var (mode, pickMode) = SettingsKit.Segmented([(nameof(SqlRunMode.Auto), "Selection or statement"), (nameof(SqlRunMode.Script), "Whole script")],
            c.Mode.ToString(), v => { if (c.Mode.ToString() == v) return; c.Mode = Enum.Parse<SqlRunMode>(v); Changed(c); });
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
        var engine = new GridPicker(columns: 2);
        engine.Set(Engines, nameof(SqlEngine.PostgreSql));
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
        var password = new PasswordBox { Width = 300 };
        AutomationName(password, "Password");
        password.PasswordChanged += (_, _) =>
        {
            if (_filling || conn() is not { } x || password.Password == (_passwords.TryGetValue(x.Id, out var typed) ? typed : "")) return;
            _passwords[x.Id] = password.Password;
            Changed(c);
        };
        var ssl = new SearchPicker("\uE72E", "Search") { NoSearch = true, GroupInLabel = false };
        ssl.Set(SslChoices, nameof(SqlSsl.Default));
        ssl.Changed += tag => Edit(x => x.Ssl = Enum.Parse<SqlSsl>(tag));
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
        var databaseRow = RowOf("Database", database, browseFile);
        var userRow = RowOf("User", user);
        var passwordRow = RowOf("Password", password);
        var sslRow = RowOf("SSL", ssl.Root);
        void ShowEngine(SqlEngine e)
        {
            var file = e == SqlEngine.Sqlite;
            foreach (var r in new[] { hostRow, userRow, passwordRow, sslRow }) ((FrameworkElement)r.Root.Parent).Visibility = file ? Visibility.Collapsed : Visibility.Visible;
            databaseRow.Label.Text = file ? "File" : "Database";
            database.PlaceholderText = file ? "app.db" : "Database";
            browseFile.Visibility = file ? Visibility.Visible : Visibility.Collapsed;
            port.PlaceholderText = file ? "" : SqlConnectionInfo.DefaultPort(e).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        engine.Changed += tag => Edit(x =>
        {
            x.Engine = Enum.Parse<SqlEngine>(tag);
            ShowEngine(x.Engine);
        });

        var group = SettingsKit.Group(
            RowOf("Name", name).Root,
            RowOf("Engine", engine.Root).Root,
            hostRow.Root,
            databaseRow.Root,
            userRow.Root,
            passwordRow.Root,
            sslRow.Root,
            RowOf("Environment", env).Root,
            RowOf("Read only", readOnly).Root);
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
            engine.Set(Engines, x.Engine.ToString());
            ShowEngine(x.Engine);
            port.Value = x.Port > 0 ? x.Port : double.NaN;
            ssl.Set(SslChoices, x.Ssl.ToString());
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

    private static async Task<string?> PickFileAsync(IReadOnlyList<string> types)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        foreach (var t in types) picker.FileTypeFilter.Add(t);
        try { return (await picker.PickSingleFileAsync())?.Path; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }

    private static async Task<string?> PickFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        picker.FileTypeFilter.Add("*");
        try { return (await picker.PickSingleFolderAsync())?.Path; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }
}
