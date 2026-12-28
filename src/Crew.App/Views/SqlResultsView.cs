using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Sql;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>A .sql run for its results tab: the statements, the database and how (from the file's run configuration).</summary>
internal sealed class SqlJob
{
    /// <summary>The run configuration's id: its results tab (a run again replaces what that tab shows).</summary>
    public required string Id { get; init; }
    public required string Repo { get; init; }
    /// <summary>The file, from the repo's top.</summary>
    public required string File { get; init; }
    public required string ConfigName { get; init; }
    public required SqlConnectionInfo Connection { get; init; }
    /// <summary>From the credential locker, for this run only: never shown or logged.</summary>
    public required string? Password { get; init; }
    public required IReadOnlyList<SqlStatement> Statements { get; init; }
    public required SqlRunOptions Options { get; init; }
    /// <summary>Some statement can change the database (Prod asks first).</summary>
    public required bool Writes { get; init; }
    /// <summary>What runs: "the selection", "the statement at the cursor", the file's name.</summary>
    public required string What { get; init; }
    /// <summary>Shows a line of the file in the editor (an error's).</summary>
    public Action<int>? Jump { get; init; }
    /// <summary>The database's tables (kept a few minutes): which results can be edited where they're shown.</summary>
    public Func<Task<SqlSchemaInfo?>>? Schema { get; init; }

    public string Title => $"SQL · {RepoFileOps.NameOf(File)} · {Connection.Name}";

    /// <summary>A new connection to its database (not open yet).</summary>
    public System.Data.Common.DbConnection Connect() => SqlEngines.Create(Connection, Password, Repo, Options.ReadOnly);
}

/// <summary>
/// A .sql run's results, in a tab of the bottom panel (one per run configuration; a run again replaces what it shows):
/// a skeleton and Stop while it runs, then a tab per result set ("Result 1 · 248 rows") and Messages (each statement,
/// rows affected, time, errors with their line: a click shows it in the editor). A result's grid shows only the rows on
/// screen (column types under the names, NULL dimmed, long values cut with the whole on a long hover, right-click to
/// copy), a filter over it (<see cref="SqlFilterBar"/>), Export as CSV or JSON (the rows shown), and Load more when the row limit cut it.
/// </summary>
internal sealed partial class SqlResultsView
{
    /// <summary>A database's icon (the results tab, connections).</summary>
    public const string Glyph = "\uEE94";

    /// <summary>An environment's colour (Prod red, Staging amber, Dev green), from the theme.</summary>
    public static string EnvColor(string environment) => environment.ToLowerInvariant() switch
    {
        "prod" => Theme.Current.CriticalText,
        "staging" => Theme.Current.WarningText,
        "dev" => Theme.Current.SuccessText,
        _ => Theme.Current.Text3,
    };

    private readonly Grid _root = new() { Padding = new Thickness(12, 8, 12, 4), RowSpacing = 6 };
    private readonly TextBlock _title = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _pills = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _stop = CrewButton("\uE71A", "Stop");
    private readonly Button _rerun = CrewButton("\uE72C", "Rerun");
    private readonly Button _export = CrewButton("\uEDE1", "Export");
    private readonly Border _tabsHost = new();
    /// <summary>The header: where a run that can change a Prod database asks first, in place.</summary>
    private readonly Border _head = new();
    private readonly Grid _body = new();
    private readonly List<FrameworkElement> _pages = [];
    private readonly List<ResultGrid> _grids = [];
    /// <summary>The last run's filters by result: a run again keeps them where the columns are the same.</summary>
    private List<(string Columns, SqlRowFilter Filter)> _filters = [];
    private Segments? _segments;
    private SqlJob? _job;
    private CancellationTokenSource? _cts;
    /// <summary>A Load more on its way: Stop, a new run and closing the tab stop it.</summary>
    private CancellationTokenSource? _loading;
    private bool _asking;

    public FrameworkElement Root => _root;

    /// <summary>A line of the run's file asked for (an error's): the Git tab shows it.</summary>
    public Action<SqlJob, int>? JumpTo { get; set; }

    /// <summary>
    /// Whether a run asks first: a script that can change a Prod database, unless it's rolled back at the end or read
    /// only where the engine has a read-only session (SQL Server's Read only still asks: <see cref="SqlGuard.AsksOnProd"/>).
    /// </summary>
    private static bool MustAsk(SqlJob job) => SqlGuard.AsksOnProd(job.Connection, job.Options, job.Writes);

    /// <summary>Under the Database panel's query box, which has the database's name and Run itself.</summary>
    private readonly bool _inPanel;
    private readonly Button _copy = CrewButton("\uE8C8", "Copy");
    /// <summary>In the panel, which is low, the filter's row shows only when it's asked for (or filters).</summary>
    private readonly Button _filter = ToolButton("\uE721", "Filter rows");
    private bool _filterShown;

    public SqlResultsView(bool inPanel = false)
    {
        _inPanel = inPanel;
        var p = Theme.Current;
        _title.Foreground = Theme.B(p.Text1);
        _status.Foreground = Theme.B(p.Text2);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _stop.Click += (_, _) =>
        {
            _cts?.Cancel();
            _loading?.Cancel();
        };
        _rerun.Click += (_, _) =>
        {
            if (_job is { } job && _cts is null) Start(job);
        };
        _export.Flyout = new MenuFlyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
            Items =
            {
                MenuItem("CSV", "\uE80A", () => _ = ExportAsync("csv")),
                MenuItem("JSON", "\uE943", () => _ = ExportAsync("json")),
            },
        };

        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _stop, _filter, _copy, _export, _rerun } };
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(_status, 2);
        Grid.SetColumn(buttons, 3);
        head.Children.Add(_pills);
        head.Children.Add(_title);
        head.Children.Add(_status);
        head.Children.Add(buttons);
        _head.Child = head;
        _copy.Click += (_, _) => CopyShown();
        _filter.Click += (_, _) =>
        {
            _filterShown = !_filterShown;
            foreach (var grid in _grids) grid.ShowBar(focus: _filterShown);
        };
        _copy.Visibility = _filter.Visibility = Visibility.Collapsed;
        if (_inPanel)
        {
            (_root.Padding, _title.Visibility, _pills.Visibility) = (new Thickness(12, 0, 12, 8), Visibility.Collapsed, Visibility.Collapsed);
            foreach (var b in new[] { _stop, _copy, _export }) b.Padding = new Thickness(12, 4, 12, 4);
            Grid.SetColumn(_tabsHost, 0); // the tabs beside the status: one line, not two
            head.Children.Add(_tabsHost);
        }
        else
        {
            Grid.SetRow(_tabsHost, 1);
            _root.Children.Add(_tabsHost);
        }
        Grid.SetRow(_body, 2);
        _body.Background = Theme.B(p.Card);
        _body.CornerRadius = new CornerRadius(8);
        _root.Children.Add(_head);
        _root.Children.Add(_body);
    }

    /// <summary>The tab closed: a run (or Load more) on its way stops.</summary>
    public void Close()
    {
        _cts?.Cancel();
        _loading?.Cancel();
    }

    /// <summary>A Load more starts: Stop shows, and stops it (as a new run or closing the tab does).</summary>
    private CancellationTokenSource BeginLoad()
    {
        _loading?.Cancel();
        var cts = _loading = new CancellationTokenSource();
        _stop.Visibility = Visibility.Visible;
        return cts;
    }

    private void EndLoad(CancellationTokenSource cts)
    {
        if (_loading == cts)
        {
            _loading = null;
            if (_cts is null) _stop.Visibility = Visibility.Collapsed;
        }
        cts.Dispose();
    }

    /// <summary>
    /// Runs <paramref name="job"/> here (a run on its way stops first), then shows what came back. A script that can
    /// change a Prod database asks first, in the header ("Run" or Cancel): nothing runs, or stops, until Run.
    /// </summary>
    public async void Start(SqlJob job)
    {
        if (MustAsk(job))
        {
            if (_asking) return; // asking already: that question's answer goes
            _asking = true;
            bool yes;
            try
            {
                var what = job.Statements.Count == 1 ? "this statement" : $"these {job.Statements.Count} statements";
                yes = await InlineConfirm.InPlaceAsync(_head, $"{job.Connection.Name} is Prod: {what} can change it", "Run", "\uE768");
            }
            finally { _asking = false; }
            if (!yes)
            {
                if (_job is null) NotRun(job);
                return;
            }
        }
        Run(job);
    }

    /// <summary>A first run that was asked about and cancelled: a toast says so; the header keeps its title and Rerun (it asks again).</summary>
    private void NotRun(SqlJob job)
    {
        _job = job;
        ShowHead(job);
        _status.Text = "";
        _stop.Visibility = _copy.Visibility = _filter.Visibility = _export.Visibility = Visibility.Collapsed;
        _rerun.Visibility = _inPanel ? Visibility.Collapsed : Visibility.Visible;
        Toast(_root, "Not run");
    }

    private async void Run(SqlJob job)
    {
        _cts?.Cancel();
        _loading?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _job = job;
        ShowHead(job);
        ShowRunning(job);
        var watch = Stopwatch.StartNew();
        SqlRunResult result;
        try
        {
            result = await Task.Run(() => SqlRunner.RunAsync(() => job.Connect(), job.Connection.Engine, job.Statements, job.Options, cts.Token));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // The connection's settings themselves (a bad option): said like a failed connect.
            result = new SqlRunResult { Total = job.Statements.Count };
            result.Error = new SqlFailure(ex.Message, 0, -1);
            result.Messages.Add(new SqlMessage(SqlMessageKind.Error, ex.Message, 0));
        }
        if (cts != _cts) return; // another run took the tab meanwhile
        _cts = null;
        cts.Dispose();
        var ran = watch.ElapsedMilliseconds;
        watch.Restart();
        Show(job, result);
        Log.Write($"timing: sql {RepoFileOps.NameOf(job.File)} on {job.Connection.Name} ({SqlConnectionInfo.EngineName(job.Connection.Engine)}): " +
            $"{result.Ran}/{result.Total} statements, {result.Results.Sum(r => r.Rows.Count)} rows in {ran} ms, drawn in {watch.ElapsedMilliseconds} ms" +
            (result.Error is not null ? " (error)" : result.Cancelled ? " (stopped)" : ""));
        if (result.Error is { } e && !_inPanel) Toast(_root, e.Line > 0 ? $"{RepoFileOps.NameOf(job.File)}, line {e.Line}: {e.Message}" : e.Message, error: true);
    }

    private void ShowHead(SqlJob job)
    {
        var p = Theme.Current;
        _title.Text = $"{RepoFileOps.NameOf(job.File)} · {job.Connection.Name}";
        _pills.Children.Clear();
        var env = job.Connection.Environment;
        if (env.Length > 0)
        {
            var (bg, fg) = env.ToLowerInvariant() switch
            {
                "prod" => (p.Critical, p.CriticalText),
                "staging" => (p.Warning, p.WarningText),
                "dev" => (p.Success, p.SuccessText),
                _ => (p.Text3, p.Text2),
            };
            _pills.Children.Add(SettingsKit.Pill(env, bg, fg));
        }
        if (job.Options.ReadOnly) _pills.Children.Add(SettingsKit.Pill("Read only", p.Info, p.InfoText));
        else if (job.Options.Rollback) _pills.Children.Add(SettingsKit.Pill("Roll back", p.Info, p.InfoText));
        _pills.Visibility = _pills.Children.Count > 0 && !_inPanel ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowRunning(SqlJob job)
    {
        var p = Theme.Current;
        _status.Foreground = Theme.B(p.Text2);
        _status.Text = $"Running {job.What} · {Count(job.Statements.Count, "statement")}";
        _stop.Visibility = Visibility.Visible;
        _rerun.Visibility = _copy.Visibility = _filter.Visibility = _export.Visibility = Visibility.Collapsed;
        _tabsHost.Child = null;
        _tabsHost.Visibility = Visibility.Collapsed;
        if (_grids.Count > 0) _filters = _grids.Select(g => (Named(g.Set), g.Filter)).ToList();
        _pages.Clear();
        _grids.Clear();
        _body.Children.Clear();
        var skeleton = new StackPanel { Spacing = 10, Padding = new Thickness(14) };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var w in new[] { 90, 140, 110, 160 }) header.Children.Add(Bone(w, 14));
        skeleton.Children.Add(header);
        skeleton.Children.Add(SkeletonLines(7, 12, 0.7));
        _body.Children.Add(skeleton);
    }

    private static string Named(SqlResultSet set) => string.Join("\n", set.Columns.Select(c => c.Name));

    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    private static string Rows(SqlResultSet r) => r.More ? $"{r.Rows.Count}+ rows" : Count(r.Rows.Count, "row");

    private static string Ms(TimeSpan t) => t.TotalSeconds >= 10 ? $"{t.TotalSeconds:0} s" : t.TotalMilliseconds >= 1000 ? $"{t.TotalSeconds:0.0} s" : $"{t.TotalMilliseconds:0} ms";

    /// <summary>What came back: a tab per result set, then Messages (picked when it failed or nothing came back).</summary>
    private void Show(SqlJob job, SqlRunResult result)
    {
        var p = Theme.Current;
        _stop.Visibility = Visibility.Collapsed;
        _rerun.Visibility = _inPanel ? Visibility.Collapsed : Visibility.Visible;
        _body.Children.Clear();
        _pages.Clear();
        _grids.Clear();

        var tabs = new List<(string Glyph, string Label)>();
        for (var i = 0; i < result.Results.Count; i++)
        {
            var grid = new ResultGrid(this, job, result.Results[i], i, i < _filters.Count && _filters[i].Columns == Named(result.Results[i]) ? _filters[i].Filter : null);
            _grids.Add(grid);
            _pages.Add(grid.Root);
            tabs.Add(("\uE80A", $"Result {i + 1} · {Rows(result.Results[i])}"));
        }
        _pages.Add(Messages(job, result));
        tabs.Add(("\uE8BD", result.Error is not null ? "Messages · error" : "Messages"));
        foreach (var page in _pages) _body.Children.Add(page);
        _segments = new Segments(tabs, new Thickness(0));
        _segments.Picked += ShowPage;
        _tabsHost.Child = _segments.Root;
        _tabsHost.Visibility = Visibility.Visible;
        var first = result.Error is not null || result.Cancelled || result.Results.Count == 0 ? _pages.Count - 1 : 0;
        _segments.Select(first);
        ShowPage(first);

        var parts = new List<string> { job.What, $"{result.Ran} of {Count(result.Total, "statement")}", Ms(result.Elapsed) };
        if (result.RolledBack) parts.Add("rolled back");
        else if (result.NotRolledBack is not null) parts.Add("not rolled back");
        else if (result.Unconfirmed is { } unconfirmed) parts.Add(unconfirmed);
        _status.Text = result.Cancelled ? "Stopped · " + string.Join(" · ", parts)
            : result.Error is { } e ? (e.Line > 0 ? $"Failed at line {e.Line} · " : "Failed · ") + string.Join(" · ", parts)
            : string.Join(" · ", parts);
        _status.Foreground = Theme.B(result.Error is not null || result.NotRolledBack is not null ? p.CriticalText
            : result.Cancelled || result.Unconfirmed is not null ? p.WarningText : p.Text2);
    }

    private void ShowPage(int index)
    {
        for (var i = 0; i < _pages.Count; i++) _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        _export.Visibility = index < _grids.Count ? Visibility.Visible : Visibility.Collapsed;
        _copy.Visibility = _filter.Visibility = _inPanel ? _export.Visibility : Visibility.Collapsed;
    }

    /// <summary>A result set's rows changed (Load more): its tab's count.</summary>
    private void Recount(int index, SqlResultSet set) => _segments?.SetLabel(index, $"Result {index + 1} · {Rows(set)}");

    /// <summary>The run's messages: each statement (rows, time), the server's notices, what was skipped, the error.</summary>
    private FrameworkElement Messages(SqlJob job, SqlRunResult result)
    {
        var p = Theme.Current;
        var list = result.Messages.ToList();
        if (result.RolledBack && job.Writes && result.Error is null && !result.Cancelled)
            list.Add(new SqlMessage(SqlMessageKind.Notice, "Rolled back at the end: nothing was kept", 0));
        if (list.Count == 0) list.Add(new SqlMessage(SqlMessageKind.Notice, "Nothing to say", 0));
        var repeater = new ItemsRepeater
        {
            Layout = new StackLayout { Spacing = 2 },
            ItemsSource = list,
            ItemTemplate = new RowFactory(o =>
            {
                var m = (SqlMessage)o;
                var (glyph, color) = m.Kind switch
                {
                    SqlMessageKind.Error => ("\uEA39", p.CriticalText),
                    SqlMessageKind.Skipped => ("\uE7BA", p.WarningText),
                    SqlMessageKind.Notice => ("\uE946", p.InfoText),
                    _ => ("\uE73E", p.SuccessText),
                };
                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 5, 12, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13, Foreground = Theme.B(color), VerticalAlignment = VerticalAlignment.Center });
                var text = new TextBlock
                {
                    Text = m.Text,
                    FontFamily = SettingsKit.Mono,
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Foreground = Theme.B(m.Kind == SqlMessageKind.Error ? p.CriticalText : p.Text1),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                if (m.Line > 0)
                {
                    var line = CrewButton("\uE8A4", $"Line {m.Line}", text: true);
                    line.Padding = new Thickness(8, 2, 8, 3);
                    line.Click += (_, _) => JumpTo?.Invoke(job, m.Line);
                    Hint(line, "Show in the editor");
                    Grid.SetColumn(line, 2);
                    row.Children.Add(line);
                }
                if (m.Ms > 0)
                {
                    var ms = new TextBlock { Text = Ms(TimeSpan.FromMilliseconds(m.Ms)), FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(ms, 3);
                    row.Children.Add(ms);
                }
                return row;
            }),
        };
        return new ScrollViewer { Content = repeater, Padding = new Thickness(0, 6, 0, 6), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>Export: the result set on screen as CSV or JSON (the rows it shows: those its filter leaves; Load more first for more).</summary>
    private async Task ExportAsync(string ext)
    {
        if (_job is not { } job || _segments is not { } tabs || tabs.Selected >= _grids.Count) return;
        var set = _grids[tabs.Selected].Shown();
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = $"{Path.GetFileNameWithoutExtension(job.File)}-result{tabs.Selected + 1}" };
            picker.FileTypeChoices.Add(ext == "csv" ? "CSV" : "JSON", ["." + ext]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
            if (await picker.PickSaveFileAsync() is not { } file) return;
            var text = ext == "csv" ? SqlExport.Csv(set) : SqlExport.Json(set);
            await Windows.Storage.FileIO.WriteTextAsync(file, text);
            Toast(_root, $"Saved {file.Name} · {Count(set.Rows.Count, "row")}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Toast(_root, "Couldn't export: " + ex.Message, error: true);
        }
    }

    /// <summary>Copy: the result on screen with its column names (the rows its filter leaves), as a spreadsheet takes it.</summary>
    private void CopyShown()
    {
        if (_segments is not { } tabs || tabs.Selected >= _grids.Count) return;
        var set = _grids[tabs.Selected].Shown();
        Copy(string.Join("\n", set.Rows.Select(r => SqlExport.Tsv(r)).Prepend(string.Join("\t", set.Columns.Select(c => c.Name)))));
        Toast(_root, $"Copied {Count(set.Rows.Count, "row")}");
    }

    private static void Copy(string text)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }

    /// <summary>
    /// One result set's grid: the header (names, types under them) and the rows, only the ones on screen built
    /// (<see cref="CellRows"/> uses their elements again as they scroll); the header follows the rows sideways.
    /// </summary>
    private sealed class ResultGrid
    {
        private const double RowHeight = 26, CharWidth = 7.3, Pad = 10;
        private readonly SqlResultsView _view;
        private readonly SqlJob _job;
        private readonly int _index;
        private readonly double[] _widths;
        private readonly double _numberWidth;
        private readonly ItemsRepeater _rows = new() { Layout = new StackLayout() };
        private readonly Button _more = CrewButton("\uE70D", "Load more");
        private readonly TextBlock _note = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel _foot = new() { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(12, 6, 12, 6) };
        private readonly SolidColorBrush _stripe, _clear, _text, _dim, _edited;
        private readonly Button _save = CrewButton("\uE74E", "Save", primary: true);
        private readonly Button _discard = CrewButton("\uE7A7", "Discard");
        private readonly TextBlock _changes = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel _editBar = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };

        // Editing in place: the table the rows come from (null: why not, in _whyNotEdit), the changed cells, the deleted rows.
        private SqlResultSource? _source;
        private string? _whyNotEdit = "Reading the database's tables…";
        private readonly Dictionary<int, Dictionary<int, string?>> _changed = [];
        private readonly HashSet<int> _deleted = [];
        private bool _saving;

        // Filtering: the rows shown (their places in Set.Rows, in order), the header's parts, and the rows from before Search all rows.
        private readonly SqlFilterBar _bar;
        private readonly Button _searchAll = CrewButton("\uE721", "Search all rows");
        private readonly TextBlock _none = new() { FontSize = 13, Margin = new Thickness(14, 12, 14, 12) };
        private readonly TextBlock[] _names;
        private readonly Button[] _funnels;
        private List<int> _shown = [];
        private (List<string?[]> Rows, bool More)? _first;
        private int _filterChanges;

        public SqlRowFilter Filter => _bar.Filter;

        /// <summary>The result as shown: only the rows its filter leaves.</summary>
        public SqlResultSet Shown() => _shown.Count == Set.Rows.Count ? Set
            : new SqlResultSet { Statement = Set.Statement, Line = Set.Line, Columns = Set.Columns, Rows = _shown.Select(i => Set.Rows[i]).ToList(), More = Set.More };

        public SqlResultSet Set { get; }
        public Grid Root { get; } = new();

        public ResultGrid(SqlResultsView view, SqlJob job, SqlResultSet set, int index, SqlRowFilter? filter)
        {
            (_view, _job, Set, _index) = (view, job, set, index);
            var p = Theme.Current;
            (_stripe, _clear, _text, _dim, _edited) = (Theme.B(p.Card2, 0x80), Theme.B(p.Card, 0), Theme.B(p.Text1), Theme.B(p.Text3), Theme.B(p.AccentText));
            _numberWidth = Math.Max(40, (Math.Max(1, set.Rows.Count).ToString(System.Globalization.CultureInfo.InvariantCulture).Length + 1) * CharWidth + Pad);
            _widths = new double[set.Columns.Count];
            _names = new TextBlock[_widths.Length];
            _funnels = new Button[_widths.Length];
            _bar = new SqlFilterBar(set.Columns, () => (_first?.Rows ?? Set.Rows), filter);
            _bar.Changed += () => { _filterChanges++; Refilter(restore: true); ShowBar(); };
            var sample = set.Rows.Take(200).ToList();
            for (var c = 0; c < _widths.Length; c++)
            {
                var col = set.Columns[c];
                var longest = Math.Max(col.Name.Length + 5, col.Type.Length + 3); // room for the funnel
                foreach (var row in sample) longest = Math.Max(longest, Math.Min(60, row[c]?.Length ?? 4));
                _widths[c] = Math.Clamp(longest * CharWidth + 2 * Pad, 60, 440);
            }
            var total = _numberWidth + _widths.Sum();

            // The header: names and types, moved sideways with the rows.
            var header = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Width = total };
            header.Children.Add(new Border { Width = _numberWidth });
            for (var c = 0; c < _widths.Length; c++)
            {
                var (col, at) = (set.Columns[c], c);
                _names[c] = new TextBlock { Text = col.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = _text, TextTrimming = TextTrimming.CharacterEllipsis };
                var funnel = _funnels[c] = ToolButton("\uE71C", $"Filter {col.Name}", glyphSize: 11, size: 24);
                funnel.VerticalAlignment = VerticalAlignment.Center;
                funnel.Margin = new Thickness(0, 0, -5, 0);
                funnel.Click += (_, _) => _bar.Open(at, funnel);
                Grid.SetColumn(funnel, 1);
                var words = new StackPanel
                {
                    Children =
                    {
                        _names[c],
                        new TextBlock { Text = col.Type, FontSize = 11, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                };
                var head = new Grid { ColumnSpacing = 4, Children = { words, funnel } };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                header.Children.Add(new Border
                {
                    Width = _widths[c],
                    Padding = new Thickness(Pad, 5, Pad, 5),
                    BorderBrush = Theme.B(p.Border),
                    BorderThickness = new Thickness(0, 0, 1, 0),
                    Child = head,
                });
                if (col.Name.Length * CharWidth > _widths[c] - 2 * Pad - 24) Hint((FrameworkElement)header.Children[^1], col.Name + " · " + col.Type);
            }
            var shift = new TranslateTransform();
            header.RenderTransform = shift;
            var headerHost = new Grid { Background = Theme.B(p.Card2), Children = { header } };
            headerHost.SizeChanged += (_, e) => headerHost.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };

            _rows.Width = total;
            _rows.HorizontalAlignment = HorizontalAlignment.Left; // under its header, not centred when the columns are narrower than the panel
            _rows.ItemTemplate = new CellRows(this);
            var scroll = new ScrollViewer
            {
                Content = _rows,
                HorizontalScrollMode = ScrollMode.Enabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            scroll.ViewChanging += (_, e) => shift.X = -e.NextView.HorizontalOffset;
            scroll.ViewChanged += (_, _) => shift.X = -scroll.HorizontalOffset;

            _note.Foreground = Theme.B(p.Text2);
            _more.Click += async (_, _) => await LoadMoreAsync();
            Hint(_more, "Runs the query again for more rows");
            _whyNot = WhyNoMore();
            if (_whyNot is not null) Hint(_note, _whyNot);
            _foot.Children.Add(_note);
            _foot.Children.Add(_more);
            _foot.Children.Add(_searchAll);
            _searchAll.Click += async (_, _) => await LoadMoreAsync(all: true);
            Hint(_searchAll, "Runs the query again and keeps only the rows that match");
            _changes.Foreground = Theme.B(p.Text2);
            _editBar.Children.Add(_changes);
            _editBar.Children.Add(_discard);
            _editBar.Children.Add(_save);
            _foot.Children.Add(_editBar);
            _discard.Click += (_, _) => Discard();
            _save.Click += async (_, _) => await SaveAsync();
            _ = FindSourceAsync();

            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(headerHost, 1);
            Grid.SetRow(scroll, 2);
            Grid.SetRow(_foot, 3);
            Grid.SetRow(_none, 2);
            _none.Foreground = Theme.B(p.Text2);
            ShowBar();
            Root.Children.Add(_bar.Root);
            Root.Children.Add(headerHost);
            Root.Children.Add(scroll);
            Root.Children.Add(_foot);
            Root.Children.Add(_none);
            Refilter();
        }

        /// <summary>The filter's row: always over a .sql file's rows; in the Database panel once it's asked for, or filters.</summary>
        public void ShowBar(bool focus = false)
        {
            var on = Set.Rows.Count + (_first?.Rows.Count ?? 0) > 0 && (!_view._inPanel || _view._filterShown || Filter.On);
            _bar.Root.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (focus && on) _bar.Focus();
        }

        /// <summary>
        /// Shows the rows the filter leaves; ones with changes not saved yet always show. <paramref name="restore"/>: the
        /// filter changed after Search all rows, so the rows read before it come back (unless changes wait on the found ones).
        /// </summary>
        private void Refilter(bool restore = false)
        {
            if (restore && _first is { } first && _changed.Count + _deleted.Count == 0)
            {
                Set.Rows.Clear();
                Set.Rows.AddRange(first.Rows);
                (Set.More, _first) = (first.More, null);
            }
            var f = Filter;
            _shown = Enumerable.Range(0, Set.Rows.Count).Where(i => !f.On || _changed.ContainsKey(i) || _deleted.Contains(i) || f.Matches(Set.Rows[i])).ToList();
            _rows.ItemsSource = _shown;
            for (var c = 0; c < _names.Length; c++)
            {
                var on = f.Columns.ContainsKey(c);
                _names[c].Foreground = on ? _edited : _text;
                ((FontIcon)_funnels[c].Content).Foreground = on ? _edited : _dim;
            }
            var rows = Set.Rows.Count;
            _bar.ShowCount(_first is null && f.On ? $"{_shown.Count} of {Count(rows, "row")}" : Count(_shown.Count, "row"));
            _none.Text = rows == 0 && !f.On ? "No rows" : "No rows match";
            _none.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowFoot();
        }

        /// <summary>Why Load more isn't offered for this result (null: it is). Said on a long hover over "The first … rows".</summary>
        private readonly string? _whyNot;

        /// <summary>Load more: only for a plain read after plain reads (running it again, alone, gives the same rows).</summary>
        private bool CanLoadMore => Set.More && _whyNot is null;

        /// <summary>
        /// Load more runs the statement again, alone, on a new connection: only for a plain read (SELECT, WITH, SHOW …
        /// that changes nothing), and only when what ran before it in the run were plain reads too, or SQL Server session
        /// settings it sets again first (<see cref="SqlScript.Replay"/>): a USE, temp table, variable or a change it made
        /// isn't there when it runs alone.
        /// </summary>
        private string? WhyNoMore()
        {
            if (!Set.More) return null;
            var engine = _job.Connection.Engine;
            if (!SqlScript.PlainRead(_job.Statements[Set.Statement].Text, engine))
                return "No Load more: running it again could change data";
            if (_job.Statements.Take(Set.Statement).Any(s => !SqlScript.LeavesNothing(s.Text, engine)))
                return "No Load more: it needs the statements before it (USE, SET …)";
            return null;
        }

        private void ShowFoot()
        {
            _more.Visibility = CanLoadMore ? Visibility.Visible : Visibility.Collapsed;
            // Search all rows: when the filter has only seen the first ones.
            _searchAll.Visibility = CanLoadMore && Filter.On && _first is null ? Visibility.Visible : Visibility.Collapsed;
            _note.Text = _first is not null ? Set.More ? $"The first {Set.Rows.Count} that match" : "All rows searched"
                : !Set.More ? "" : Filter.On ? $"In the first {Set.Rows.Count} rows" : $"The first {Set.Rows.Count} rows";
            var n = _changed.Count + _deleted.Count(i => !_changed.ContainsKey(i));
            _editBar.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            _changes.Text = n == 1 ? "1 row changed" : $"{n} rows changed";
            _foot.Visibility = Set.More || n > 0 || _first is not null ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Whether these rows can be edited where they're shown: one table, its whole key shown, a writable connection.</summary>
        private async Task FindSourceAsync()
        {
            if (_job.Connection.ReadOnly) { _whyNotEdit = "This connection is read only."; return; }
            SqlSchemaInfo? schema = null;
            try { if (_job.Schema is { } read) schema = await read(); }
            catch (Exception e) when (e is InvalidOperationException or System.Data.Common.DbException or TimeoutException) { Log.Write("sql edit: " + e.Message); }
            (_source, _whyNotEdit) = SqlResultEdit.SourceOf(_job.Statements[Set.Statement].Text, _job.Connection.Engine, Set.Columns, schema);
        }

        /// <summary>Why a cell can't be edited (null: it can).</summary>
        private string? WhyNotCell(int column) =>
            _whyNotEdit ?? (_source is { } s && (column < 0 || s.Columns[column] is null) ? $"Only {s.Table}'s columns can be edited here" : null);

        /// <summary>Why a row can't be edited (null: it can): a LEFT JOIN's row with no row of the table (its key NULL).</summary>
        private string? WhyNotRow(int row) =>
            _source is { } s && s.Key.Any(k => k >= Set.Rows[row].Length || Set.Rows[row][k] is null) ? $"This row has no {s.Table} row to edit" : null;

        private string? ValueAt(int row, int column) =>
            _changed.TryGetValue(row, out var c) && c.TryGetValue(column, out var v) ? v : column < Set.Rows[row].Length ? Set.Rows[row][column] : null;

        /// <summary>A cell's value changes (back to the database's own: no longer changed); its row redraws.</summary>
        private void SetValue(int row, int column, string? value)
        {
            var own = column < Set.Rows[row].Length ? Set.Rows[row][column] : null;
            if (!_changed.TryGetValue(row, out var cells)) _changed[row] = cells = [];
            if (own == value) cells.Remove(column);
            else cells[column] = value;
            if (cells.Count == 0) _changed.Remove(row);
            Redraw(row);
        }

        private void ToggleDelete(int row)
        {
            if (WhyNotRow(row) is { } why) { Toast(Root, why, error: true); return; }
            if (!_deleted.Remove(row)) _deleted.Add(row);
            Redraw(row);
        }

        /// <summary>The row's element on screen, filled again (nothing when it's scrolled away: it fills when it shows).</summary>
        private void Redraw(int row)
        {
            if (_shown.BinarySearch(row) is >= 0 and var at && _rows.TryGetElement(at) is StackPanel element) Fill(element, row);
            ShowFoot();
        }

        private void Discard()
        {
            var rows = _changed.Keys.Concat(_deleted).Distinct().ToList();
            _changed.Clear();
            _deleted.Clear();
            foreach (var r in rows) Redraw(r);
            ShowFoot();
        }

        /// <summary>Edits a cell in a box over it: Enter keeps the value, Esc leaves it, Ctrl+0 (or the NULL button) sets NULL.</summary>
        private void Edit(StackPanel element, int row, int column)
        {
            if ((WhyNotCell(column) ?? WhyNotRow(row)) is { } why) { Toast(Root, why, error: true); return; }
            if (_deleted.Contains(row)) { Toast(Root, "That row is to be deleted: Keep it first", error: true); return; }
            var cell = (TextBlock)element.Children[column + 1];
            var p = Theme.Current;
            var value = ValueAt(row, column);
            var box = new TextBox
            {
                Text = value ?? "",
                PlaceholderText = value is null ? "NULL" : "",
                FontFamily = SettingsKit.Mono,
                FontSize = 12.5,
                MinHeight = RowHeight,
                Padding = new Thickness(Pad - 2, 3, Pad - 2, 3),
                Width = Math.Max(cell.Width, 160),
                AcceptsReturn = false,
            };
            var nul = ToolButton("\uE894", "Set NULL");
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Background = Theme.B(p.Card2), Children = { box, nul } };
            var popup = new Microsoft.UI.Xaml.Controls.Primitives.Popup { XamlRoot = Root.XamlRoot, Child = panel, IsLightDismissEnabled = true };
            var at = cell.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            (popup.HorizontalOffset, popup.VerticalOffset) = (at.X, at.Y);
            var done = false;
            void Close(bool keep, string? v)
            {
                if (done) return;
                done = true;
                popup.IsOpen = false;
                if (keep) SetValue(row, column, v);
            }
            // A box left empty on a NULL stays NULL; anything typed is the value.
            string? Typed() => value is null && box.Text.Length == 0 ? null : box.Text;
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Close(true, Typed()); }
                else if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Close(false, null); }
            };
            nul.Click += (_, _) => Close(true, null);
            popup.Closed += (_, _) => Close(true, Typed());
            popup.IsOpen = true;
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        }

        /// <summary>Saves the changes in one transaction by each row's key (asked first on a Prod database), then shows them as kept.</summary>
        private async Task SaveAsync()
        {
            if (_source is not { } s || _saving) return;
            var edits = new List<SqlEdit>();
            var order = _deleted.OrderBy(i => i).ToList();
            foreach (var i in order) edits.Add(SqlResultEdit.Delete(s, Set.Rows[i]));
            foreach (var (i, cells) in _changed.OrderBy(c => c.Key)) if (!_deleted.Contains(i)) edits.Add(SqlResultEdit.Update(s, Set.Rows[i], cells));
            if (edits.Count == 0) { Discard(); return; }
            var where = BrowseTable(s);
            if (_job.Connection.IsProd
                && !await InlineConfirm.AtAsync(_save, $"Save to {_job.Connection.Name}?", "Save", $"{_changes.Text} in {where}, a Prod database.", glyph: "\uE74E"))
                return;
            _saving = true;
            _save.IsEnabled = _discard.IsEnabled = false;
            var cts = _view.BeginLoad();
            try
            {
                var watch = Stopwatch.StartNew();
                var applied = await Task.Run(() => SqlBrowse.ApplyAsync(_job.Connection, _job.Password, _job.Repo, s.Schema, s.Table, edits, cts.Token));
                Log.Write($"timing: sql result edit {where}: {edits.Count} edits in {watch.ElapsedMilliseconds} ms" + (applied.Ok ? "" : $": {applied.Error}"));
                if (!applied.Ok) { Toast(Root, "Nothing saved: " + applied.Error, error: true); return; }
                // Kept: the rows show their new values, the deleted ones go (from the rows kept from before a search too).
                if (_first is { } before)
                {
                    string?[]? Same(int i) => before.Rows.FirstOrDefault(r => s.Key.All(k => k < r.Length && r[k] == Set.Rows[i][k]));
                    foreach (var i in order) if (Same(i) is { } gone) before.Rows.Remove(gone);
                    foreach (var (i, cells) in _changed)
                        if (!_deleted.Contains(i) && Same(i) is { } old && !ReferenceEquals(old, Set.Rows[i]))
                            foreach (var (c, v) in cells) if (c < old.Length) old[c] = v;
                }
                foreach (var (i, cells) in _changed)
                    foreach (var (c, v) in cells)
                        if (c < Set.Rows[i].Length) Set.Rows[i][c] = v;
                foreach (var i in order.AsEnumerable().Reverse()) Set.Rows.RemoveAt(i);
                _changed.Clear();
                _deleted.Clear();
                if (_first is null) _view.Recount(_index, Set);
                Refilter();
                Toast(Root, applied.Rows == 1 ? "Saved 1 row" : $"Saved {applied.Rows} rows");
            }
            catch (OperationCanceledException) { Toast(Root, "Save stopped: nothing saved"); }
            finally
            {
                _saving = false;
                _save.IsEnabled = _discard.IsEnabled = true;
                _view.EndLoad(cts);
            }
        }

        private string BrowseTable(SqlResultSource s) => s.Schema.Length > 0 ? $"{s.Schema}.{s.Table}" : s.Table;

        /// <summary>
        /// More rows: the statement run again with a higher limit. <paramref name="all"/> (Search all rows, and Load more after
        /// it): every row it gives is looked at, and only those the filter leaves are kept.
        /// </summary>
        private async Task LoadMoreAsync(bool all = false)
        {
            if (!CanLoadMore) return;
            all |= _first is not null;
            if (all && _changed.Count + _deleted.Count > 0) { Toast(Root, "Save or discard your changes first", error: true); return; }
            var (again0, filter, change) = (_first is not null, all ? Filter.Copy() : null, _filterChanges);
            _more.IsEnabled = _searchAll.IsEnabled = false;
            var cts = _view.BeginLoad();
            var statement = _job.Statements[Set.Statement];
            // The session settings made before it, set again first (SET DATEFORMAT …): the rows come out as they did.
            var replay = SqlScript.Replay(_job.Statements.Take(Set.Statement), _job.Connection.Engine);
            IReadOnlyList<SqlStatement> run = replay is null ? [statement] : [replay, statement];
            var target = run.Count - 1;
            // Which of that statement's result sets this is (a batch can give several).
            var nth = _view._grids.Where(g => g.Set.Statement == Set.Statement).ToList().IndexOf(this);
            var options = _job.Options with { RowLimit = all && !again0 ? _job.Options.RowLimit : Math.Min(1_000_000, Math.Max(Set.Rows.Count * 4, Set.Rows.Count + _job.Options.RowLimit)), Keep = filter is null ? null : filter.Matches };
            try
            {
                var watch = Stopwatch.StartNew();
                var result = await Task.Run(() => SqlRunner.RunAsync(() => _job.Connect(), _job.Connection.Engine, run, options, cts.Token));
                Log.Write($"timing: sql load more {RepoFileOps.NameOf(_job.File)}: {result.Results.Sum(r => r.Rows.Count)} rows in {watch.ElapsedMilliseconds} ms" + (result.Cancelled ? " (stopped)" : ""));
                if (result.Cancelled) { Toast(Root, "Load more stopped"); return; }
                if (result.Error is { } e) { Toast(Root, "Couldn't load more: " + e.Message, error: true); return; }
                if (result.Results.Where(r => r.Statement == target).ElementAtOrDefault(nth) is not { } again) return;
                if (all && change != _filterChanges) return; // filtered by something else meanwhile
                if (all) _first ??= (Set.Rows.ToList(), Set.More);
                Set.Rows.Clear();
                Set.Rows.AddRange(again.Rows);
                Set.More = again.More;
                if (!all) _view.Recount(_index, Set);
                Refilter();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                Toast(Root, "Couldn't load more: " + ex.Message, error: true);
            }
            finally
            {
                _more.IsEnabled = _searchAll.IsEnabled = true;
                _view.EndLoad(cts);
            }
        }

        /// <summary>A row's element: its number, then a cell per column (filled by <see cref="Fill"/>, used again).</summary>
        public StackPanel NewRow()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = RowHeight };
            row.Children.Add(Cell(_numberWidth, TextAlignment.Right, _dim));
            for (var c = 0; c < _widths.Length; c++) row.Children.Add(Cell(_widths[c], Set.Columns[c].Kind is SqlValueKind.Number ? TextAlignment.Right : TextAlignment.Left, _text));
            row.RightTapped += (_, e) =>
            {
                if (row.Tag is not int i || i >= Set.Rows.Count) return;
                e.Handled = true;
                var cell = e.OriginalSource is TextBlock tb ? row.Children.IndexOf(tb) - 1 : -1;
                Menu(row, i, cell).ShowAt(row, e.GetPosition(row));
            };
            row.DoubleTapped += (_, e) =>
            {
                if (row.Tag is not int i || i >= Set.Rows.Count || e.OriginalSource is not TextBlock tb) return;
                var cell = row.Children.IndexOf(tb) - 1;
                if (cell < 0) return;
                e.Handled = true;
                Edit(row, i, cell);
            };
            return row;
        }

        private TextBlock Cell(double width, TextAlignment align, Brush fg) => new()
        {
            Width = width,
            Padding = new Thickness(Pad, 0, Pad, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = align,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            MaxLines = 1,
            FontFamily = SettingsKit.Mono,
            FontSize = 12.5,
            Foreground = fg,
        };

        public void Fill(StackPanel row, int i)
        {
            row.Tag = i;
            row.Background = _shown.BinarySearch(i) % 2 == 1 ? _stripe : _clear;
            ((TextBlock)row.Children[0]).Text = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var values = Set.Rows[i];
            var deleted = _deleted.Contains(i);
            _changed.TryGetValue(i, out var changed);
            row.Opacity = deleted ? 0.5 : 1;
            for (var c = 0; c < _widths.Length; c++)
            {
                var cell = (TextBlock)row.Children[c + 1];
                var edited = changed is not null && changed.ContainsKey(c);
                var v = edited ? changed![c] : c < values.Length ? values[c] : null;
                cell.TextDecorations = deleted ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None;
                cell.FontWeight = edited ? FontWeights.SemiBold : FontWeights.Normal;
                if (v is null)
                {
                    cell.Text = "NULL";
                    cell.Foreground = edited ? _edited : _dim;
                    cell.FontStyle = Windows.UI.Text.FontStyle.Italic;
                    Hint(cell, "");
                    continue;
                }
                cell.Foreground = edited ? _edited : _text;
                cell.FontStyle = Windows.UI.Text.FontStyle.Normal;
                var shown = v.Length > 400 ? v[..400] : v;
                if (shown.AsSpan().IndexOfAny('\r', '\n', '\t') >= 0) shown = shown.Replace("\r\n", " ⏎ ").Replace('\n', '⏎').Replace('\r', ' ').Replace('\t', ' ');
                cell.Text = shown;
                // The whole value on a long hover, only when the cell cuts it.
                var cut = v.Length * CharWidth > _widths[c] - 2 * Pad || shown.Length != v.Length || shown.Contains('⏎');
                Hint(cell, cut ? (v.Length > 3000 ? v[..3000] + "…" : v) : "");
            }
        }

        private MenuFlyout Menu(StackPanel row, int i, int cell)
        {
            var menu = new MenuFlyout();
            void Item(string text, string glyph, Action run) => menu.Items.Add(MenuItem(text, glyph, run));
            var values = Set.Rows[i];
            if (_whyNotEdit is null)
            {
                var deleted = _deleted.Contains(i);
                if (cell >= 0 && WhyNotCell(cell) is null && WhyNotRow(i) is null && !deleted)
                {
                    Item("Edit value", "\uE70F", () => Edit(row, i, cell));
                    if (ValueAt(i, cell) is not null) Item("Set NULL", "\uE894", () => SetValue(i, cell, null));
                    if (_changed.TryGetValue(i, out var c) && c.ContainsKey(cell)) Item("Undo change", "\uE7A7", () => SetValue(i, cell, values[cell]));
                }
                if (WhyNotRow(i) is null)
                    menu.Items.Add(deleted ? MenuItem("Keep row", "\uE7A7", () => ToggleDelete(i)) : Danger(MenuItem($"Delete {_source!.Table} row", "\uE74D", () => ToggleDelete(i))));
                menu.Items.Add(new MenuFlyoutSeparator());
            }
            if (cell >= 0 && cell < values.Length) Item("Copy value", "\uE8C8", () => Copy(values[cell] ?? ""));
            Item("Copy row", "\uE8C8", () => Copy(SqlExport.Tsv(values)));
            Item("Copy row as JSON", "\uE943", () => Copy(SqlExport.Json(Set.Columns, [values])));
            menu.Items.Add(new MenuFlyoutSeparator());
            Item("Copy column names", "\uE8C8", () => Copy(string.Join("\t", Set.Columns.Select(x => x.Name))));
            return menu;
        }
    }

    /// <summary>The grid's rows: an element per row on screen, used again for the next row as they scroll.</summary>
    private sealed partial class CellRows(ResultGrid grid) : IElementFactory
    {
        private readonly Stack<StackPanel> _free = new();

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var row = _free.Count > 0 ? _free.Pop() : grid.NewRow();
            grid.Fill(row, (int)args.Data);
            return row;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is not StackPanel row) return;
            if (args.Parent is Panel panel) panel.Children.Remove(row);
            _free.Push(row);
        }
    }
}
