using System.Text.Json;
using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Runs;
using Crew.Core.Sql;
using Microsoft.UI.Xaml;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// What a database viewer (meta.json "database": the SQL package) asks of the page through CrewHandler.sql: the file's
/// database (its SQL run configuration's, else the repository's used last), its tables, a page of a table's rows, the
/// SQL an edit will run, and the edits applied (one transaction; never on a read-only connection; on Prod only once the
/// page's confirm said so). The password stays here: the page never sees it, nor the connection's host or user.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>A database's tables, keys and engine as the code page and the SQL package take them.</summary>
    internal static object SqlWire(SqlSchemaInfo s, SqlEngine engine) => new
    {
        engine = engine.ToString(),
        tables = s.Tables.Select(x => new
        {
            name = x.Name, schema = x.Schema, columns = x.Columns, view = x.View,
            detail = x.Detail?.Select(c => new { name = c.Name, type = c.Type, nullable = c.Nullable, key = c.Key }),
        }),
        keys = s.Keys.Select(k => new { table = k.Table, column = k.Column, refTable = k.RefTable, refColumn = k.RefColumn }),
    };

    /// <summary>
    /// The Database panel's query as a file of the repository: the box asks its name, and it opens in Files with a run
    /// configuration on that database.
    /// </summary>
    internal void SqlAsFile(string text, SqlConnectionInfo connection, FrameworkElement at, Action show)
    {
        var repo = _repo;
        if (repo.Length == 0) return;
        bool Taken(string name) => File.Exists(RepoFileOps.Full(repo, name));
        var box = new NameBox("New SQL file", "File name", "Create", RepoFileOps.NameProblem)
        {
            Note = "In " + Name(repo) + " \u00B7 a/b.sql makes folders",
            Blank = () => Enumerable.Range(1, 999).Select(n => n == 1 ? "query.sql" : $"query-{n}.sql").First(n => !Taken(n)),
        };
        box.Done = async name =>
        {
            var rel = name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ? name : name + ".sql";
            try
            {
                var made = await Task.Run(() =>
                {
                    var file = RepoFileOps.NewFile(repo, rel);
                    File.WriteAllText(RepoFileOps.Full(repo, rel), text);
                    return file;
                });
                if (repo == _repo) _undo.Push([made]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                Toast(_root, First(ex.Message), error: true);
                return;
            }
            Runs.For(repo).Configs.Add(new RunConfig { Name = RepoFileOps.NameOf(rel), File = rel, Kind = RunKinds.Sql, Connection = connection.Id });
            Runs.Save(repo);
            show();
            if (repo != _repo) return;
            OpenParents(rel);
            await LoadDirAsync();
            JumpTo(repo, rel, 1);
        };
        box.ShowAt(at);
    }

    private void ViewerSqlIn()
    {
        // A file's database was picked or changed in its run configuration: its open viewer reads the tables again.
        Runs.Changed += repo =>
        {
            foreach (var t in AllTabs(x => x.IsFile && x.Repo == repo && x.Viewer is { Database: true })) _fileCode.ViewerCommand(t.Key, "connection");
        };
        _fileCode.ViewerSql += (req, key, op, args) => _ = ViewerSqlAsync(req, key, op, args);
        _fileCode.ViewerCommandPicked += (key, id) =>
        {
            if (ViewerTab(key) is not { } t || t.Viewer?.Commands?.Any(c => c.Id == id) != true) return;
            if (t.View != "preview") SetView(t, "preview");
            _fileCode.ViewerCommand(key, id);
        };
    }

    /// <summary>Runs a viewer's command on a file from a menu: its tab opens (or comes in front) in Preview, and the page hears the command.</summary>
    private async void RunViewerCommand(string rel, string id)
    {
        try
        {
            await OpenTabAsync(rel, focus: true);
            if (OpenTabs(x => x.IsFile && x.Path == rel).FirstOrDefault() is not { Viewer: not null } t) return;
            if (t.View != "preview") SetView(t, "preview");
            _fileCode.ViewerCommand(t.Key, id);
        }
        catch (Exception ex) { Log.Error("viewer command " + id, ex); }
    }

    private async Task ViewerSqlAsync(int req, string key, string op, JsonElement args)
    {
        string S(string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        int I(string name, int or) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : or;
        bool B(string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        try
        {
            if (ViewerTab(key) is not { Viewer.Database: true } t) { _fileCode.ViewerData(req, false, null, "That file isn't open any more."); return; }
            var runs = Runs.For(t.Repo);
            var found = runs.SqlFor(t.Path);
            if (op == "choose")
            {
                // No database yet, or another one: the file's configurations, a new SQL one when it has none.
                if (t.Repo == _repo) OpenRuns(t.Path, add: !runs.For(t.Path).Any(c => c.Kind == RunKinds.Sql));
                _fileCode.ViewerData(req, true, null);
                return;
            }
            if (found is not var (config, connection))
            {
                _fileCode.ViewerData(req, op == "info", op == "info" ? new { connected = false } : null, "Choose a database for this file first.");
                return;
            }
            switch (op)
            {
                case "info":
                    _fileCode.ViewerData(req, true, new
                    {
                        connected = true, key = SqlKey(connection).GetHashCode(), name = connection.Name, config = config.Name, engine = connection.Engine.ToString(),
                        database = connection.Database, environment = connection.Environment, readOnly = connection.ReadOnly, prod = connection.IsProd,
                        own = string.Equals(config.File, t.Path, StringComparison.OrdinalIgnoreCase),
                    });
                    return;
                case "schema":
                {
                    var s = await SqlSchemaAsync(t.Repo, t.Path, fresh: B("refresh"));
                    if (s is null) _fileCode.ViewerData(req, false, null, $"Couldn't read the tables of {connection.Name}.");
                    else _fileCode.ViewerData(req, true, SqlWire(s, connection.Engine));
                    return;
                }
                case "rows":
                {
                    var order = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("order", out var o) && o.ValueKind == JsonValueKind.Array
                        ? o.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
                    var copy = connection.Copy();
                    var password = Runs.Password(connection.Id);
                    var (schema, table, where, desc) = (S("schema"), S("table"), S("where"), B("desc"));
                    var (limit, offset) = (Math.Clamp(I("limit", 200), 1, SqlBrowse.MaxPage), Math.Max(0, I("offset", 0)));
                    var started = DateTime.UtcNow;
                    var (grid, error) = await Task.Run(async () =>
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(10, config.TimeoutSeconds)));
                        return await SqlBrowse.RowsAsync(copy, password, t.Repo, schema, table, order, desc, where.Trim().Length == 0 ? null : where, limit, offset, cts.Token);
                    });
                    Log.Write($"timing: sql rows {table}: {(DateTime.UtcNow - started).TotalMilliseconds:0} ms");
                    if (grid is null) _fileCode.ViewerData(req, false, null, error ?? "Couldn't read the rows.");
                    else _fileCode.ViewerData(req, true, new { columns = grid.Columns, rows = grid.Rows, more = grid.More });
                    return;
                }
                case "preview":
                case "apply":
                {
                    var edits = EditsOf(args);
                    var (schema, table) = (S("schema"), S("table"));
                    if (op == "preview")
                    {
                        _fileCode.ViewerData(req, true, new { sql = edits.Select(e => SqlBrowse.Preview(connection.Engine, schema, table, e)).ToList() });
                        return;
                    }
                    if (connection.ReadOnly) { _fileCode.ViewerData(req, false, null, $"{connection.Name} is read only."); return; }
                    if (connection.IsProd && !B("prod")) { _fileCode.ViewerData(req, false, null, "This is Prod: confirm first."); return; }
                    var copy = connection.Copy();
                    var password = Runs.Password(connection.Id);
                    var applied = await Task.Run(async () =>
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(15, config.TimeoutSeconds)));
                        return await SqlBrowse.ApplyAsync(copy, password, t.Repo, schema, table, edits, cts.Token);
                    });
                    Log.Write(applied.Ok ? $"sql edit: {table}: {edits.Count} changes, {applied.Rows} rows" : $"sql edit: {table}: refused at {applied.At}");
                    _fileCode.ViewerData(req, applied.Ok, new { rows = applied.Rows, at = applied.At }, applied.Error);
                    return;
                }
                case "tables":
                {
                    // The table list's menu: duplicate, rename, truncate or drop the tables picked (after the page's own confirm).
                    var action = S("action");
                    var tables = TablesOf(args);
                    if (tables.Count == 0) { _fileCode.ViewerData(req, false, null, "No tables picked."); return; }
                    if (connection.ReadOnly) { _fileCode.ViewerData(req, false, null, $"{connection.Name} is read only."); return; }
                    if (connection.IsProd && !B("prod")) { _fileCode.ViewerData(req, false, null, "This is Prod: confirm first."); return; }
                    var copy = connection.Copy();
                    var password = Runs.Password(connection.Id);
                    var done = await Task.Run(async () =>
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(120, config.TimeoutSeconds)));
                        return await SqlTables.ApplyAsync(copy, password, t.Repo, action, tables, cts.Token);
                    });
                    Log.Write($"sql tables: {action} {string.Join(", ", tables.Select(x => x.Name))}: {done.Done} done, {done.Failed.Count} failed");
                    _fileCode.ViewerData(req, true, new { done = done.Done, failed = done.Failed.Select(f => new { table = f.Table, error = f.Error }).ToList() });
                    return;
                }
                case "export":
                {
                    var tables = TablesOf(args);
                    var format = S("format") is SqlTables.Json or SqlTables.Sql ? S("format") : SqlTables.Csv;
                    if (tables.Count == 0) { _fileCode.ViewerData(req, false, null, "No tables picked."); return; }
                    // One table: where to save it. Several: a folder, a file each (a name taken there gets a number).
                    var ext = "." + format;
                    Windows.Storage.StorageFolder? folder = null;
                    Windows.Storage.StorageFile? one = null;
                    if (tables.Count == 1)
                    {
                        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = tables[0].Name };
                        picker.FileTypeChoices.Add(format.ToUpperInvariant(), [ext]);
                        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                        if ((one = await picker.PickSaveFileAsync()) is null) { _fileCode.ViewerData(req, true, new { files = 0, rows = 0L }); return; }
                    }
                    else
                    {
                        var picker = new Windows.Storage.Pickers.FolderPicker();
                        picker.FileTypeFilter.Add("*");
                        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                        if ((folder = await picker.PickSingleFolderAsync()) is null) { _fileCode.ViewerData(req, true, new { files = 0, rows = 0L }); return; }
                    }
                    var copy = connection.Copy();
                    var password = Runs.Password(connection.Id);
                    var (files, rows, error, saved) = (0, 0L, (string?)null, one?.Name ?? folder?.Name ?? "");
                    var started = DateTime.UtcNow;
                    foreach (var table in tables)
                    {
                        var target = one ?? await folder!.CreateFileAsync(table.Name + ext, Windows.Storage.CreationCollisionOption.GenerateUniqueName);
                        var path = target.Path;
                        var (n, why) = await Task.Run(async () =>
                        {
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(600, config.TimeoutSeconds)));
                            await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                            return await SqlTables.ExportAsync(copy, password, t.Repo, table, format, stream, cts.Token);
                        });
                        if (why is not null) { error = $"{table.Name}: {why}"; break; }
                        (files, rows) = (files + 1, rows + n);
                    }
                    Log.Write($"timing: sql export {files} tables, {rows} rows as {format}: {(DateTime.UtcNow - started).TotalMilliseconds:0} ms");
                    if (error is not null) _fileCode.ViewerData(req, false, null, error);
                    else _fileCode.ViewerData(req, true, new { files, rows, name = saved });
                    return;
                }
                default:
                    _fileCode.ViewerData(req, false, null, "Unknown request.");
                    return;
            }
        }
        catch (Exception ex)
        {
            Log.Error("viewer sql " + op, ex);
            _fileCode.ViewerData(req, false, null, First(ex.Message));
        }
    }

    /// <summary>The tables a menu action is for: [{schema, name, view, to}] (to: a duplicate's or a rename's new name).</summary>
    private static List<SqlTableRef> TablesOf(JsonElement args)
    {
        var list = new List<SqlTableRef>();
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("tables", out var all) || all.ValueKind != JsonValueKind.Array) return list;
        static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        foreach (var e in all.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || Str(e, "name") is not { Length: > 0 } name) continue;
            list.Add(new SqlTableRef(Str(e, "schema") ?? "", name, e.TryGetProperty("view", out var v) && v.ValueKind == JsonValueKind.True, Str(e, "to")));
        }
        return list;
    }

    /// <summary>The page's edits: [{kind, key: {column: value}, values: {column: value}}], a null value as JSON null.</summary>
    private static List<SqlEdit> EditsOf(JsonElement args)
    {
        var list = new List<SqlEdit>();
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("edits", out var all) || all.ValueKind != JsonValueKind.Array) return list;
        static Dictionary<string, string?> Map(JsonElement e, string name)
        {
            var d = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (!e.TryGetProperty(name, out var o) || o.ValueKind != JsonValueKind.Object) return d;
            foreach (var p in o.EnumerateObject())
                d[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    JsonValueKind.String => p.Value.GetString(),
                    _ => p.Value.GetRawText(),
                };
            return d;
        }
        foreach (var e in all.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var kind = e.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            if (kind is not (SqlEdit.Update or SqlEdit.Insert or SqlEdit.Delete)) continue;
            list.Add(new SqlEdit(kind, Map(e, "key"), Map(e, "values")));
        }
        return list;
    }
}
