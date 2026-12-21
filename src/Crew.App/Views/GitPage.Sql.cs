using System.Text.Json;
using Crew.App.Services;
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
    private static object SqlWire(SqlSchemaInfo s, SqlEngine engine) => new
    {
        engine = engine.ToString(),
        tables = s.Tables.Select(x => new
        {
            name = x.Name, schema = x.Schema, columns = x.Columns, view = x.View,
            detail = x.Detail?.Select(c => new { name = c.Name, type = c.Type, nullable = c.Nullable, key = c.Key }),
        }),
        keys = s.Keys.Select(k => new { table = k.Table, column = k.Column, refTable = k.RefTable, refColumn = k.RefColumn }),
    };

    private void ViewerSqlIn()
    {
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
            if (_tabsHere.Tabs.FirstOrDefault(x => x.IsFile && x.Path == rel) is not { Viewer: not null } t) return;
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
                        connected = true, name = connection.Name, config = config.Name, engine = connection.Engine.ToString(),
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
