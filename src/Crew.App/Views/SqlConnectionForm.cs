using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Runs;
using Crew.Core.Sql;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A database connection's form: name, engine, where, who, SSL, its environment, read only; Test and Remove. In a .sql
/// file's run configuration (<see cref="RunConfigView"/>) and in the Database panel (<see cref="DatabasePanel"/>). It
/// changes the connection it's given; saving it (the password to the credential locker) is its owner's.
/// </summary>
internal sealed class SqlConnectionForm
{
    private readonly string _repo;
    private readonly RunConfigStore _store;
    private readonly Func<SqlConnectionInfo?> _conn;
    /// <summary>Passwords typed and not saved yet, by connection.</summary>
    private readonly Dictionary<string, string> _passwords;
    private readonly Action _changed;
    private readonly FrameworkElement _at;
    private readonly List<Action> _fills = [];
    private bool _filling;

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

    public StackPanel Root { get; } = new();

    /// <summary>What Remove does (null: there's no Remove).</summary>
    public Func<SqlConnectionInfo, Button, Task>? Remove { get; init; }

    /// <param name="conn">The connection it shows now; null: none, and the form is hidden.</param>
    /// <param name="at">Where a toast shows.</param>
    public SqlConnectionForm(string repo, RunConfigStore store, Func<SqlConnectionInfo?> conn, Dictionary<string, string> passwords, Action changed, FrameworkElement at)
    {
        (_repo, _store, _conn, _passwords, _changed, _at) = (repo, store, conn, passwords, changed, at);
        var holder = Root;
        void Edit(Action<SqlConnectionInfo> change)
        {
            if (_filling || _conn() is not { } x) return;
            change(x);
            _changed();
        }
        TextBox Field(string placeholder, double width, Func<SqlConnectionInfo, string> read, Action<SqlConnectionInfo, string> write)
        {
            var box = new TextBox { PlaceholderText = placeholder, Width = width };
            AutomationName(box, placeholder);
            box.TextChanged += (_, _) =>
            {
                var value = box.Text.Trim();
                if (_conn() is { } now && value != read(now)) Edit(x => write(x, value));
            };
            _fills.Add(() => { if (_conn() is { } x && box.Text.Trim() != read(x)) box.Text = read(x); });
            return box;
        }

        var name = Field("Name", 300, x => x.Name, (x, v) => x.Name = v);
        // What the engine shows and hides (set once the rows below are built).
        Action<SqlEngine> showEngine = _ => { };
        var (engine, pickEngine) = SettingsKit.Segmented(Engines, nameof(SqlEngine.PostgreSql), v =>
        {
            if (_conn() is not { } now || now.Engine.ToString() == v) return;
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
            if (_conn()?.Port != value) Edit(x => x.Port = value);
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
            if (_conn() is { } x && (x.Host.Trim().Length == 0 || x.User.Trim().Length == 0))
            {
                Toast(_at, "Fill in the host and user first", error: true);
                return;
            }
            databases.OpenAt(database);
        };
        databases.Opening += async () =>
        {
            if (_conn() is not { } x) return;
            var password = _passwords.TryGetValue(x.Id, out var typed) ? typed : _store.Password(x.Id);
            var copy = x.Copy();
            databases.Set([], "");
            databases.Loading(true);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(SqlEngines.ConnectTimeout + 10));
            var (names, error) = await Task.Run(() => SqlEngines.DatabasesAsync(copy, password, _repo, cts.Token));
            databases.Loading(false);
            if (error is not null) Toast(_at, "Couldn't list the databases: " + error, error: true);
            databases.Set([.. names.Select(n => new SearchPicker.Choice(n, n))], database.Text);
        };
        databases.Changed += tag => { if (tag.Length > 0 && database.Text != tag) database.Text = tag; };
        var password = new PasswordBox { Width = 300 };
        AutomationName(password, "Password");
        password.PasswordChanged += (_, _) =>
        {
            if (_filling || _conn() is not { } x || password.Password == (_passwords.TryGetValue(x.Id, out var typed) ? typed : "")) return;
            _passwords[x.Id] = password.Password;
            _changed();
        };
        var (ssl, pickSsl) = SettingsKit.Segmented(SslChoices, nameof(SqlSsl.Default),
            v => { if (_conn()?.Ssl.ToString() != v) Edit(x => x.Ssl = Enum.Parse<SqlSsl>(v)); }, hint: SslHint);
        var (env, pickEnv) = SettingsKit.Segmented([("", "None"), (SqlConnectionInfo.Dev, "Dev"), (SqlConnectionInfo.Staging, "Staging"), (SqlConnectionInfo.Prod, "Prod")],
            "", v => { if (_conn()?.Environment != v) Edit(x => x.Environment = v); });
        var readOnly = SettingsKit.Switch(new ToggleSwitch(), "Read only");
        readOnly.Toggled += (_, _) => { if (_conn()?.ReadOnly != readOnly.IsOn) Edit(x => x.ReadOnly = readOnly.IsOn); };
        var test = CrewButton("\uE9D9", "Test");
        test.Click += async (_, _) => { if (_conn() is { } x) await TestAsync(x, test); };
        var remove = CrewButton("\uE74D", "Remove", text: true);
        remove.Click += async (_, _) => { if (_conn() is { } x && Remove is { } run) await run(x, remove); };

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
        _fills.Add(() =>
        {
            if (_conn() is not { } x)
            {
                holder.Visibility = Visibility.Collapsed;
                return;
            }
            holder.Visibility = Visibility.Visible;
            remove.Visibility = Remove is null ? Visibility.Collapsed : Visibility.Visible;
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
    }

    /// <summary>Shows the connection's values as they are now.</summary>
    public void Fill()
    {
        _filling = true;
        try { foreach (var fill in _fills) fill(); }
        finally { _filling = false; }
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
            Toast(_at, ok ? $"Connected · {text}" : $"Couldn't connect: {text}", error: !ok);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or ArgumentException)
        {
            Toast(_at, "Couldn't connect: " + ex.Message, error: true);
        }
        finally { button.IsEnabled = true; }
    }

    private static SettingRow RowOf(string label, params UIElement[] controls) => new(label, null, controls);

    private static void AutomationName(FrameworkElement e, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(e, name);

    private static Button BrowseButton(string name, Func<Task> pick) => InterpreterPicker.BrowseButton(name, pick);

    /// <summary>A path inside the repo from its top with "/", else the full path.</summary>
    private string InRepo(string full) => RepoFileOps.Rel(_repo, full) is { } rel ? rel.Replace('\\', '/') : full;

    private static Task<string?> PickFileAsync(IReadOnlyList<string> types) => InterpreterPicker.PickFileAsync(types);
}
