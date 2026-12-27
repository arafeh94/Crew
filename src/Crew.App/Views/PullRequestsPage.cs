using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Git;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Pull Requests: one table of every project repo's pull requests (through gh), with the built-in and saved views in a
/// sidebar, filters above the table, each reviewer's state, the target branch and a quick merge. A row opens the PR's
/// diff in a side panel (right-click: in a tab); a title naming a Jira issue opens the issue's dialog. Each view's last
/// list is cached on disk: it shows at once, and gh's fresh one replaces it repo by repo as each answers.
/// </summary>
public sealed partial class PullRequestsPage
{
    // One gh per repo answers every view (PrBatch); at most 3 at once when there are many projects.
    private static readonly PullRequestBoard Board = new(new PullRequests(new LimitedRunner(new ProcessGitRunner("gh"), 3)));
    private static readonly PrListCache Cache = new(System.IO.Path.Combine(Paths.LocalState, "pr-cache.json"));

    /// <summary>Every open pull request the page's kept lists hold (no call to GitHub): a chat's side pane shows the person's.</summary>
    internal static IReadOnlyList<PrDetails> KeptOpen() => Cache.Open();

    /// <summary>Below this page width the Diff column goes and the labels shorten; below <see cref="SideWidth"/> the sidebar goes.</summary>
    private const double WideWidth = 1180, SideWidth = 960;

    private readonly AppHost _host = AppHost.Instance;
    // No space under the page: the views list scrolls to the bottom (its space is inside it), the table keeps its own.
    private readonly Grid _root = new() { Padding = new Thickness(24, 16, 24, 0), ColumnSpacing = 18 };
    private readonly ScrollViewer _sideScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled };
    private readonly StackPanel _side = new() { Spacing = 2, Padding = new Thickness(0, 0, 4, 28) };
    private readonly TextBlock _title = Text("Pull Requests", "TitleTextBlockStyle");
    private readonly TextBlock _subtitle = new() { FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
    private readonly WrapRow _filters = new() { Spacing = 8, LineSpacing = 8, Margin = new Thickness(0, 14, 0, 14) };
    private readonly TextBox _search = new()
    {
        PlaceholderText = "Search title, branch or #number",
        Width = 260,
    };
    private Grid? _searchField; // built once: the filter row is redrawn
    private readonly Grid _tableHead = new();
    private readonly Grid _body = new();
    private readonly ItemsRepeater _rows = new();
    private readonly ScrollViewer _rowsScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled };
    private readonly Button _refresh = IconButton("\uE72C", "Refresh");
    private readonly Button _clearFilters = CrewButton("\uE894", "Clear filters", text: true);
    /// <summary>The side panel with a diff (a PR's, two branches' or an issue's), over the table's right side.</summary>
    private DiffPanel _diffPanel = null!;
    private PrDetails? _panelPr;

    private readonly GridPicker _view = new(columns: 2) { Placeholder = "View" };
    private readonly SearchPicker _repo = new("\uE8B7", "Search repos") { Placeholder = "Repo" };
    private readonly GridPicker _state = new(columns: 2) { Placeholder = "State" };
    private readonly PeoplePicker _author = new(pickGroups: false) { Placeholder = "Author" };
    private readonly SearchPicker _label = new("\uE8EC", "Search labels") { Placeholder = "Label" };
    private readonly PeoplePicker _assignee = new(pickGroups: false) { Placeholder = "Assignee" };
    private readonly GridPicker _review = new(columns: 2) { Placeholder = "Review" };

    /// <summary>The current filter, and the view it is (null: changed from every view, so it can be saved).</summary>
    private PrFilter _filter;
    private string? _viewName;
    /// <summary>The Repo picker: one repo of the list (client-side), "" for all.</summary>
    private string _repoPick = "";

    private IReadOnlyList<PrDetails> _prs = [];
    private DateTimeOffset? _fetchedAt;
    private CancellationTokenSource? _load;
    /// <summary>The filter <see cref="_prs"/> answers: while a new view's list is on its way, they are still the last one's.</summary>
    private PrFilter? _prsOf;
    /// <summary>The read of every view on its way, if one is.</summary>
    private Reading? _reading;

    private sealed record Reading(string Scope, HashSet<PrFilter> Filters, CancellationTokenSource Cancel);

    private enum SortBy { Updated, Into, Reviewer }
    private SortBy _sort = SortBy.Updated;
    /// <summary>The sort's other direction (oldest first, neutral branches first, approved first).</summary>
    private bool _reversed;
    private bool _wide = true, _withSide = true;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(60) };
    /// <summary>Saves the picked view once the clicks pause (<see cref="Persist"/>).</summary>
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(600) };

    public UIElement Root => _root;

    private static readonly SavedWidth ViewsWidth = new("pr-views-width.txt");

    public PullRequestsPage()
    {
        var s = _host.Settings;
        _filter = s.PrFilter ?? AllOpen.Filter;
        _viewName = s.PrFilter is null ? AllOpen.Name
            : s.PrView is { } v && Views().Any(x => x.Name == v && x.Filter == _filter) ? v
            : MatchView(_filter)?.Name;

        // The views' column: drag its right edge to resize it (ResizeGrip.LeftColumn, as every list beside its content).
        var sideColumn = new ColumnDefinition { Width = ResizeGrip.ColumnWidth(ViewsWidth, 210, 160, 420) };
        _root.ColumnDefinitions.Add(sideColumn);
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _sideScroll.Content = _side;
        _root.Children.Add(_sideScroll);
        ResizeGrip.LeftColumn(_root, () => sideColumn, ViewsWidth, 160, 420, 480, "Resize the views");

        AutomationProperties.SetHeadingLevel(_title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.TextWrapping = TextWrapping.NoWrap;
        _subtitle.Foreground = Theme.B(Theme.Current.Text2);
        _refresh.Click += async (_, _) => await RefreshNowAsync();
        var head = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        head.Children.Add(new StackPanel { Children = { _title, _subtitle } });
        _refresh.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_refresh, 1);
        head.Children.Add(_refresh);

        SetUpFilters();

        _rows.ItemTemplate = new KeptRowFactory(o => KeptRow((RowFace)o));
        _rowsScroll.Content = _rows;
        var table = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = new GridLength(1, GridUnitType.Star) } } };
        table.Children.Add(_tableHead);
        Grid.SetRow(_body, 1);
        table.Children.Add(_body);
        var card = Card(table);
        card.Padding = new Thickness(0);

        var content = new Grid
        {
            Margin = new Thickness(0, 0, 0, 16),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        content.Children.Add(head);
        Grid.SetRow(_filters, 1);
        content.Children.Add(_filters);
        Grid.SetRow(card, 2);
        content.Children.Add(card);
        Grid.SetColumn(content, 1);
        // A right-click on the page (a row has its own menu, which ends with Refresh too): Refresh.
        content.ContextFlyout = RefreshMenu(_refresh, () =>
        {
            Log.Write("pull requests: refresh from the page's menu");
            return RefreshNowAsync();
        });
        _root.Children.Add(content);

        SetUpPanel();
        _root.SizeChanged += (_, e) => Fit(e.NewSize.Width);
        _clock.Tick += (_, _) => DrawSubtitle();
        _save.Tick += (_, _) => { _save.Stop(); SaveFilter(); };
        _root.Loaded += (_, _) => { _clock.Start(); MergeRuns.HiddenChanged -= Hidden; MergeRuns.HiddenChanged += Hidden; Hidden(); };
        _root.Unloaded += (_, _) => { _clock.Stop(); if (!_root.IsLoaded) MergeRuns.HiddenChanged -= Hidden; };
        void Hidden() { if (_hiddenDrawn.SetEquals(_host.Settings.PrHidden)) return; DrawSide(); DrawRows(); } // hidden or shown again, here or on the phone

        DrawSide();
        DrawFilters();
        DrawTableHead();
        _ = LoadAsync(quiet: false);
    }

    /// <summary>The tab is shown again: the last list stays, and it is fetched again quietly when it's over 2 minutes old.</summary>
    public void Reopened()
    {
        DrawSide(); // repos may have changed in Settings
        DrawSubtitle();
        if (_fetchedAt is not { } at || DateTimeOffset.Now - at > TimeSpan.FromMinutes(2)) _ = LoadAsync(quiet: true);
    }

    /// <summary>Fetches the list again without the skeleton (a PR was merged elsewhere, e.g. from its Diff tab).</summary>
    public void Refresh() => _ = LoadAsync(quiet: true, again: true);

    /// <summary>
    /// Refresh, the button's and the right-click menus': asks GitHub now. Pressed while a read is on its way, nothing:
    /// that answer is as new as another would be.
    /// </summary>
    private async Task RefreshNowAsync()
    {
        if (_reading is null) await LoadAsync(quiet: false, again: true);
    }

    private static readonly SavedView AllOpen = PullRequestBoard.BuiltInViews.First(v => v.Name == "All open");

    private IEnumerable<SavedView> Views() => PullRequestBoard.BuiltInViews.Concat(_host.Settings.PrSavedFilters);

    private SavedView? MatchView(PrFilter f) => Views().FirstOrDefault(v => v.Filter == f);

    /// <summary>The repos to list: the ticked ones, or every project's repo.</summary>
    private List<string> Scope()
    {
        var all = _host.Settings.GitRepos().Distinct(StringComparer.OrdinalIgnoreCase).ToList(); // a folder added twice is asked once
        var scope = _host.Settings.PrRepoScope;
        var ticked = all.Where(r => scope.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        return ticked.Count > 0 ? ticked : all;
    }

    private static string RepoName(string repo) => System.IO.Path.GetFileName(repo.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : repo;

    // ---- Loading ----

    /// <summary>
    /// Shows the view's cached list at once (else a skeleton), then reads every view of every repo: one GitHub call per
    /// repo, whatever the number of views (<see cref="PrBatch"/>), so their lists and counts all come from it. Nothing is
    /// asked while the list is fresh, or while a read that has this view in it is on its way.
    /// <paramref name="again"/>: ask now, however fresh (Refresh, a merge).
    /// </summary>
    private async Task LoadAsync(bool quiet, bool again = false)
    {
        _load?.Cancel();
        var cts = _load = new CancellationTokenSource();
        var scope = Scope();
        if (scope.Count == 0)
        {
            _reading?.Cancel.Cancel();
            _reading = null;
            _prs = [];
            _fetchedAt = null;
            DrawEmpty("No project repos yet. Add your project folders in Settings, Projects.", addRepo: true);
            DrawSubtitle();
            return;
        }
        var cached = Cache.Get(PrListCache.Key(scope, _filter));
        var fresh = !again && cached is not null && DateTimeOffset.Now - cached.FetchedAt < FreshFor;
        if (!fresh) foreach (var repo in scope) MergeDialog.AllowedComing(repo); // the rows' merge buttons wait for this read instead of asking too
        if (cached is not null) Show(cached.Prs, cached.FetchedAt);
        else if (!quiet || _fetchedAt is null) DrawSkeleton();
        if (fresh) return;
        bool Coming() => _reading is { } r && r.Scope == PrListCache.Key(scope, AllOpen.Filter) && r.Filters.Contains(PrBatch.Asked(_filter));
        if (!again)
        {
            if (Coming()) return; // its answer shows on whichever view is open then
            // Only once the view is on screen and the clicks have paused: the answer draws too.
            if (cached is not null)
            {
                try { await Task.Delay(300, cts.Token); }
                catch (OperationCanceledException) { return; }
                if (Coming()) return;
            }
        }
        await ReadAsync(scope);
    }

    private async Task ReadAsync(List<string> scope)
    {
        _reading?.Cancel.Cancel();
        var filters = Views().Select(v => v.Filter).Append(_filter).Select(PrBatch.Asked).ToHashSet();
        var reading = _reading = new Reading(PrListCache.Key(scope, AllOpen.Filter), filters, new CancellationTokenSource());
        DrawSide(); // placeholders where no count is known yet
        // What each repo had before: shown until it answers, and kept when it fails (stale beats gone; the toast says why).
        var before = filters.ToDictionary(f => f, f => Cache.Get(PrListCache.Key(scope, f))?.Prs ?? []);
        var got = new Dictionary<string, RepoPrs>(StringComparer.OrdinalIgnoreCase);
        List<PrDetails> ListOf(PrFilter f) =>
            [.. scope.SelectMany(r => got.TryGetValue(r, out var read) ? read.Lists[f] : before[f].Where(x => x.Repo.Equals(r, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(x => x.UpdatedAt)];

        void Arrived(string repo, RepoPrs read) => _root.DispatcherQueue.TryEnqueue(() =>
        {
            if (reading.Cancel.IsCancellationRequested) return;
            MergeDialog.AllowedCame(repo, read.Allowed);
            got[repo] = read;
            // The last one is drawn once, below, with everything.
            if (got.Count < scope.Count && filters.Contains(PrBatch.Asked(_filter))) Show(ListOf(PrBatch.Asked(_filter)), DateTimeOffset.Now);
        });
        BoardResult result;
        try { result = await Task.Run(() => Board.ReadAsync(scope, [.. filters], reading.Cancel.Token, Arrived)); }
        catch (OperationCanceledException) { return; }
        if (reading.Cancel.IsCancellationRequested) return;
        _reading = null;
        foreach (var (repo, read) in result.Repos) got[repo] = read;
        // One toast for every repo that failed: toasts shown together would sit on top of each other.
        if (result.Failed.Count > 0)
        {
            foreach (var (repo, error) in result.Failed)
            {
                Log.Write($"pull requests: {RepoName(repo)}: {error}");
                MergeDialog.AllowedCame(repo, null);
            }
            Toast(_root, string.Join("\n", result.Failed.Select(f => $"{RepoName(f.Repo)}: {FirstLine(f.Error)}")), error: true);
        }
        var now = DateTimeOffset.Now;
        if (got.Count > 0)
        {
            Cache.Keep(filters.Select(f => new KeyValuePair<string, IReadOnlyList<PrDetails>>(PrListCache.Key(scope, f), ListOf(f))), now);
            _ = Task.Run(Cache.Save);
        }
        var open = PrBatch.Asked(_filter);
        if (got.Count == 0 && Cache.Get(PrListCache.Key(scope, open)) is null) DrawEmpty("Couldn't list pull requests.", addRepo: false);
        else if (got.Count > 0 && filters.Contains(open)) Show(ListOf(open), now);
        DrawSide();
    }

    /// <summary>Going through the views this soon after they were read asks GitHub nothing (Refresh always asks).</summary>
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(1);

    /// <summary>Puts the open view's list on the table.</summary>
    private void Show(IReadOnlyList<PrDetails> prs, DateTimeOffset fetchedAt)
    {
        _prs = prs;
        _prsOf = PrBatch.Asked(_filter);
        _fetchedAt = fetchedAt;
        DrawSide();
        RefreshChoices();
        DrawRows();
    }

    /// <summary>How many pull requests a view lists, from its list (the one on screen, else the last one read); null before the first read.</summary>
    private int? CountOf(SavedView v, List<string> scope)
    {
        var f = PrBatch.Asked(v.Filter);
        var list = _prsOf == f ? _prs : Cache.Get(PrListCache.Key(scope, f))?.Prs;
        return list?.Count(x => PullRequestBoard.Shows(x, v.Filter, _host.Settings.PrHidden));
    }

    // ---- Sidebar ----

    /// <summary>
    /// The sidebar's elements, built once and kept: by what they are, with what they show (<c>Face</c>). A view has one
    /// for "open" and one for "not open" (a button's colours can be set only once, WindowHelpers.Paint).
    /// </summary>
    private readonly Dictionary<string, (object Face, UIElement Element)> _sideKept = [];

    private UIElement SideItem(string id, object face, Func<UIElement> build)
    {
        if (_sideKept.TryGetValue(id, out var kept) && kept.Face.Equals(face)) return kept.Element;
        var made = build();
        _sideKept[id] = (face, made);
        return made;
    }

    /// <summary>The sidebar as it is now: picking a view swaps two rows, a count its own row; the rest stays.</summary>
    private void DrawSide()
    {
        var theme = Theme.Current;
        var scope = Scope();
        UIElement Nav(SavedView v, bool menu)
        {
            if (menu && _renaming is { } r && r.Name == v.Name) return r.Row; // its name is being typed in it
            var on = v.Name == _viewName;
            var count = CountOf(v, scope);
            var coming = count is null && _reading is not null && !on;
            return SideItem($"view:{v.Name}|{on}|{menu}", (v, count, coming, theme), () => NavRow(v, menu, count, coming));
        }
        UIElement Header(string text, bool first = false) => SideItem("head:" + text, theme, () => SideHeader(text, first));

        List<UIElement> want = [Header("Views", first: true), .. PullRequestBoard.BuiltInViews.Select(v => Nav(v, menu: false)), Header("Repos")];
        foreach (var repo in _host.Settings.GitRepos().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var box = (CheckBox)SideItem("repo:" + repo, theme, () =>
            {
                var b = new CheckBox { Content = RepoName(repo), Margin = new Thickness(12, 0, 0, 0), MinWidth = 0 };
                b.Click += (_, _) => TickRepo(repo, b);
                return b;
            });
            box.IsChecked = scope.Contains(repo, StringComparer.OrdinalIgnoreCase);
            want.Add(box);
        }
        want.Add(SideItem("add", theme, () =>
        {
            var add = CrewButton("\uE710", "Add project");
            add.Margin = new Thickness(12, 8, 0, 0);
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Click += (_, _) => App.AddProject();
            return add;
        }));
        if (_host.Settings.PrSavedFilters.Count > 0)
        {
            want.Add(Header("Saved filters"));
            want.AddRange(_host.Settings.PrSavedFilters.Select(v => Nav(v, menu: true)));
        }
        Arrange(_side, want);
    }

    /// <summary>
    /// Makes a panel hold exactly <paramref name="want"/>, touching only what differs: an element already in its place
    /// isn't taken out and put back (that lays it out and loads it again). A focused button that is swapped for its
    /// other look hands the focus on, so the arrow and Tab keys carry on from it.
    /// </summary>
    private static void Arrange(Panel panel, IReadOnlyList<UIElement> want)
    {
        var keep = want.ToHashSet();
        var focused = FocusState.Unfocused;
        for (var i = panel.Children.Count - 1; i >= 0; i--)
        {
            if (keep.Contains(panel.Children[i])) continue;
            if (panel.Children[i] is Control { FocusState: not FocusState.Unfocused } c) focused = c.FocusState;
            panel.Children.RemoveAt(i);
        }
        Control? added = null;
        for (var i = 0; i < want.Count; i++)
        {
            if (i < panel.Children.Count && panel.Children[i].Equals(want[i])) continue;
            var at = panel.Children.IndexOf(want[i]);
            if (at >= 0) panel.Children.RemoveAt(at);
            panel.Children.Insert(i, want[i]);
            if (want[i] is Control b && AutomationProperties.GetItemStatus(b) == "Current view") added = b;
        }
        if (focused != FocusState.Unfocused) added?.Focus(focused);
    }

    private static TextBlock SideHeader(string text, bool first = false) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11.5,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 50,
        Foreground = Theme.B(Theme.Current.Text2),
        Margin = new Thickness(12, first ? 4 : 18, 12, 6),
    };

    /// <summary>A view in the sidebar: its name and count; the open one on the accent tint. Saved ones get a ⋯ menu.</summary>
    private UIElement NavRow(SavedView v, bool menu, int? shown, bool coming)
    {
        var p = Theme.Current;
        var on = v.Name == _viewName;
        var name = new TextBlock { Text = v.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement count = shown is { } c
            ? new Border
            {
                Background = Theme.B(p.Card2),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 1, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = c.ToString(System.Globalization.CultureInfo.CurrentCulture), FontSize = 12, Foreground = Theme.B(on ? p.AccentText : p.Text2) },
            }
            : coming ? Bone(18, 12) : new Border();
        var line = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } }, ColumnSpacing = 8 };
        line.Children.Add(name);
        Grid.SetColumn(count, 1);
        line.Children.Add(count);
        var b = new Button
        {
            Content = line,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 7, 10, 8),
            MinHeight = 0,
            CornerRadius = new CornerRadius(8),
        };
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (on) Paint(b, Theme.Soft(p.Accent), Theme.Soft(p.Accent), Theme.Soft(p.Accent), Theme.B(p.AccentText), Theme.B(p.AccentText), clear, clear);
        else Paint(b, clear, Theme.B(p.Card), Theme.B(p.Card2), Theme.B(p.Text1), Theme.B(p.Text1), clear, clear);
        AutomationProperties.SetName(b, v.Name);
        if (on) AutomationProperties.SetItemStatus(b, "Current view");
        b.Click += (_, _) => PickView(v);
        if (!menu) return b;

        var more = ToolButton("\uE712", $"Options for {v.Name}", 14, size: 30);
        more.Flyout = new MenuFlyout
        {
            Items = { MenuItem("Rename", "\uE8AC", () => RenameInPlace(v, name, b)), MenuItem("Delete", "\uE74D", () => DeleteView(v)) },
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
        };
        var row = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        row.Children.Add(b);
        more.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(more, 1);
        row.Children.Add(more);
        return row;
    }

    private void TickRepo(string repo, CheckBox box)
    {
        var all = _host.Settings.GitRepos();
        var ticked = Scope();
        if (box.IsChecked == true) ticked.Add(repo);
        else ticked.RemoveAll(r => r.Equals(repo, StringComparison.OrdinalIgnoreCase));
        if (ticked.Count == 0) { box.IsChecked = true; return; } // at least one repo stays listed
        var scope = all.Where(r => ticked.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        if (scope.Count == all.Count) scope = []; // every repo: also the ones added later
        MergeDialog.Remember(s => s.PrRepoScope = [.. scope]);
        if (!Scope().Contains(_repoPick, StringComparer.OrdinalIgnoreCase)) _repoPick = "";
        _prsOf = null; // the list on screen is the other repos'
        DrawSide();
        DrawFilters();
        _ = LoadAsync(quiet: false);
    }

    private void PickView(SavedView v)
    {
        var clicked = System.Diagnostics.Stopwatch.StartNew();
        _rowsBuilt = 0;
        using (UiWatch.Doing("pull requests view"))
        {
            _filter = v.Filter;
            _viewName = v.Name;
            Persist();
            DrawSide();
            DrawFilters();
            _ = LoadAsync(quiet: false); // up to its first wait: the cached list is on the table
            _root.UpdateLayout(); // it would run right after anyway; here the rows it makes count in the time
        }
        Log.Write($"timing: pull requests {v.Name}: {_rowsBuilt} rows built, in {clicked.ElapsedMilliseconds} ms");
    }

    /// <summary>A name another view has already (null: none has it).</summary>
    private string? NameTaken(string name, string? mine = null) =>
        (mine is null || !name.Equals(mine, StringComparison.OrdinalIgnoreCase)) && Views().Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ? $"A view named {name} already exists" : null;

    /// <summary>Save view: the filters as they are, under a name asked in the shared name box.</summary>
    private void SaveView(FrameworkElement anchor)
    {
        var box = new NameBox("Save view", "View name", "Save", name => NameTaken(name));
        box.Done = name =>
        {
            var view = new SavedView(name, _filter);
            MergeDialog.Remember(s => s.PrSavedFilters = [.. s.PrSavedFilters, view]);
            _viewName = name;
            Persist();
            DrawSide();
            DrawFilters();
            DrawSubtitle();
            Toast(_root, $"Saved {name}");
            return Task.CompletedTask;
        };
        box.ShowAt(anchor);
    }

    /// <summary>The saved filter being renamed in place, and its row: kept as it is (no redraw) until the box closes.</summary>
    private (string Name, UIElement Row)? _renaming;

    /// <summary>Rename: the filter's name in its row turns into a box (<see cref="InlineRename"/>); a name another view has won't do.</summary>
    private void RenameInPlace(SavedView v, TextBlock name, Button row)
    {
        if (_renaming is not null || row.Parent is not UIElement held) return;
        string? to = null;
        var edit = InlineRename.Start(name, typed => { to = typed; return Task.FromResult(true); }, problem: typed => NameTaken(typed, mine: v.Name), focusAfter: row);
        if (edit is null) return;
        _renaming = (v.Name, held);
        edit.Ended += () =>
        {
            _renaming = null;
            if (to is not null) RenameView(v, to);
            else DrawSide(); // what changed while it was open (a count)
        };
    }

    private void RenameView(SavedView v, string name)
    {
        MergeDialog.Remember(s => s.PrSavedFilters = s.PrSavedFilters.Select(x => x.Name == v.Name ? x with { Name = name } : x).ToList());
        if (_viewName == v.Name) { _viewName = name; Persist(); }
        DrawSide();
        DrawSubtitle();
    }

    private void DeleteView(SavedView v)
    {
        MergeDialog.Remember(s => s.PrSavedFilters = s.PrSavedFilters.Where(x => x.Name != v.Name).ToList());
        if (_viewName == v.Name) { _viewName = MatchView(_filter)?.Name; Persist(); }
        DrawSide();
        DrawFilters();
        DrawSubtitle();
        Toast(_root, $"Deleted {v.Name}");
    }

    /// <summary>
    /// Remembers the view and filter: on disk once the clicks pause. Saving reads and writes the whole settings file on
    /// the UI thread, which every click on a view waited for.
    /// </summary>
    private void Persist()
    {
        _host.Settings.PrView = _viewName;
        _host.Settings.PrFilter = _filter;
        _save.Stop();
        _save.Start();
    }

    private void SaveFilter()
    {
        var view = _viewName;
        var filter = _filter;
        MergeDialog.Remember(s => { s.PrView = view; s.PrFilter = filter; });
    }

    // ---- Filters ----

    private static readonly IReadOnlyList<(string Tag, string Label, string Glyph)> States =
    [
        ("open", "Open", "\uE823"),
        ("closed", "Closed", "\uE711"),
        ("merged", "Merged", "\uE73E"),
        ("all", "All", "\uE71D"),
    ];

    private static readonly IReadOnlyList<(string Tag, string Label, string Glyph)> Reviews =
    [
        ("required", "Review required", "\uE7B3"),
        ("approved", "Approved", "\uE73E"),
        ("changes_requested", "Changes requested", "\uE7BA"),
        ("requested-me", "Requested from me", "\uE77B"),
        ("reviewed-me", "Reviewed by me", "\uE930"),
    ];

    private static string ViewGlyph(string name) => name switch
    {
        "Needs my review" => "\uE7B3",
        "My PRs" => "\uE77B",
        "All open" => "\uE71D",
        "Drafts" => "\uE70F",
        "Recently merged" => "\uE73E",
        "Hidden" => "\uED1A",
        _ => "\uE734",
    };

    private void SetUpFilters()
    {
        AutomationProperties.SetName(_search, "Search pull requests");
        // Filters once typing pauses, as the board's search does: each draw re-sorts and rebuilds the visible rows.
        var typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        typing.Tick += (_, _) => { typing.Stop(); DrawRows(); };
        _search.TextChanged += (_, _) => { ShowClear(); typing.Stop(); typing.Start(); };
        _clearFilters.Click += (_, _) => ClearFilters();
        _view.Changed += tag => { if (Views().FirstOrDefault(v => v.Name == tag) is { } v) PickView(v); };
        _repo.Changed += tag => { _repoPick = tag; DrawFilters(); DrawRows(); };
        _state.Changed += tag => SetFilter(_filter with { State = tag });
        _author.Changed += tag => SetFilter(_filter with { Author = tag.Length == 0 ? null : tag });
        _label.Changed += tag => SetFilter(_filter with { Label = tag.Length == 0 ? null : tag });
        _assignee.Changed += tag => SetFilter(_filter with { Assignee = tag.Length == 0 ? null : tag });
        _review.Changed += tag => SetFilter(_filter with { Review = tag.Length == 0 ? null : tag });
    }

    private void SetFilter(PrFilter f)
    {
        if (f == _filter) return;
        _filter = f;
        _viewName = MatchView(f)?.Name;
        Persist();
        DrawSide();
        DrawFilters();
        _ = LoadAsync(quiet: false);
    }

    /// <summary>Back to every open PR of every listed repo, with no search.</summary>
    private void ClearFilters()
    {
        _repoPick = "";
        _search.Text = "";
        if (_filter != AllOpen.Filter || _viewName != AllOpen.Name) PickView(AllOpen);
        else { DrawFilters(); DrawRows(); }
    }

    private void ShowClear() => _clearFilters.Visibility =
        _filter != AllOpen.Filter || _repoPick.Length > 0 || _search.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private (string Text, object Theme, Border Tag)? _searchTag;
    private Button? _saveView;

    /// <summary>
    /// The filter row: search, each picker, a view's own search text, Save view (a filter no view has) and Clear
    /// filters. All are kept and stay in their place; only the ones that come or go are touched.
    /// </summary>
    private void DrawFilters()
    {
        List<UIElement> want = [_searchField ??= SearchField(_search)];
        if (!_withSide)
        {
            _view.Set(Views().Select(v => (v.Name, v.Name, ViewGlyph(v.Name))).ToList(), _viewName ?? "");
            want.Add(_view.Root);
        }
        var repos = Scope();
        if (repos.Count > 1)
        {
            _repo.Set(repos.Select(r => new SearchPicker.Choice(r, RepoName(r))).ToList(), _repoPick);
            want.Add(_repo.Root);
        }
        _state.Set(States, _filter.State);
        _review.Set(Reviews, _filter.Review ?? "");
        want.AddRange([_state.Root, _author.Root, _label.Root, _assignee.Root, _review.Root]);
        RefreshChoices();

        // A view's search text (e.g. Drafts' "draft:true") has no picker: it shows as a tag of its own.
        if (!string.IsNullOrWhiteSpace(_filter.Search))
        {
            if (_searchTag is not { } kept || kept.Text != _filter.Search || !ReferenceEquals(kept.Theme, Theme.Current))
                _searchTag = kept = (_filter.Search, Theme.Current, SearchTag(_filter.Search));
            want.Add(kept.Tag);
        }
        if (_viewName is null)
        {
            if (_saveView is null)
            {
                var save = _saveView = CrewButton("\uE74E", "Save view", text: true);
                save.Click += (_, _) => SaveView(save);
            }
            want.Add(_saveView);
        }
        want.Add(_clearFilters);
        Arrange(_filters, want);
        ShowClear();
        DrawSubtitle();
    }

    private static Border SearchTag(string search)
    {
        var p = Theme.Current;
        var tag = new Border
        {
            Height = PickerHeight,
            Padding = new Thickness(10, 0, 12, 0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.B(p.Border),
            Background = Theme.B(p.Card),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "\uE721", FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = search, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetName(tag, "Search: " + search);
        return tag;
    }

    /// <summary>Author, assignee and label choices: the people and labels on the PRs listed, plus the one chosen.</summary>
    private void RefreshChoices()
    {
        static List<TeamMember> People(IEnumerable<string> logins, string? chosen) =>
            logins.Append(chosen ?? "").Where(l => l.Length > 0 && l != "@me").Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(l => l, StringComparer.OrdinalIgnoreCase).Select(l => new TeamMember(l, l)).ToList();
        IReadOnlyList<(string, string)> me = [("@me", "Me")];
        _author.Set(me, People(_prs.Select(x => x.Pr.Author), _filter.Author), _filter.Author ?? "");
        _assignee.Set(me, People(_prs.SelectMany(x => x.Assignees.Concat(x.Reviewers.Select(r => r.Login))), _filter.Assignee), _filter.Assignee ?? "");
        var labels = _prs.SelectMany(x => x.Labels).Append(_filter.Label ?? "").Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase);
        _label.Set(labels.Select(l => new SearchPicker.Choice(l, l)).ToList(), _filter.Label ?? "");
    }

    // ---- Title, subtitle, layout ----

    private void DrawSubtitle()
    {
        _title.Text = $"Pull Requests · {_viewName ?? "Filtered"}";
        var repos = Scope();
        List<string> shown = _repoPick.Length > 0 ? [_repoPick] : repos;
        var parts = new List<string>();
        if (_fetchedAt is not null)
        {
            var state = _filter.State switch { "merged" => "merged", "closed" => "closed", "all" => "in all", _ => "open" };
            parts.Add($"{Visible().Count} {state}");
        }
        if (shown.Count > 0) parts.Add(string.Join(", ", shown.Select(RepoName)));
        if (_fetchedAt is { } fetched) parts.Add("fetched " + BoardView.Ago(fetched, DateTimeOffset.Now));
        _subtitle.Text = string.Join(" · ", parts);
    }

    /// <summary>Hides the Diff column (and shortens the labels) on a narrow page, and the sidebar on a narrower one (no sideways scroll).</summary>
    private void Fit(double width)
    {
        var wide = width >= WideWidth;
        var withSide = width >= SideWidth;
        if (wide == _wide && withSide == _withSide) return;
        var sideChanged = withSide != _withSide;
        _wide = wide;
        _withSide = withSide;
        _root.ColumnDefinitions[0].Width = withSide ? new GridLength(210) : new GridLength(0);
        _root.ColumnSpacing = withSide ? 18 : 0;
        _sideScroll.Visibility = withSide ? Visibility.Visible : Visibility.Collapsed;
        if (sideChanged) DrawFilters();
        DrawTableHead();
        if (_fetchedAt is not null) DrawRows();
    }

    // ---- Rows ----

    /// <summary>The PRs shown: the list, narrowed by the search box and the Repo picker, in the chosen order.</summary>
    private List<PrDetails> Visible()
    {
        var q = _search.Text.Trim().TrimStart('#');
        bool Hit(PrDetails x) => q.Length == 0
            || x.Pr.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || x.Pr.Head.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || x.Pr.Number.ToString(System.Globalization.CultureInfo.InvariantCulture).StartsWith(q, StringComparison.Ordinal);
        var s = _host.Settings;
        var list = _prs.Where(x => PullRequestBoard.Shows(x, _filter, s.PrHidden)
            && (_repoPick.Length == 0 || x.Repo.Equals(_repoPick, StringComparison.OrdinalIgnoreCase)) && Hit(x));
        IOrderedEnumerable<PrDetails> sorted = _sort switch
        {
            SortBy.Into => list.OrderByDescending(x => PullRequestBoard.Kind(x.Pr.Base, s.CriticalBranches, s.WarningBranches))
                .ThenBy(x => x.Pr.Base, StringComparer.OrdinalIgnoreCase),
            SortBy.Reviewer => list.OrderBy(x => Worst(x)),
            _ => list.OrderByDescending(x => x.UpdatedAt),
        };
        var ordered = sorted.ThenByDescending(x => x.UpdatedAt).ToList();
        if (_reversed) ordered.Reverse();
        return ordered;
    }

    /// <summary>A PR's worst reviewer state, for sorting: changes requested, pending, commented, approved, then none.</summary>
    private static int Worst(PrDetails x) => x.Reviewers.Count == 0 ? 4 : x.Reviewers.Min(r => r.State switch
    {
        PrReviewState.ReviewAgain or PrReviewState.ChangesRequested => 0,
        PrReviewState.Pending => 1,
        PrReviewState.Commented => 2,
        _ => 3,
    });

    /// <summary>The hidden ones as the lists were drawn last.</summary>
    private HashSet<string> _hiddenDrawn = [];

    private void DrawRows()
    {
        _hiddenDrawn = [.. _host.Settings.PrHidden];
        if (_fetchedAt is null) return;
        var list = Visible();
        DrawSubtitle();
        if (list.Count == 0)
        {
            DrawEmpty(_prs.Count == 0 ? "No pull requests here." : "No pull requests match the search.", addRepo: false);
            return;
        }
        ShowRows(list.Select(FaceOf).ToList());
        if (!_body.Children.Contains(_rowsScroll))
        {
            _body.Children.Clear();
            _body.Children.Add(_rowsScroll);
        }
    }

    private void DrawSkeleton()
    {
        _body.Children.Clear();
        var rows = new StackPanel();
        for (var i = 0; i < 6; i++)
        {
            var g = RowGrid();
            g.Padding = new Thickness(14, 12, 14, 12);
            g.BorderThickness = new Thickness(0, 0, 0, 1);
            g.BorderBrush = Brush("CrewDivider");
            Place(g, new StackPanel { Spacing = 7, Children = { Bone(i % 2 == 0 ? 320 : 240, 14), Bone(200, 11) } }, 1);
            var into = Bone(70, 18);
            into.HorizontalAlignment = HorizontalAlignment.Center;
            Place(g, into, 2);
            Place(g, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Bone(24, 24, 12), Bone(80, 12) } }, 3);
            if (_wide) Place(g, Bone(56, 12), 4);
            Place(g, Bone(30, 30), 5);
            rows.Children.Add(g);
        }
        _body.Children.Add(rows);
    }

    private void DrawEmpty(string text, bool addRepo)
    {
        _body.Children.Clear();
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(24, 32, 24, 32), HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = text, Foreground = Theme.B(Theme.Current.Text2), TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
        if (addRepo)
        {
            var add = CrewButton("\uE710", "Add project", primary: true);
            add.HorizontalAlignment = HorizontalAlignment.Center;
            add.Click += (_, _) => App.AddProject();
            panel.Children.Add(add);
        }
        _body.Children.Add(panel);
    }

    /// <summary>The table's header: sort buttons for Title · Updated, Into and Reviewer.</summary>
    private void DrawTableHead()
    {
        _tableHead.Children.Clear();
        _tableHead.ColumnDefinitions.Clear();
        foreach (var c in RowGrid().ColumnDefinitions.ToList()) _tableHead.ColumnDefinitions.Add(new ColumnDefinition { Width = c.Width });
        _tableHead.Padding = new Thickness(14, 6, 14, 6);
        _tableHead.ColumnSpacing = 12;
        _tableHead.BorderThickness = new Thickness(0, 0, 0, 1);
        _tableHead.BorderBrush = Brush("CrewDivider");
        Place(_tableHead, SortButton(SortBy.Updated, "Title · updated"), 1);
        var into = SortButton(SortBy.Into, "Into");
        into.HorizontalAlignment = HorizontalAlignment.Center; // over the centred branch pills
        into.Margin = new Thickness(0);
        Place(_tableHead, into, 2);
        Place(_tableHead, SortButton(SortBy.Reviewer, "Reviewer"), 3);
        if (_wide) Place(_tableHead, HeadText("Diff", HorizontalAlignment.Right), 4);
    }

    private static TextBlock HeadText(string text, HorizontalAlignment align = HorizontalAlignment.Left) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 50,
        Foreground = Theme.B(Theme.Current.Text2),
        HorizontalAlignment = align,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private Button SortButton(SortBy by, string label)
    {
        var p = Theme.Current;
        var on = _sort == by;
        var text = HeadText(label + (on ? _reversed ? " ↑" : " ↓" : ""));
        var b = new Button { Content = text, Padding = new Thickness(4, 4, 4, 4), Margin = new Thickness(-4, 0, 0, 0), MinHeight = 0, MinWidth = 0, CornerRadius = new CornerRadius(4) };
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Paint(b, clear, Theme.B(p.Card2), Theme.B(p.Border), Theme.B(on ? p.Text1 : p.Text2), Theme.B(p.Text1), clear, clear);
        text.Foreground = Theme.B(on ? p.Text1 : p.Text2);
        AutomationProperties.SetName(b, $"Sort by {label}");
        AutomationProperties.SetItemStatus(b, on ? _reversed ? "Sorted ascending" : "Sorted descending" : "Not sorted");
        b.Click += (_, _) =>
        {
            if (_sort == by) _reversed = !_reversed;
            else { _sort = by; _reversed = false; }
            DrawTableHead();
            DrawRows();
            if (_tableHead.Children.OfType<Button>().FirstOrDefault(x => AutomationProperties.GetName(x) == $"Sort by {label}") is { } again)
                again.Focus(FocusState.Keyboard);
        };
        return b;
    }

    private static string FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? s;

    // ---- Small layout panels (WinUI has neither) ----

    /// <summary>Lays its children left to right and wraps them onto new lines when the row is full.</summary>
    internal sealed partial class WrapRow : Panel
    {
        public double Spacing { get; set; }
        public double LineSpacing { get; set; }

        protected override Size MeasureOverride(Size available)
        {
            double x = 0, y = 0, line = 0, width = 0;
            foreach (var c in Children)
            {
                c.Measure(new Size(available.Width, double.PositiveInfinity));
                var d = c.DesiredSize;
                if (d.Width == 0 && d.Height == 0) continue;
                if (x > 0 && x + d.Width > available.Width + Slack) { y += line + LineSpacing; x = 0; line = 0; }
                x += d.Width + Spacing;
                line = Math.Max(line, d.Height);
                width = Math.Max(width, x - Spacing);
            }
            return new Size(double.IsInfinity(available.Width) ? width : Math.Min(width, available.Width), y + line);
        }

        /// <summary>
        /// Room to spare when deciding to wrap: layout rounding can hand Arrange a hair less than Measure asked for,
        /// and the last item of a full line then wrapped alone (the widget launcher's example chips, off-centre).
        /// </summary>
        private const double Slack = 0.5;

        protected override Size ArrangeOverride(Size final)
        {
            double x = 0, y = 0, line = 0;
            // A centred row centres each line too (a short last line sits in the middle, not on the left).
            var centre = HorizontalAlignment == HorizontalAlignment.Center;
            var placed = new List<(UIElement C, double X)>();
            void Flush()
            {
                var shift = centre && placed.Count > 0 ? Math.Max(0, (final.Width - (x - Spacing)) / 2) : 0;
                foreach (var (c, cx) in placed) c.Arrange(new Rect(cx + shift, y + (line - c.DesiredSize.Height) / 2, c.DesiredSize.Width, c.DesiredSize.Height));
                placed.Clear();
            }
            foreach (var c in Children)
            {
                var d = c.DesiredSize;
                if (d.Width == 0 && d.Height == 0) { c.Arrange(new Rect(0, 0, 0, 0)); continue; }
                if (x > 0 && x + d.Width > final.Width + Slack) { Flush(); y += line + LineSpacing; x = 0; line = 0; }
                placed.Add((c, x));
                x += d.Width + Spacing;
                line = Math.Max(line, d.Height);
            }
            Flush();
            return final;
        }
    }

    /// <summary>
    /// One line of children at their own widths, except <see cref="Shrink"/>, which gets what's left (and ends in "…"):
    /// a title with its chip and labels, or a branch name in the meta line.
    /// </summary>
    internal sealed partial class ShrinkRow : Panel
    {
        public int Shrink { get; set; }
        public double Spacing { get; set; } = 6;

        protected override Size MeasureOverride(Size available)
        {
            double used = 0, height = 0;
            var shown = 0;
            for (var i = 0; i < Children.Count; i++)
            {
                if (i == Shrink) continue;
                var c = Children[i];
                c.Measure(new Size(double.PositiveInfinity, available.Height));
                if (c.Visibility != Visibility.Visible) continue;
                used += c.DesiredSize.Width;
                height = Math.Max(height, c.DesiredSize.Height);
                shown++;
            }
            var s = Shrink < Children.Count ? Children[Shrink] : null;
            if (s is not null && s.Visibility == Visibility.Visible) shown++;
            used += Spacing * Math.Max(0, shown - 1);
            // The others alone wider than the row (a very long target branch): each takes what's left, in order, and
            // ends in "…" instead of running past the edge.
            if (!double.IsInfinity(available.Width) && used > available.Width)
            {
                var room = available.Width;
                used = height = 0;
                for (var i = 0; i < Children.Count; i++)
                {
                    if (i == Shrink || Children[i].Visibility != Visibility.Visible) continue;
                    Children[i].Measure(new Size(Math.Max(0, room), available.Height));
                    room -= Children[i].DesiredSize.Width + Spacing;
                    used += Children[i].DesiredSize.Width + Spacing;
                    height = Math.Max(height, Children[i].DesiredSize.Height);
                }
            }
            var left = double.IsInfinity(available.Width) ? double.PositiveInfinity : Math.Max(0, available.Width - used);
            s?.Measure(new Size(left, available.Height));
            // Squeezed to nothing, it isn't shown: its height (a wrapping text stands a letter a line) doesn't count.
            if (s is not null && left > 0)
            {
                used += s.DesiredSize.Width;
                height = Math.Max(height, s.DesiredSize.Height);
            }
            return new Size(double.IsInfinity(available.Width) ? used : Math.Min(used, available.Width), height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            double others = 0;
            var shown = 0;
            for (var i = 0; i < Children.Count; i++)
            {
                if (Children[i].Visibility != Visibility.Visible) continue;
                shown++;
                if (i != Shrink) others += Children[i].DesiredSize.Width;
            }
            others += Spacing * Math.Max(0, shown - 1);
            double x = 0;
            for (var i = 0; i < Children.Count; i++)
            {
                var c = Children[i];
                if (c.Visibility != Visibility.Visible) { c.Arrange(new Rect(0, 0, 0, 0)); continue; }
                var w = i == Shrink ? Math.Max(0, Math.Min(c.DesiredSize.Width, final.Width - others)) : Math.Min(c.DesiredSize.Width, Math.Max(0, final.Width - x));
                c.Arrange(new Rect(x, (final.Height - c.DesiredSize.Height) / 2, w, c.DesiredSize.Height));
                x += w + Spacing;
            }
            return final;
        }
    }
}
