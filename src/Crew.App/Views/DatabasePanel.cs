using Crew.App.Services;
using Crew.Core.Runs;
using Crew.Core.Sql;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Database panel (the bottom panel's, from its button in the sidebar): the saved connections of the repository the
/// Git tab shows, each opening to its tables, and the databases its files name, to add; beside them a query box and
/// what it returned. The connections, how a query runs and its results are a .sql file's (<see cref="RunConfigStore"/>,
/// <see cref="SqlRunner"/>, <see cref="SqlResultsView"/>: Prod asks before a write, Read only holds, Stop). It connects
/// only when a connection is opened or something runs.
/// </summary>
internal sealed class DatabasePanel
{
    /// <summary>The queries typed, and the connection picked in each repository: kept when the window is made again (a theme change).</summary>
    private static readonly Dictionary<string, string> Queries = [];
    private static readonly Dictionary<string, string> Picked = [];

    private readonly RunConfigStore _store = AppHost.Instance.Runs;
    private readonly Action<string, SqlConnectionInfo, FrameworkElement> _asFile;
    private string _repo = "";
    private bool _shown;

    private readonly StackPanel _list = new() { Spacing = 2, Padding = new Thickness(8) };
    private readonly StackPanel _saved = new() { Spacing = 2 };
    private readonly StackPanel _offered = new() { Spacing = 2 };
    private readonly TextBlock _offeredTitle = new() { Text = "Found in this project", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 12, 0, 4) };
    private readonly Dictionary<string, Row> _rows = [];
    private IReadOnlyList<FoundConnection> _found = [];
    private (string Repo, DateTime At) _looked;

    private readonly TextBlock _name = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _env = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _readOnly = new() { Text = "Read only", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _add, _edit;
    private readonly Button _open = CrewButton("", "Open as file"), _run = CrewButton("", "Run", primary: true);
    private readonly Button _cancel = CrewButton("", "Cancel"), _save = CrewButton("", "Save", primary: true);
    private readonly MonacoDiffView _editor = new() { Ground = Theme.Current.Page };
    private readonly HashSet<string> _docs = [];
    private readonly Grid _query = new() { RowSpacing = 8 };
    /// <summary>A connection's results: another one's never show under its name.</summary>
    private readonly Dictionary<string, SqlResultsView> _results = [];
    private readonly Grid _resultsHost = new();
    private readonly ScrollViewer _formHost = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly TextBlock _empty = new() { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>The connection being added or changed, and the password typed for it.</summary>
    private SqlConnectionInfo? _editing;
    private readonly Dictionary<string, string> _typed = [];

    public Grid Root { get; } = new();

    public DatabasePanel(Action hide, Action<string, SqlConnectionInfo, FrameworkElement> asFile)
    {
        _asFile = asFile;
        var p = Theme.Current;
        _name.Foreground = Theme.B(p.Text1);
        _readOnly.Foreground = _empty.Foreground = _offeredTitle.Foreground = Theme.B(p.Text2);
        _add = ToolButton("\uE710", "Add a connection");
        _add.Click += (_, _) => Edit(new SqlConnectionInfo { Name = SqlConsole.FreeName(_store.For(_repo).Connections, "Database"), Engine = SqlEngine.PostgreSql, Host = "localhost" });
        _edit = ToolButton("\uE70F", "Edit connection");
        _edit.Click += (_, _) => { if (Now is { } x) Edit(x.Copy()); };
        foreach (var b in new[] { _open, _run, _cancel, _save }) b.Padding = new Thickness(12, 4, 12, 4);
        _open.Click += async (_, _) => { if (Now is { } x) _asFile((await TextAsync(x)).Text, x.Copy(), _open); };
        _run.Click += (_, _) => _ = RunAsync();
        _cancel.Click += (_, _) => EndEdit();
        _save.Click += (_, _) => SaveEdit();

        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(296) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _list.Children.Add(_saved);
        _list.Children.Add(_offeredTitle);
        _list.Children.Add(_offered);
        var left = Column(PanelHead.Bar(null, PanelHead.Title("Database"), null, _add), new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Root.Children.Add(new Border { BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 1, 0), Child = left });

        var box = new RowDefinition { Height = new GridLength(96) };
        _query.RowDefinitions.Add(box);
        _query.SizeChanged += (_, e) => box.Height = new GridLength(Math.Clamp(e.NewSize.Height * 0.28, 76, 200)); // a low panel keeps room for the rows
        _query.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var editor = new Border { Background = Theme.B(p.Page), CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 4, 4, 4), Margin = new Thickness(12, 10, 12, 0), Child = _editor.Root };
        Canvas.SetZIndex(editor, 1);
        _query.Children.Add(editor);
        _editor.Suggesting += on => // the suggestions go over the results, which stay where they are
        {
            Grid.SetRowSpan(editor, on ? 2 : 1);
            editor.Margin = new Thickness(12, 10, 12, on ? Math.Max(8, _query.ActualHeight - box.ActualHeight - 200) : 0);
        };
        Grid.SetRow(_resultsHost, 1);
        _query.Children.Add(_resultsHost);
        var right = Column(PanelHead.Bar(hide, _name, _env, _readOnly, _edit, null, _cancel, _save, _open, _run), new Grid { Children = { _query, _formHost, _empty } });
        Grid.SetColumn(right, 1);
        Root.Children.Add(right);

        _editor.Key += key => { if (key == "runFile") _ = RunAsync(); }; // Ctrl+Enter, or Run in its menu
        _editor.DocSave += (path, text) => // a second after typing: kept here, not in a file
        {
            _editor.SavedDoc(path, text);
            if (_docs.FirstOrDefault(id => PathOf(id) == path) is { } id) Queries[id] = text;
        };
        // Tables and columns while typing: once this connection was opened or ran something, never by typing.
        _editor.SqlSchema = async path => Now is { } x && PathOf(x.Id) == path && GitPage.KeptSchema(x) is { } read && await read is { } s ? GitPage.SqlWire(s, x.Engine) : null;
        _store.Changed += StoreChanged;

        static Grid Column(FrameworkElement head, FrameworkElement body)
        {
            var grid = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star) } }, Children = { head, body } };
            Grid.SetRow(body, 1);
            return grid;
        }
    }

    /// <summary>The window goes: runs on their way stop.</summary>
    public void Close()
    {
        _store.Changed -= StoreChanged;
        foreach (var view in _results.Values) view.Close();
    }

    /// <summary>On screen: the project's files are read for databases again.</summary>
    public bool Shown
    {
        set
        {
            if (_shown == value) return;
            _shown = value;
            if (!value) return;
            Show();
            _ = LookAsync();
        }
    }

    /// <summary>The repository whose connections it has ("": none).</summary>
    public string Repo
    {
        set
        {
            if (_repo == value) return;
            _repo = value;
            _editing = null;
            _found = [];
            _saved.Children.Clear();
            _rows.Clear();
            if (!_shown) return;
            Show();
            _ = LookAsync();
        }
    }

    private SqlConnectionInfo? Now => _repo.Length == 0 ? null : _store.For(_repo).Connections is { Count: > 0 } all ? all.FirstOrDefault(x => x.Id == Picked.GetValueOrDefault(_repo)) ?? all[0] : null;

    private static string PathOf(string id) => $"query/{id}.sql";

    private void StoreChanged(string repo) => App.RunOnUi(() => { if (_shown && string.Equals(repo, _repo, StringComparison.OrdinalIgnoreCase)) Show(); });

    // ---- What's shown ----------------------------------------------------------------------------------------------

    private void Show()
    {
        var saved = _repo.Length == 0 ? [] : _store.For(_repo).Connections.ToList();
        var now = Now;
        foreach (var gone in _rows.Keys.Where(id => saved.All(x => x.Id != id)).ToList())
        {
            _saved.Children.Remove(_rows[gone].Root);
            _rows.Remove(gone);
            if (_results.Remove(gone, out var view)) { view.Close(); _resultsHost.Children.Remove(view.Root); }
            if (_docs.Remove(gone)) _editor.CloseDoc(PathOf(gone));
        }
        for (var i = 0; i < saved.Count; i++)
        {
            if (!_rows.TryGetValue(saved[i].Id, out var row)) row = _rows[saved[i].Id] = new Row(this, saved[i].Id);
            var at = _saved.Children.IndexOf(row.Root);
            if (at != i)
            {
                if (at >= 0) _saved.Children.RemoveAt(at);
                _saved.Children.Insert(i, row.Root);
            }
            row.Show(saved[i], saved[i].Id == now?.Id && _editing is null);
        }
        ShowOffered(saved);
        ShowRight(now);
    }

    private void ShowRight(SqlConnectionInfo? now)
    {
        var x = _editing ?? now;
        var editing = _editing is not null;
        static Visibility If(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
        _name.Text = editing ? now is not null && _store.For(_repo).Connections.Any(c => c.Id == _editing!.Id) ? "Edit connection" : "New connection" : now?.Name ?? "";
        _env.Text = editing ? "" : now?.Environment ?? "";
        _env.Foreground = Theme.B(SqlResultsView.EnvColor(_env.Text));
        _env.Visibility = If(_env.Text.Length > 0);
        _readOnly.Visibility = If(!editing && now is { ReadOnly: true });
        _edit.Visibility = _open.Visibility = _run.Visibility = _query.Visibility = If(!editing && now is not null);
        _cancel.Visibility = _save.Visibility = _formHost.Visibility = If(editing);
        _add.IsEnabled = _repo.Length > 0;
        _empty.Visibility = If(x is null);
        _empty.Text = _repo.Length == 0 ? "Choose a repository in the Git tab" : "No databases yet: add one with +";
        if (editing || now is null) return;
        var path = PathOf(now.Id);
        if (_docs.Add(now.Id))
        {
            _editor.OpenDoc(path, Queries.GetValueOrDefault(now.Id, ""), readOnly: false, "code", null, null);
            _editor.DocTools(path, "query", format: false);
        }
        else _editor.ShowDoc(path, "code");
        foreach (var (id, view) in _results) view.Root.Visibility = If(id == now.Id);
    }

    private void Pick(string id)
    {
        Picked[_repo] = id;
        _editing = null;
        Show();
    }

    // ---- Found in the project --------------------------------------------------------------------------------------

    /// <summary>The databases the project's files name (nothing connects), read again after a minute.</summary>
    private async Task LookAsync()
    {
        var repo = _repo;
        if (repo.Length == 0 || _looked.Repo == repo && DateTime.UtcNow - _looked.At < TimeSpan.FromMinutes(1)) return;
        _looked = (repo, DateTime.UtcNow);
        try
        {
            var found = await Task.Run(() => SqlDiscovery.Find(repo));
            if (repo != _repo) return;
            _found = found;
            ShowOffered(_store.For(repo).Connections);
        }
        catch (Exception ex) { Log.Error("database panel: look", ex); }
    }

    private void ShowOffered(IReadOnlyList<SqlConnectionInfo> saved)
    {
        var p = Theme.Current;
        var left = SqlConsole.NotSaved(_found, saved);
        _offeredTitle.Visibility = left.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_offered.Children.Count == left.Count && _offered.Children.OfType<FrameworkElement>().Select(e => e.Tag).SequenceEqual(left)) return;
        _offered.Children.Clear();
        foreach (var f in left)
        {
            var add = CrewButton("", "Add");
            add.Padding = new Thickness(10, 2, 10, 3);
            add.MinHeight = 0;
            AutomationProperties.SetName(add, "Add " + f.Connection.Name);
            add.Click += (_, _) => Add(f);
            var line = new Grid { ColumnSpacing = 10, Padding = new Thickness(10, 5, 8, 5), Tag = f, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            var text = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = f.Connection.Name, FontSize = 13, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = f.Source, FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
            add.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(text, 1);
            Grid.SetColumn(add, 2);
            line.Children.Add(new FontIcon { Glyph = SqlResultsView.Glyph, FontSize = 14, Foreground = Theme.B(p.Text2) });
            line.Children.Add(text);
            line.Children.Add(add);
            _offered.Children.Add(line);
        }
    }

    private void Add(FoundConnection f)
    {
        var x = f.Connection.Copy();
        x.Id = Guid.NewGuid().ToString("N")[..12];
        x.Name = SqlConsole.FreeName(_store.For(_repo).Connections, x.Name);
        if (Keep(x, string.IsNullOrEmpty(f.Password) ? null : f.Password)) Pick(x.Id);
    }

    // ---- Adding and editing ----------------------------------------------------------------------------------------

    private void Edit(SqlConnectionInfo x)
    {
        if (_repo.Length == 0) return;
        _editing = x;
        _typed.Clear();
        var form = new SqlConnectionForm(_repo, _store, () => _editing, _typed, () => { }, Root);
        form.Root.MaxWidth = 860;
        form.Root.Padding = new Thickness(16, 8, 16, 16);
        form.Root.HorizontalAlignment = HorizontalAlignment.Left;
        _formHost.Content = form.Root;
        form.Fill();
        Show();
    }

    private void EndEdit()
    {
        _editing = null;
        _typed.Clear();
        _formHost.Content = null;
        Show();
    }

    private void SaveEdit()
    {
        if (_editing is not { } x) return;
        if (x.Name.Trim().Length == 0) x.Name = SqlConsole.FreeName(_store.For(_repo).Connections.Where(c => c.Id != x.Id), "Database");
        if (!Keep(x, _typed.TryGetValue(x.Id, out var typed) ? typed : null)) return;
        Picked[_repo] = x.Id;
        if (_rows.TryGetValue(x.Id, out var row)) row.Forget(); // it may point elsewhere now
        EndEdit();
    }

    private bool Keep(SqlConnectionInfo x, string? password)
    {
        try
        {
            if (_store.SaveConnection(_repo, x, password)) return true;
            Toast(Root, "Couldn't save the connection", error: true);
        }
        catch (Exception ex) { Toast(Root, "Couldn't keep the password in the credential locker: " + ex.Message, error: true); }
        return false;
    }

    private async Task RemoveAsync(SqlConnectionInfo x, FrameworkElement at)
    {
        var repo = _repo;
        var used = _store.For(repo).Configs.Count(c => c.Connection == x.Id);
        if (!await InlineConfirm.AtAsync(at, $"Remove {x.Name}?", "Remove", used switch { 0 => null, 1 => "1 run configuration uses it", _ => $"{used} run configurations use it" })) return;
        _store.RemoveConnection(repo, x.Id);
        Queries.Remove(x.Id);
    }

    // ---- Running ---------------------------------------------------------------------------------------------------

    /// <summary>The query as the box has it; before its page is there, as it was typed last.</summary>
    private async Task<MonacoDiffView.DocSelection> TextAsync(SqlConnectionInfo x) =>
        await _editor.SelectionAsync(PathOf(x.Id)) is { } at ? at : new(Queries.GetValueOrDefault(x.Id, ""), -1, -1, -1);

    private async Task RunAsync()
    {
        if (Now is not { } x || _editing is not null) return;
        var at = await TextAsync(x);
        Queries[x.Id] = at.Text;
        if (_rows.TryGetValue(x.Id, out var row) && row.Written != at.Text) row.Light(null); // no table's rows any more
        var (statements, what) = SqlConsole.Pick(at.Text, x.Engine, at.Start, at.End, at.Cursor);
        if (statements.Count == 0) { Toast(Root, $"Nothing to run in {what}", error: true); return; }
        Start(x, statements, what, "query.sql");
    }

    /// <summary>A table's first rows. Its query goes in the box, unless something typed is there.</summary>
    private async Task BrowseAsync(string id, SqlTable table)
    {
        if (Now?.Id != id || _editing is not null) Pick(id);
        if (Now is not { } x || x.Id != id) return;
        var sql = SqlConsole.FirstRowsOf(x.Engine, table);
        var typed = (await TextAsync(x)).Text;
        if (_rows.TryGetValue(id, out var row) && (typed.Trim().Length == 0 || typed == row.Written))
        {
            row.Written = Queries[id] = sql;
            _editor.OpenDoc(PathOf(id), sql, readOnly: false, "code", null, null);
        }
        Start(x, SqlScript.Split(sql, x.Engine), table.Name, table.Name + ".sql");
    }

    private void Start(SqlConnectionInfo x, IReadOnlyList<SqlStatement> statements, string what, string file)
    {
        var (repo, connection) = (_repo, x.Copy());
        if (!_results.TryGetValue(x.Id, out var view))
        {
            view = _results[x.Id] = new SqlResultsView(inPanel: true)
            {
                JumpTo = (job, line) => { if (job.File == "query.sql") _editor.ShowDoc(PathOf(connection.Id), "code", new { line, col = 1, len = 0, focus = true }); },
            };
            view.Root.Visibility = Now?.Id == x.Id ? Visibility.Visible : Visibility.Collapsed;
            _resultsHost.Children.Add(view.Root);
        }
        view.Start(new SqlJob
        {
            Id = "panel:" + x.Id,
            Repo = repo,
            File = file,
            ConfigName = x.Name,
            Connection = connection,
            Password = _store.Password(x.Id),
            Statements = statements,
            Options = new SqlRunOptions(SqlConsole.FirstRows, Rollback: false, ReadOnly: x.ReadOnly),
            Writes = SqlScript.AnyWrites(statements, x.Engine),
            What = what,
            Schema = () => GitPage.SchemaOf(_store, repo, connection),
        });
    }

    // ---- A connection's row ----------------------------------------------------------------------------------------

    /// <summary>A connection: its name and environment, and once it's opened its tables under it.</summary>
    private sealed class Row
    {
        private readonly DatabasePanel _panel;
        private readonly string _id;
        private readonly FontIcon _chevron = new() { Glyph = "\uE76C", FontSize = 10 };
        private readonly TextBlock _name = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _env = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _fill, _card;
        private readonly Border _under = new() { Visibility = Visibility.Collapsed };
        private ItemsRepeater? _tables;
        private IReadOnlyList<SqlTable>? _all;
        private SqlTable? _on;
        private SqlConnectionInfo? _x;
        private bool _picked, _open;
        private int _reads;

        public StackPanel Root { get; }
        /// <summary>The query a click on a table put in the box.</summary>
        public string? Written { get; set; }

        public Row(DatabasePanel panel, string id)
        {
            (_panel, _id) = (panel, id);
            var p = Theme.Current;
            _name.Foreground = Theme.B(p.Text1);
            _chevron.Foreground = Theme.B(p.Text2);
            var line = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            var column = 0;
            foreach (var e in new FrameworkElement[] { _chevron, new FontIcon { Glyph = SqlResultsView.Glyph, FontSize = 14, Foreground = Theme.B(p.Text2) }, _name, _env })
            {
                Grid.SetColumn(e, column++);
                line.Children.Add(e);
            }
            _fill = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card2), Opacity = 0 };
            _card = Pressable(new Border { Background = Theme.B(p.Card2, 0), CornerRadius = new CornerRadius(6), Height = 32, Padding = new Thickness(10, 0, 12, 0), Child = line }, Click);
            _card.ContextFlyout = new MenuFlyout
            {
                Items =
                {
                    MenuItem("Edit", "\uE70F", () => { if (_x is { } x) _panel.Edit(x.Copy()); }),
                    MenuItem("Refresh tables", "\uE72C", () => { if (_open) _ = ReadAsync(fresh: true); else Click(); }),
                    MenuItem("Remove", "\uE74D", () => { if (_x is { } x) _ = _panel.RemoveAsync(x, _card!); }),
                },
            };
            Root = new StackPanel { Children = { new Grid { Children = { _fill, _card } }, _under } };
        }

        public void Show(SqlConnectionInfo x, bool picked)
        {
            (_x, _picked) = (x, picked);
            _name.Text = x.Name;
            _name.FontWeight = _open ? FontWeights.SemiBold : FontWeights.Normal;
            _env.Text = x.Environment;
            _env.Foreground = Theme.B(SqlResultsView.EnvColor(x.Environment));
            _chevron.Glyph = _open ? "\uE70D" : "\uE76C";
            // The table whose rows show has the highlight; its connection when there's none.
            _fill.Opacity = picked && (_on is null || !_open) ? 1 : 0;
            Fill(_on, picked);
            AutomationProperties.SetName(_card, "Database: " + x.Name + (x.Environment.Length > 0 ? ", " + x.Environment : ""));
        }

        /// <summary>Its tables aren't what they were (another database now): closed until it's opened again.</summary>
        public void Forget()
        {
            _reads++;
            (_open, _all, _on, _tables) = (false, null, null, null);
            _under.Child = null;
            _under.Visibility = Visibility.Collapsed;
        }

        /// <summary>Picks it and opens it (that connects), or closes the one that's picked.</summary>
        private void Click()
        {
            if (!_open)
            {
                _open = true;
                _under.Visibility = Visibility.Visible;
                if (_all is null) _ = ReadAsync(fresh: false);
            }
            else if (_picked)
            {
                _open = false;
                _under.Visibility = Visibility.Collapsed;
            }
            _panel.Pick(_id);
        }

        private async Task ReadAsync(bool fresh)
        {
            if (_x is not { } x) return;
            var read = ++_reads;
            var p = Theme.Current;
            var bones = SkeletonLines(4, 12, 0.6);
            bones.Margin = new Thickness(34, 8, 24, 8);
            _under.Child = bones;
            var schema = await GitPage.SchemaOf(_panel._store, _panel._repo, x, fresh);
            if (read != _reads) return;
            _all = schema?.Tables;
            if (_all is null)
            {
                var again = CrewButton("\uE72C", "Retry", text: true);
                again.Click += (_, _) => _ = ReadAsync(fresh: true);
                _under.Child = new StackPanel { Padding = new Thickness(34, 6, 8, 6), Spacing = 4, Children = { new TextBlock { Text = $"Couldn't connect to {x.Name}", FontSize = 12.5, Foreground = Theme.B(p.CriticalText), TextWrapping = TextWrapping.Wrap }, again } };
                return;
            }
            if (_all.Count == 0)
            {
                _under.Child = new TextBlock { Text = "No tables", FontSize = 12.5, Foreground = Theme.B(p.Text2), Margin = new Thickness(34, 6, 8, 6) };
                return;
            }
            var schemas = _all.Select(t => t.Schema).Distinct().Count() > 1;
            _tables = new ItemsRepeater { Layout = new StackLayout(), ItemsSource = _all, ItemTemplate = new RowFactory(o => TableRow((SqlTable)o, schemas)) };
            _under.Child = _tables;
        }

        private Border TableRow(SqlTable table, bool schema)
        {
            var p = Theme.Current;
            var name = schema && table.Schema is not ("" or "public" or "dbo") ? table.Schema + "." + table.Name : table.Name;
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new FontIcon { Glyph = table.View ? "\uE890" : "\uE80A", FontSize = 13, Foreground = Theme.B(p.Text2) },
                    new TextBlock { Text = name, FontSize = 13, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center },
                },
            };
            var fill = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card2), Opacity = table == _on && _picked ? 1 : 0 };
            var card = Pressable(new Border { Background = Theme.B(p.Card2, 0), CornerRadius = new CornerRadius(6), Height = 30, Padding = new Thickness(34, 0, 10, 0), Child = line }, () =>
            {
                Light(table);
                _ = _panel.BrowseAsync(_id, table);
            });
            AutomationProperties.SetName(card, "Table: " + name);
            return new Border { Tag = fill, Child = new Grid { Children = { fill, card } } };
        }

        /// <summary>The table whose rows are shown.</summary>
        public void Light(SqlTable? table)
        {
            Fill(_on, false);
            _on = table;
            if (_x is { } x) Show(x, _picked);
        }

        private void Fill(SqlTable? table, bool on)
        {
            if (table is not null && _all is { } all && _tables?.TryGetElement(((IList<SqlTable>)all).IndexOf(table)) is Border { Tag: Border fill }) fill.Opacity = on ? 1 : 0;
        }
    }
}
