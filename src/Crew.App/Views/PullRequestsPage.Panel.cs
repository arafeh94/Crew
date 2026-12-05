using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The diff side panel: a row's click opens its PR's diff over the right of the table (the Diff tab's PR mode, made
/// compact), with Open in tab and close (or Esc, or a click anywhere outside it). Another row's click swaps the panel
/// to that PR.
/// </summary>
public sealed partial class PullRequestsPage
{
    private void SetUpPanel()
    {
        var p = Theme.Current;
        Grid.SetColumnSpan(_panel, 2);
        _panel.HorizontalAlignment = HorizontalAlignment.Right;
        _panel.Margin = new Thickness(0, -16, -24, -16); // over the page's padding, out to the tab's edges
        _panel.Background = Theme.B(p.Page);
        _panel.BorderBrush = Theme.B(p.Border);
        _panel.BorderThickness = new Thickness(1, 0, 0, 0);
        _panel.Transitions = [new PaneThemeTransition { Edge = EdgeTransitionLocation.Right }];
        var esc = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        esc.Invoked += (_, e) => { e.Handled = true; ClosePanel(); };
        _panel.KeyboardAccelerators.Add(esc);
        _panel.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden; // no "Esc" hint over the list

        // A click outside the panel closes it, buttons included (handledEventsToo); a row's click switches it instead.
        _root.Background = Clear; // the page's empty space takes clicks too
        _root.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) =>
        {
            if (_panelKey is null) return;
            for (var d = e.OriginalSource as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
                if (d == _panel || d is Grid { Tag: PrDetails }) return;
            ClosePanel();
        }), handledEventsToo: true);
    }

    /// <summary>
    /// The width dragged on the panel's left edge (kept in LocalState), or about 60% of the page, never under 640 px;
    /// always leaving a strip of the list to click.
    /// </summary>
    private double PanelWidth(double page)
    {
        var most = Math.Max(320, page - 48);
        return Math.Clamp(PanelChosen ?? Math.Max(640, page * 0.6), Math.Min(420, most), most);
    }

    private static string PanelWidthPath => System.IO.Path.Combine(Paths.LocalState, "pr-panel-width.txt");
    private static double? _panelChosen;
    private static bool _panelRead;

    private static double? PanelChosen
    {
        get
        {
            if (_panelRead) return _panelChosen;
            _panelRead = true;
            try
            {
                if (System.IO.File.Exists(PanelWidthPath) && double.TryParse(System.IO.File.ReadAllText(PanelWidthPath).Trim(),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w)) _panelChosen = w;
            }
            catch (System.IO.IOException) { }
            return _panelChosen;
        }
    }

    /// <summary>The panel's left edge: drag to make the diff wider or narrower.</summary>
    private ResizeGrip PanelGrip()
    {
        var grip = new ResizeGrip { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, 0, 0, 0) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, "Resize the diff panel");
        double startX = 0, startWidth = 0;
        var dragging = false;
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            dragging = grip.CapturePointer(e.Pointer);
            startX = e.GetCurrentPoint(_root).Position.X;
            startWidth = _panel.ActualWidth;
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            _panelChosen = startWidth - (e.GetCurrentPoint(_root).Position.X - startX);
            _panelRead = true;
            _panel.Width = PanelWidth(_root.ActualWidth);
            e.Handled = true;
        };
        void Done()
        {
            if (!dragging) return;
            dragging = false;
            _panelChosen = _panel.Width;
            try { System.IO.File.WriteAllText(PanelWidthPath, Math.Round(_panel.Width).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            catch (System.IO.IOException ex) { Log.Write("pr panel width: " + ex.Message); }
        }
        grip.PointerReleased += (_, e) => { Done(); grip.ReleasePointerCapture(e.Pointer); e.Handled = true; };
        grip.PointerCaptureLost += (_, _) => Done();
        grip.Tapped += (_, e) => e.Handled = true;
        return grip;
    }

    private static bool Same(PrDetails a, PrDetails b) => PullRequestBoard.SeenKey(a).Equals(PullRequestBoard.SeenKey(b), StringComparison.OrdinalIgnoreCase);

    private Brush RowBackground(PrDetails pr) => _panelPr is { } open && Same(open, pr) ? Theme.Soft(Theme.Current.Accent) : Clear;

    private void ShowPanel(PrDetails pr)
    {
        if (!ShowInPanel("pr:" + PullRequestBoard.SeenKey(pr), pr, close => new DiffPage(pr, openInTab: () => OpenTab(pr), close))) return;
        MarkSeen(pr);
        HighlightRows();
    }

    /// <summary>Two branches' diff in the side panel (Crew's open_diff tool), no pull request needed.</summary>
    public void ShowCompare(string repoName, string branch, string baseBranch) =>
        ShowInPanel($"compare:{repoName}:{baseBranch}...{branch}", null,
            close => new DiffPage(repoName, branch, baseBranch, openInTab: () => { ClosePanel(); App.OpenCompare(repoName, branch, baseBranch); }, close));

    /// <summary>An issue's branches in the side panel (Crew's open_diff tool).</summary>
    public void ShowIssueDiff(string issueKey, IReadOnlyList<GitBranch> branches) =>
        ShowInPanel("diff:" + issueKey.ToUpperInvariant(), null,
            close => new DiffPage(issueKey, branches, openInTab: () => { ClosePanel(); App.OpenDiff(issueKey, branches); }, close));

    /// <summary>
    /// Slides a diff in (or swaps the one shown). key names what it shows: the same key again leaves it. False when it
    /// was showing already. The diff's close works only while the panel still shows it: a merge that finishes later
    /// leaves another diff open.
    /// </summary>
    private bool ShowInPanel(string key, PrDetails? pr, Func<Action, DiffPage> make)
    {
        var open = _root.Children.Contains(_panel);
        if (open && string.Equals(_panelKey, key, StringComparison.OrdinalIgnoreCase)) return false;
        _panelKey = key;
        _panelPr = pr;
        _panel.Children.Clear();
        _panel.Children.Add(make(() => { if (string.Equals(_panelKey, key, StringComparison.OrdinalIgnoreCase)) ClosePanel(); }).Root);
        _panel.Children.Add(PanelGrip());
        if (!open) _root.Children.Add(_panel);
        if (pr is null) HighlightRows();
        return true;
    }

    private void ClosePanel()
    {
        if (!_root.Children.Remove(_panel)) return;
        _panel.Children.Clear();
        _panelPr = null;
        _panelKey = null;
        HighlightRows();
    }

    /// <summary>
    /// Opens a pull request's diff in the side panel (a notification's click): from the list when it's there, else
    /// read from GitHub. A toast says why when it can't.
    /// </summary>
    public async void ShowPr(string repo, int number)
    {
        bool Is(PrDetails x) => x.Repo.Equals(repo, StringComparison.OrdinalIgnoreCase) && x.Pr.Number == number;
        if (_prs.FirstOrDefault(Is) is { } listed) { ShowPanel(listed); return; }
        try
        {
            if (await Task.Run(() => Board.DetailsAsync(repo, number, CancellationToken.None)) is { } pr) ShowPanel(pr);
            else Toast(_root, $"Couldn't find #{number} on GitHub", error: true);
        }
        catch (Exception ex)
        {
            Log.Write($"pull requests: open #{number}: {ex.Message}");
            Toast(_root, $"Couldn't open #{number}: {FirstLine(ex.Message)}", error: true);
        }
    }

    private static readonly SavedView Hidden = PullRequestBoard.BuiltInViews.First(v => v.Filter.Hidden);

    /// <summary>The list holds every open PR (All open, or Hidden, which lists them all and shows the hidden ones).</summary>
    private static bool AllOpenList(PrFilter f) => (f with { Hidden = false }) == AllOpen.Filter;

    /// <summary>How many open PRs are hidden, from a list Crew has (on screen or cached); null when it has none.</summary>
    private int? HiddenCount(List<string> scope)
    {
        var hidden = _host.Settings.PrHidden;
        var all = AllOpenList(_filter) && _fetchedAt is not null ? _prs
            : (Cache.Get(PrListCache.Key(scope, AllOpen.Filter)) ?? Cache.Get(PrListCache.Key(scope, Hidden.Filter)))?.Prs;
        return all?.Count(x => hidden.Contains(PullRequestBoard.SeenKey(x)));
    }

    /// <summary>The open view's count from its list (the hidden ones apart), and Hidden's when the list has every open PR. True if one changed.</summary>
    private bool CountShown()
    {
        var hidden = _host.Settings.PrHidden;
        var changed = false;
        void Set(string name, int n)
        {
            if (_counts.TryGetValue(name, out var was) && was == n) return;
            _counts[name] = n;
            changed = true;
        }
        if (_viewName is not null) Set(_viewName, _prs.Count(x => PullRequestBoard.Shows(x, _filter, hidden)));
        if (AllOpenList(_filter)) Set(Hidden.Name, _prs.Count(x => hidden.Contains(PullRequestBoard.SeenKey(x))));
        return changed;
    }

    /// <summary>Hides a PR on this PC (or brings it back): saved in Crew's settings here, never on GitHub.</summary>
    private void SetHidden(PrDetails pr, bool hide)
    {
        var key = PullRequestBoard.SeenKey(pr);
        MergeDialog.Remember(s => { if (hide) s.PrHidden.Add(key); else s.PrHidden.Remove(key); });
        if (_panelPr is { } open && Same(open, pr)) ClosePanel();
        // Counts: the list on screen says it exactly; otherwise Hidden and All open move by one.
        if (!AllOpenList(_filter))
        {
            var by = hide ? 1 : -1;
            if (_counts.TryGetValue(Hidden.Name, out var h) && h is { } hn) _counts[Hidden.Name] = Math.Max(0, hn + by);
            if (pr.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase) && _counts.TryGetValue(AllOpen.Name, out var a) && a is { } an)
                _counts[AllOpen.Name] = Math.Max(0, an - by);
        }
        CountShown();
        DrawSide();
        DrawRows();
        Toast(_root, hide ? $"#{pr.Pr.Number} hidden on this PC: it's under Hidden" : $"#{pr.Pr.Number} is back in the list");
    }

    /// <summary>The PR's diff in a Crew tab of its own (the panel closes).</summary>
    private void OpenTab(PrDetails pr)
    {
        MarkSeen(pr);
        ClosePanel();
        App.OpenPrDiff(pr);
    }

    /// <summary>Opened: its unread dot goes.</summary>
    private void MarkSeen(PrDetails pr)
    {
        if (!PullRequestBoard.IsUnread(pr, _host.Settings.PrSeen)) return;
        var key = PullRequestBoard.SeenKey(pr);
        MergeDialog.Remember(s => s.PrSeen[key] = pr.UpdatedAt);
        DrawRows();
    }

    /// <summary>The panel's PR is tinted in the list (rows on screen now; new ones take it as they're made).</summary>
    private void HighlightRows()
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(_rows); i++)
            if (VisualTreeHelper.GetChild(_rows, i) is Grid { Tag: PrDetails pr } g) g.Background = RowBackground(pr);
    }

    /// <summary>Whether a click landed on a button inside the row (title, merge), which does its own thing.</summary>
    private static bool OnButton(DependencyObject? hit, DependencyObject row)
    {
        for (var e = hit; e is not null && e != row; e = VisualTreeHelper.GetParent(e))
            if (e is ButtonBase) return true;
        return false;
    }

    private MenuFlyout RowMenu(PrDetails pr)
    {
        var diff = new MenuFlyoutItem { Text = "Open diff", Icon = new FontIcon { Glyph = "\uE8A0" } };
        var tab = new MenuFlyoutItem { Text = "Open in tab", Icon = new FontIcon { Glyph = "\uE8A7" } };
        var github = new MenuFlyoutItem { Text = "Open on GitHub", Icon = new FontIcon { Glyph = "\uE774" } };
        diff.Click += (_, _) => ShowPanel(pr);
        tab.Click += (_, _) => OpenTab(pr);
        github.Click += async (_, _) => { if (Uri.TryCreate(pr.Pr.Url, UriKind.Absolute, out var url)) await OpenLinkAsync(url); };
        // Hidden on this PC only: the PR leaves every view but Hidden (and comes back from there).
        var isHidden = _host.Settings.PrHidden.Contains(PullRequestBoard.SeenKey(pr));
        var hide = new MenuFlyoutItem { Text = isHidden ? "Unhide" : "Hide", Icon = new FontIcon { Glyph = isHidden ? "" : "" } };
        hide.Click += (_, _) => SetHidden(pr, !isHidden);
        var menu = new MenuFlyout { Items = { diff, tab, github, hide } };
        if (PullRequests.IssueKeyOf(pr.Pr) is { } issue)
        {
            var jira = new MenuFlyoutItem { Text = $"Open {issue}", Icon = new FontIcon { Glyph = "\uE8A5" } };
            jira.Click += (_, _) => IssueDialog.Show(_root, issue);
            menu.Items.Add(jira);
        }
        return menu;
    }
}
