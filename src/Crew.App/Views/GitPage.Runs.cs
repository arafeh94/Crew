using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Projects;
using Crew.Core.Runs;
using Crew.Core.Settings;
using Crew.Core.Sql;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Running the Git tab's files with run configurations (<see cref="RunConfig"/>): Run uses the file's default (the one
/// used last; with none, what the project has: Python in its venv, tsx for TypeScript …), Run with… picks one, and a
/// file that still needs something (a .sql file's database) opens its Run configuration tab instead. A program runs in
/// a terminal in the bottom panel; a .sql file runs in Crew, its results in a tab of the bottom panel.
/// </summary>
internal sealed partial class GitPage
{
    private RunConfigStore Runs => _host.Runs;

    /// <summary>What Run says for a file ("Run", "Run tests"), or null when Crew doesn't run it.</summary>
    private string? RunLabel(string rel)
    {
        if (_repo.Length == 0 || RunKinds.Of(rel) is null) return null;
        var c = Runs.For(_repo).Default(rel) ?? ProjectRuns.Detect(_repo, rel, File.Exists, CodeFormat.OnPath, ProjectOf(_repo));
        return c is { Kind: RunKinds.Python, TestRunner: "pytest" or "unittest" } ? "Run tests" : "Run";
    }

    /// <summary>The editor's right-click menu for a file: Run or Run Tests, and Run with… (as <see cref="RunLabel"/>).</summary>
    private void ShowRunTools(FileTab t)
    {
        var run = t.Repo == _repo ? RunLabel(t.Path) : null;
        _fileCode.DocTools(t.Key, run is null ? "" : run == "Run tests" ? "test" : "run", t.Formatter is not null, FormatsOnSave(t));
        if (t == _activeTab) ShowActions();
    }

    /// <summary>
    /// Run and Run with… for a file, as every menu that runs files has them (the Files tree's, the Changes pane's,
    /// Commit's list, the tab's): Run uses the file's default configuration, Run with… lists them all
    /// (<see cref="RunWithItems"/>). <paramref name="leaving"/> runs first for each item (Commit's panel closes before a
    /// run or a tab opens).
    /// </summary>
    private void AddRunItems(IList<MenuFlyoutItemBase> items, string rel, Action? leaving = null)
    {
        // A .browser file: open its link in Crew's browser (with the file as it is now), or edit it.
        if (Crew.Core.Browser.BrowserFile.Is(rel))
        {
            if (items.Count > 0 && items[^1] is not MenuFlyoutSeparator) items.Add(new MenuFlyoutSeparator());
            items.Add(MenuItem("Open in browser", "\uE774", () => { leaving?.Invoke(); _ = LaunchBrowserFileAsync(rel); }));
            items.Add(MenuItem("Edit", "\uE70F", () => { leaving?.Invoke(); _ = OpenTabAsync(rel, focus: true, edit: true); }));
            items.Add(new MenuFlyoutSeparator());
        }
        // The file's viewer's own commands (the SQL package's Browse tables, Show UML) and Run: one group, set apart.
        var commands = FileHandlerHost.ViewerFor(rel)?.Commands ?? [];
        var label = RunLabel(rel);
        if (commands.Count == 0 && label is null) return;
        if (commands.Count > 0 && items.Count > 0 && items[^1] is not MenuFlyoutSeparator) items.Add(new MenuFlyoutSeparator());
        foreach (var c in commands) items.Add(MenuItem(c.Label, c.Icon, () => { leaving?.Invoke(); RunViewerCommand(rel, c.Id); }));
        if (label is not null)
        {
            items.Add(MenuItem(label, "\uE768", () => { leaving?.Invoke(); RunFile(rel); }, "Ctrl+Shift+F10"));
            var with = new MenuFlyoutSubItem { Text = "Run with…", Icon = new FontIcon { Glyph = RunConfigView.Glyph } };
            foreach (var item in RunWithItems(rel, leaving)) with.Items.Add(item);
            items.Add(with);
        }
        if (commands.Count > 0) items.Add(new MenuFlyoutSeparator());
    }

    /// <summary>
    /// Run with…'s items, the same in every menu (the Files tree's, the Changes pane's, Commit's list, the tab's, the
    /// editor's): the file's configurations, the one used last first (its database or program at the right), then New
    /// configuration… and Edit configurations…. <paramref name="leaving"/> runs first for each.
    /// </summary>
    private List<MenuFlyoutItemBase> RunWithItems(string rel, Action? leaving = null)
    {
        var list = new List<MenuFlyoutItemBase>();
        var runs = Runs.For(_repo);
        foreach (var c in runs.For(rel))
        {
            var item = MenuItem(c.Name, RunConfigView.KindGlyph(c.Kind), () => { leaving?.Invoke(); RunFile(rel, c); });
            item.KeyboardAcceleratorTextOverride = RunConfigView.Describe(c, runs);
            list.Add(item);
        }
        if (list.Count > 0) list.Add(new MenuFlyoutSeparator());
        list.Add(MenuItem("New configuration…", "\uE710", () => { leaving?.Invoke(); OpenRuns(rel, add: true); }));
        list.Add(MenuItem("Edit configurations…", RunConfigView.Glyph, () => { leaving?.Invoke(); OpenRuns(rel); }));
        return list;
    }

    /// <summary>Run with… from the editor's right-click menu: the same items, as a menu where the page's was.</summary>
    private void ShowRunWithAt(double x, double y)
    {
        if (_activeTab is not { IsFile: true } t || RunLabel(t.Path) is null) return;
        var menu = new MenuFlyout();
        foreach (var item in RunWithItems(t.Path)) menu.Items.Add(item);
        menu.ShowAt(_fileCode.Root, new Windows.Foundation.Point(x, y));
    }

    /// <summary>
    /// The file's Run configuration tab (made, or picked): <paramref name="select"/> a configuration, or
    /// <paramref name="add"/> a new one.
    /// </summary>
    private async Task OpenRunsTabAsync(string rel, string? select = null, bool add = false)
    {
        Crew.App.Services.Log.Write($"runs: open the configurations of {rel} in {(_repo.Length == 0 ? "no repo" : Name(_repo))}{(add ? " (new)" : select is not null ? " (" + select + ")" : "")}");
        if (_repo.Length == 0) return;
        if (!FilesShown)
        {
            _tabs.Select(FilesTab);
            ShowLeft();
        }
        var t = _tabsHere.Tabs.FirstOrDefault(o => o.Runs && o.Path == rel);
        if (t is null)
        {
            var view = new RunConfigView(_repo, rel, Runs);
            t = new FileTab { Repo = _repo, Path = rel, Configs = view };
            var tab = t;
            view.DirtyChanged += () =>
            {
                tab.Dirty = view.Dirty;
                PaintTab(tab);
                if (tab == _activeTab) ShowFoot();
            };
            view.Run = c => RunFile(tab.Path, c);
            view.Saved += () => { foreach (var o in OpenTabs(o => o.IsFile && o.Path == tab.Path)) ShowRunTools(o); };
            AddTab(t);
        }
        if (add) t.Configs!.AddNew();
        else if (select is not null) t.Configs!.Select(select);
        await ShowTabAsync(t, null);
    }

    /// <summary>The configurations tab from a menu: what goes wrong on the way is logged and told, not dropped.</summary>
    private async void OpenRuns(string rel, bool add = false)
    {
        try { await OpenRunsTabAsync(rel, add: add); }
        catch (Exception ex)
        {
            Crew.App.Services.Log.Error("runs: open the configurations of " + rel, ex);
            Toast(_root, "Couldn't open the configurations: " + First(ex.Message), error: true);
        }
    }

    /// <summary>A file or folder moved: its configurations follow it (as its tabs do).</summary>
    private void RunsMoved(string from, string to)
    {
        if (_repo.Length > 0 && Runs.For(_repo).Moved(from, to)) Runs.Save(_repo);
    }

    /// <summary>
    /// Runs a file with <paramref name="pick"/>, else its default configuration (Run in its menus, Ctrl+Shift+F10). One
    /// that still needs something (a .sql file's database) opens the file's Run configuration tab instead. A program
    /// runs in a new terminal in the bottom panel, the file saved first if its tab has edits; a .sql file runs in Crew.
    /// </summary>
    private async void RunFile(string rel, RunConfig? pick = null)
    {
        var repo = _repo;
        if (repo.Length == 0) return;
        var name = RepoFileOps.NameOf(rel);
        var runs = Runs.For(repo);
        var c = pick ?? runs.Default(rel) ?? ProjectRuns.Detect(repo, rel, File.Exists, CodeFormat.OnPath, runs.Project);
        if (c is null)
        {
            Toast(_root, $"Crew doesn't know how to run {name}", error: true);
            return;
        }
        var kept = runs.Configs.Contains(c);
        if (RunConfigs.Missing(c, runs) is { } why)
        {
            await OpenRunsTabAsync(rel, select: kept ? c.Id : null, add: !kept && runs.For(rel).Count == 0);
            Toast(_root, $"{name}: {why}");
            return;
        }
        if (c.Kind == RunKinds.Sql)
        {
            if (await RunSqlAsync(repo, rel, c, runs) && kept) Runs.Used(repo, c, DateTimeOffset.Now);
            return;
        }
        if (OpenTabs(t => t.IsFile && t.Repo == repo && t.Path == rel && t.Dirty).FirstOrDefault() is { } edited && !await SaveTabAsync(edited))
        {
            Toast(_root, $"{name} isn't saved: not run", error: true);
            return;
        }
        // In the project's environment (Project settings): its .env files, variables, working folder and source folders.
        var (run, problem) = ProjectRuns.Command(repo, c, runs.Project, ReadIfThere, SourceRoots(repo), name => ProjectSecrets.Value(Runs, repo, name), EnvFile.Process());
        if (run is null)
        {
            Toast(_root, problem ?? $"Crew doesn't know how to run {name}", error: true);
            return;
        }
        if (run.Folder is { } folder && !Directory.Exists(folder))
        {
            Toast(_root, $"The working folder {folder} isn't there", error: true);
            return;
        }
        var terminal = Terminals.NewId();
        MainWindow.OpenDocked(terminal);
        var command = new ProjectCommand { Program = "terminal", Project = run.Folder ?? repo, Title = run.Title, Command = run.Command };
        if (CommandRunner.Run(command, _host.Settings, terminal, run.Env) is { } error)
        {
            Toast(_root, error, error: true);
            return;
        }
        Log.Write($"git files: {run.Title} in {Name(repo)}");
        OfferFix(terminal, repo, run.Title, run.Command);
        if (kept) Runs.Used(repo, c, DateTimeOffset.Now);
    }

    /// <summary>
    /// Runs a .sql file on its configuration's database: the selection, else the statement at the cursor (Auto), or the
    /// whole script; from the editor as it is (edits not saved yet included), else from the folder. The results show in
    /// the configuration's tab in the bottom panel (where a script that can change a Prod database asks first). False:
    /// it didn't run.
    /// </summary>
    private async Task<bool> RunSqlAsync(string repo, string rel, RunConfig c, RepoRuns runs)
    {
        if (runs.ConnectionOf(c) is not { } connection) return false;
        var name = RepoFileOps.NameOf(rel);
        var engine = connection.Engine;
        var open = OpenTabs(t => t.IsFile && t.Repo == repo && t.Path == rel).FirstOrDefault();
        var editor = open is null ? null : await _fileCode.SelectionAsync(open.Key);
        string text;
        if (editor is not null) text = editor.Text;
        else
        {
            try { text = (await Task.Run(() => RepoFiles.Read(RepoFileOps.Full(repo, rel)))).Text ?? ""; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Toast(_root, $"Couldn't read {name}: {First(ex.Message)}", error: true);
                return false;
            }
        }
        IReadOnlyList<SqlStatement> statements;
        string what;
        if (c.Mode == SqlRunMode.Auto && editor is { Start: >= 0 } sel && sel.End > sel.Start)
            (statements, what) = (SqlScript.SplitPart(text, engine, sel.Start, sel.End), "the selection");
        else if (c.Mode == SqlRunMode.Auto && editor is { Cursor: >= 0 } at)
            (statements, what) = (SqlScript.At(text, engine, at.Cursor) is { } one ? [one] : [], "the statement at the cursor");
        else (statements, what) = (SqlScript.Split(text, engine), name);
        if (statements.Count == 0)
        {
            Toast(_root, $"Nothing to run in {what}", error: true);
            return false;
        }
        var writes = SqlScript.AnyWrites(statements, engine);
        App.RunSql(new SqlJob
        {
            Id = c.Id,
            Repo = repo,
            File = rel,
            ConfigName = c.Name,
            Connection = connection.Copy(),
            Password = Runs.Password(connection.Id),
            Statements = statements,
            Options = new SqlRunOptions(Math.Max(1, c.RowLimit), c.Rollback, connection.ReadOnly, Math.Max(0, c.TimeoutSeconds)),
            Writes = writes,
            What = what,
            Jump = line => JumpTo(repo, rel, line),
            Schema = () => SqlSchemaAsync(repo, rel),
        });
        return true;
    }

    /// <summary>A line of a file run as SQL (an error's, from its results tab): the file in Files, at that line.</summary>
    private void JumpTo(string repo, string rel, int line)
    {
        if (repo != _repo)
        {
            Toast(_root, $"{RepoFileOps.NameOf(rel)} is in {Name(repo)}: open that repository first", error: true);
            return;
        }
        ShowCode(rel, line);
    }

    private static readonly Dictionary<string, (DateTime At, Task<SqlSchemaInfo?> Read)> SqlSchemas = [];

    /// <summary>What tells one database from another (never shown).</summary>
    private static string SqlKey(SqlConnectionInfo c) => $"{c.Id}|{c.Engine}|{c.Host}|{c.Port}|{c.Database}|{c.User}";

    /// <summary>
    /// A .sql file's database (its default run configuration's connection): tables, columns and foreign keys, read
    /// once and kept 5 minutes per connection (a minute when it couldn't be read). Null: no SQL configuration.
    /// </summary>
    private Task<SqlSchemaInfo?> SqlSchemaAsync(string repo, string rel, bool fresh = false)
    {
        if (Runs.For(repo).SqlFor(rel) is not var (_, connection)) return Task.FromResult<SqlSchemaInfo?>(null);
        var key = SqlKey(connection);
        lock (SqlSchemas)
        {
            if (!fresh && SqlSchemas.TryGetValue(key, out var kept) && DateTime.UtcNow - kept.At < TimeSpan.FromMinutes(kept.Read is { IsCompletedSuccessfully: true, Result: null } ? 1 : 5))
                return kept.Read;
            var copy = connection.Copy();
            var password = Runs.Password(connection.Id);
            var read = Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var (schema, error) = await SqlSchema.ReadAsync(copy, password, repo, cts.Token);
                Log.Write(schema is null ? $"sql schema: {copy.Name}: {error}" : $"sql schema: {copy.Name}: {schema.Tables.Count} tables, {schema.Keys.Count} keys");
                return schema;
            });
            SqlSchemas[key] = (DateTime.UtcNow, read);
            return read;
        }
    }

    /// <summary>
    /// What Ask Claude is told about a .sql file's database (no password): its engine and database, then each table
    /// with its columns and the foreign keys, cut short for a big database. Null: no SQL configuration or no schema.
    /// </summary>
    private async Task<string?> SqlContextAsync(string repo, string rel)
    {
        if (Runs.For(repo).SqlFor(rel) is not var (c, connection)) return null;
        var schema = await SqlSchemaAsync(repo, rel);
        var text = new System.Text.StringBuilder();
        text.Append($"{rel} runs on {SqlConnectionInfo.EngineName(connection.Engine)}, database \"{connection.Database}\" (run configuration \"{c.Name}\"");
        text.Append(connection.ReadOnly ? ", read only)." : ").");
        if (schema is null) return text.Append(" Its tables couldn't be read.").ToString();
        text.Append("\nTables (columns):");
        foreach (var t in schema.Tables)
        {
            if (text.Length > 24000) { text.Append("\n…and more tables."); break; }
            text.Append($"\n- {(t.Schema.Length > 0 && t.Schema != "public" && t.Schema != "dbo" && t.Schema != "main" ? t.Schema + "." : "")}{t.Name} ({string.Join(", ", t.Columns)})");
        }
        if (schema.Keys.Count > 0)
        {
            text.Append("\nForeign keys:");
            foreach (var k in schema.Keys.Take(400)) text.Append($"\n- {k.Table}.{k.Column} -> {k.RefTable}.{k.RefColumn}");
        }
        return text.ToString();
    }
}
