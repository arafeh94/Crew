using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Git;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's Pull requests (design 20-23, 26): the left column's second tab lists the repo's pull requests, one row
/// each, kept by number; a picked one opens in the middle column (the shared DiffPage, as the Pull Requests page shows
/// it). The open ones also mark their branches: a line on the branch's row, and View PR in its header.
/// </summary>
internal sealed partial class GitPage
{
    private static readonly string[] PrStates = ["open", "merged", "closed"];

    private readonly Segments _prState = new([("", "Open"), ("", "Merged"), ("", "Closed")], new Thickness(0));
    private readonly TextBox _prSearch = new() { PlaceholderText = "Filter pull requests" };
    private readonly PeoplePicker _prAuthor = new(pickGroups: false) { Placeholder = "Author" };
    private readonly SearchPicker _prInto = new("\uE8AB", "Search branches") { Placeholder = "Into" };
    private readonly StackPanel _prHead = new() { Spacing = 8, Margin = new Thickness(12, 0, 12, 8), Visibility = Visibility.Collapsed };
    private readonly StackPanel _prList = new() { Spacing = 2 };
    private readonly StackPanel _prSkeleton = new() { Spacing = 14, Margin = new Thickness(12, 8, 12, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _prEmpty = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 16, 12, 0), Visibility = Visibility.Collapsed };
    private readonly ScrollViewer _prScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly Grid _prView = new() { Visibility = Visibility.Collapsed };

    /// <summary>Each state's list as gh gave it (open, merged, closed), for the repo in <see cref="_prsRepo"/>.</summary>
    private readonly Dictionary<string, IReadOnlyList<PrDetails>> _prLists = [];
    private readonly Dictionary<string, DateTimeOffset> _prRead = [];
    private string _prsRepo = "";
    private string? _prAuthorPick;
    private string _prIntoPick = "";
    private int _prLoad;
    /// <summary>The rows built so far, kept by number: a filter or state switch only re-arranges them.</summary>
    private readonly Dictionary<(string Repo, int Number), (string Face, Border Row, Grid Mark)> _prRows = [];
    private PrDetails? _prShown;
    private (IReadOnlyList<PrDetails> All, string? Author, string Into, string Me)? _choicesOf;

    private static readonly TimeSpan PrsLately = TimeSpan.FromMinutes(1);

    /// <summary>The Pull requests tab's head (search, state, author, into) and list, put in the left column's cells.</summary>
    private void PrColumn(Grid col)
    {
        _root.Loaded += (_, _) => { MergeDialog.Reviewed -= PrReviewed; MergeDialog.Reviewed += PrReviewed; };
        _root.Unloaded += (_, _) => { if (!_root.IsLoaded) MergeDialog.Reviewed -= PrReviewed; };
        var p = P;
        _prEmpty.Foreground = Theme.B(p.Text3);
        for (var i = 0; i < 4; i++) _prSkeleton.Children.Add(SkeletonLines(3));
        var search = SearchField(_prSearch);
        var pickers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _prAuthor.Root, _prInto.Root } };
        _prHead.Children.Add(search);
        _prHead.Children.Add(_prState.Root);
        _prHead.Children.Add(pickers);
        _prScroll.Content = new StackPanel { Padding = new Thickness(8, 0, 8, 12), Children = { _prSkeleton, _prList, _prEmpty } };
        Grid.SetRow(_prHead, 1);
        Grid.SetRow(_prScroll, 2);
        col.Children.Add(_prHead);
        col.Children.Add(_prScroll);
        _prState.Picked += picked => { ArrangePrs(); _ = LoadPrsAsync(); };
        _prSearch.TextChanged += (_, _) => ArrangePrs();
        _prAuthor.Changed += tag => { _prAuthorPick = tag.Length == 0 ? null : tag; ArrangePrs(); };
        _prInto.Changed += tag => { _prIntoPick = tag; ArrangePrs(); };
    }

    /// <summary>The middle column's cover for a picked pull request (over the branch's header, graph and commit).</summary>
    private void PrViewIn(Grid middle)
    {
        _prView.Background = Theme.B(P.Page);
        Grid.SetRowSpan(_prView, 3);
        middle.Children.Add(_prView);
    }

    private string PrStateNow => PrStates[Math.Clamp(_prState.Selected, 0, 2)];

    /// <summary>Another repo: its pull requests aren't these. The rows go; the open list is read for its branches.</summary>
    private void ResetPrs(string repo)
    {
        if (repo == _prsRepo) return;
        // A linked project shows every repository's: these stay in the list while the page moves on.
        foreach (var (state, list) in _prLists) _sidePrs[(_prsRepo, state)] = list;
        _prsRepo = repo;
        _prLoad++;
        _prLists.Clear();
        _prRead.Clear();
        _prRows.Clear();
        _choicesOf = null;
        _prList.Children.Clear();
        ClosePrView();
        _tabs.SetLabel(1, "PRs");
        if (repo.Length == 0) return;
        if (_link is not null)
        {
            foreach (var state in PrStates) if (_sidePrs.TryGetValue((repo, state), out var list)) _prLists[state] = list;
            ArrangePrs();
        }
        ReadLogin(repo);
        _ = LoadPrsAsync("open");
    }

    /// <summary>
    /// Reads one state's pull requests from GitHub (the one on screen when none is named), unless read in the last
    /// minute. <paramref name="force"/>: read again anyway (a refresh, a PR just created).
    /// </summary>
    private async Task LoadPrsAsync(string? state = null, bool force = false)
    {
        var repo = _prsRepo;
        state ??= PrStateNow;
        if (repo.Length == 0) return;
        _ = LoadSidePrsAsync(state, force);
        if (!force && _prRead.TryGetValue(state, out var at) && DateTimeOffset.Now - at < PrsLately) return;
        _prRead[state] = DateTimeOffset.Now;
        var load = ++_prLoad;
        if (!_prLists.ContainsKey(state) && state == PrStateNow) ShowPrSkeleton(true);
        try
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            // One GraphQL call, the Pull Requests page's: each PR's commit dates come with it (Review again) at a cost
            // GitHub takes; gh pr list --json commits asks for every commit's authors too and is refused.
            var filter = new PrFilter(State: state);
            var list = (await Task.Run(() => _prs.ReadAsync(repo, [filter], CancellationToken.None))).Lists[PrBatch.Asked(filter)];
            if (repo != _prsRepo) return;
            _prLists[state] = list;
            Log.Write($"git: {Name(repo)} {list.Count} {state} pull requests read in {started.ElapsedMilliseconds} ms");
            if (state == "open") { ShowBranchPrs(); ShowIssueBar(); } // an issue's thread finds its PR, and its review
            if (state == PrStateNow) ArrangePrs();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _prRead.Remove(state);
            Log.Write($"git: {Name(repo)} pull requests: {First(ex.Message)}");
            if (repo == _prsRepo && state == PrStateNow && !_prLists.ContainsKey(state))
                ShowPrEmpty("Couldn't read the pull requests: " + First(ex.Message));
        }
        finally
        {
            if (load == _prLoad) ShowPrSkeleton(false);
        }
    }

    /// <summary>The other repositories' lists in a linked project, by state, as last read. UI thread only.</summary>
    private static readonly Dictionary<(string Repo, string State), IReadOnlyList<PrDetails>> _sidePrs = [];
    private static readonly Dictionary<(string Repo, string State), DateTimeOffset> _sidePrRead = [];
    private string? _prsLink;

    /// <summary>Reads the other repositories' pull requests, each on its own: one that fails (not on GitHub) is left out.</summary>
    private async Task LoadSidePrsAsync(string state, bool force)
    {
        if (_link is not { } link) return;
        await Task.WhenAll(link.Repos.Where(r => r != _prsRepo).ToList().Select(async repo =>
        {
            if (!force && _sidePrRead.TryGetValue((repo, state), out var at) && DateTimeOffset.Now - at < PrsLately) return;
            _sidePrRead[(repo, state)] = DateTimeOffset.Now;
            try
            {
                var filter = new PrFilter(State: state);
                _sidePrs[(repo, state)] = (await Task.Run(() => _prs.ReadAsync(repo, [filter], CancellationToken.None))).Lists[PrBatch.Asked(filter)];
                if (_link?.Id == link.Id && (state == PrStateNow || state == "open")) ArrangePrs();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git linked: {Name(repo)} pull requests: {First(ex.Message)}"); }
        }));
    }

    /// <summary>The linked project was opened or left: the list is all its repositories', or this one's again.</summary>
    private void ShowLinkPrs()
    {
        if (_prsLink == _link?.Id) return;
        _prsLink = _link?.Id;
        ArrangePrs();
        _ = LoadSidePrsAsync("open", force: false);
    }

    /// <summary>A state's pull requests: the repository's, in a linked project every repository's; null when none is read yet.</summary>
    private IReadOnlyList<PrDetails>? PrsOf(string state)
    {
        var own = _prLists.GetValueOrDefault(state);
        if (_link is not { } link) return own;
        var side = link.Repos.Where(r => r != _prsRepo).Select(r => _sidePrs.GetValueOrDefault((r, state))).OfType<IReadOnlyList<PrDetails>>().ToList();
        return side.Count == 0 ? own : side.SelectMany(l => l).Concat(own ?? []).ToList();
    }

    private void ShowPrSkeleton(bool on) => _prSkeleton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    private void ShowPrEmpty(string? text)
    {
        _prEmpty.Text = text ?? "";
        _prEmpty.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The open pull request a branch is the head of, if any.</summary>
    private PrDetails? OpenPrOf(string branch) =>
        _prLists.GetValueOrDefault("open")?.FirstOrDefault(x => x.Pr.Head.Equals(branch, StringComparison.Ordinal));

    /// <summary>
    /// The state's list through the filters (author, into, search), newest activity first; its rows are kept ones
    /// re-arranged, and only a new or changed pull request builds a row.
    /// </summary>
    private void ArrangePrs()
    {
        using var _ui = UiWatch.Doing("git pull request list");
        var state = PrStateNow;
        if (PrsOf(state) is not { } all)
        {
            foreach (var row in _prList.Children.ToList()) _prList.Children.Remove(row);
            ShowPrEmpty(null);
            ShowPrChoices([]);
            return;
        }
        ShowPrSkeleton(false);
        if (state == "open") _tabs.SetLabel(1, all.Count > 0 ? $"PRs  {all.Count}" : "PRs");
        else if (PrsOf("open") is { Count: > 0 } waiting) _tabs.SetLabel(1, $"PRs  {waiting.Count}");
        for (var i = 0; i < PrStates.Length; i++)
            _prState.SetLabel(i, PrsOf(PrStates[i]) is { } l && (i == 0 || l.Count < 40) ? $"{Cap(PrStates[i])}  {l.Count}" : Cap(PrStates[i]));
        ShowPrChoices(all);
        var text = _prSearch.Text.Trim();
        var shown = all
            .Where(x => _prAuthorPick is null || (_prAuthorPick == "@me" ? x.Pr.Author.Equals(Me(), StringComparison.OrdinalIgnoreCase) : x.Pr.Author.Equals(_prAuthorPick, StringComparison.OrdinalIgnoreCase)))
            .Where(x => _prIntoPick.Length == 0 || x.Pr.Base == _prIntoPick)
            .Where(x => text.Length == 0 || x.Pr.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || x.Pr.Head.Contains(text, StringComparison.OrdinalIgnoreCase)
                || x.Pr.Base.Contains(text, StringComparison.OrdinalIgnoreCase) || ("#" + x.Pr.Number).Contains(text, StringComparison.Ordinal))
            .OrderByDescending(x => x.UpdatedAt)
            .ToList();
        var now = DateTimeOffset.Now;
        var rows = new List<Border>(shown.Count);
        foreach (var pr in shown)
        {
            var face = Face(pr, now);
            if (!_prRows.TryGetValue((pr.Repo, pr.Pr.Number), out var kept) || kept.Face != face)
            {
                var old = kept.Row;
                var (row, mark) = BuildPrRow(pr, now);
                if (old is not null && _prList.Children.IndexOf(old) is var at and >= 0) _prList.Children[at] = row;
                _prRows[(pr.Repo, pr.Pr.Number)] = kept = (face, row, mark);
            }
            kept.Mark.Visibility = _prShown is { } on && on.Pr.Number == pr.Pr.Number && on.Repo == pr.Repo ? Visibility.Visible : Visibility.Collapsed;
            rows.Add(kept.Row);
        }
        var keep = rows.ToHashSet();
        foreach (var gone in _prList.Children.OfType<Border>().Where(r => !keep.Contains(r)).ToList()) _prList.Children.Remove(gone);
        for (var i = 0; i < rows.Count; i++)
        {
            if (_prList.Children.IndexOf(rows[i]) == i) continue;
            _prList.Children.Remove(rows[i]);
            _prList.Children.Insert(i, rows[i]);
        }
        ShowPrEmpty(rows.Count > 0 ? null
            : all.Count == 0 ? $"No {state} pull requests in {_link?.Name ?? Name(_prsRepo)}."
            : "No pull request matches these filters.");
    }

    private static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>What a row shows: the same face again keeps the row as it is.</summary>
    private string Face(PrDetails pr, DateTimeOffset now) =>
        string.Join('|', _link is null ? "" : pr.Repo, pr.Pr.Title, pr.Pr.Head, pr.Pr.Base, pr.Pr.Author, pr.Pr.Draft, pr.State, pr.Mergeable, pr.ReviewDecision, pr.Comments,
            string.Join(',', pr.Reviewers.Select(r => r.State)), Ago(pr.UpdatedAt, now));

    /// <summary>The GitHub login gh is signed in as ("" until known), asked once: Author's "Me".</summary>
    private static string _ghLogin = "";
    private static Task? _ghLoginRead;

    private static string Me() => _ghLogin;

    private static void ReadLogin(string repo) => _ghLoginRead ??= Task.Run(async () =>
    {
        try { _ghLogin = (await new ProcessGitRunner("gh").RunAsync(repo, ["api", "user", "--jq", ".login"], CancellationToken.None)).Trim(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write("git: gh login: " + First(ex.Message)); }
    });

    /// <summary>Author and Into choices: the people and target branches of the state's list, plus the ones picked.</summary>
    private void ShowPrChoices(IReadOnlyList<PrDetails> all)
    {
        // The same list and picks as last time: the pickers already show them (search typing lands here each key).
        var key = (all, _prAuthorPick, _prIntoPick, Me());
        if (_choicesOf is { } last && ReferenceEquals(last.All, all) && last.Author == _prAuthorPick && last.Into == _prIntoPick && last.Me == key.Item4) return;
        _choicesOf = key;
        var people = all.Select(x => x.Pr.Author).Append(_prAuthorPick ?? "").Where(l => l.Length > 0 && l != "@me")
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).Select(l => new TeamMember(l, l)).ToList();
        IReadOnlyList<(string, string)> me = Me().Length > 0 ? [("@me", "Me")] : [];
        _prAuthor.Set(me, people, _prAuthorPick ?? "");
        var bases = all.Select(x => x.Pr.Base).Append(_prIntoPick).Where(b => b.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(b => b, StringComparer.Ordinal);
        _prInto.Set([new SearchPicker.Choice("", "Any branch"), .. bases.Select(b => new SearchPicker.Choice(b, b))], _prIntoPick);
    }

    // ---- A row: state, title, #, into <- from, author, status -------------------------------------------------------

    private (Border Row, Grid Mark) BuildPrRow(PrDetails pr, DateTimeOffset now)
    {
        var p = P;
        var mark = PickedMark();
        var icon = StateIcon(pr);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        var title = new TextBlock { Text = pr.Pr.Title, FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.B(p.Text1) };
        var titleLine = new Grid { ColumnSpacing = 6 };
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleLine.Children.Add(title);
        if (pr.Comments > 0)
        {
            var comments = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE90A", FontSize = 11, Foreground = Theme.B(p.Text3) },
                    new TextBlock { Text = pr.Comments.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = 11, Foreground = Theme.B(p.Text3) },
                },
            };
            Grid.SetColumn(comments, 1);
            titleLine.Children.Add(comments);
        }
        // Where it goes first: the target branch (coloured as Crew colours main, uat...), then the branch it comes from.
        var head = MergeDialog.Pill(pr.Pr.Head, Theme.B(p.Card2), Theme.B(p.Text2), caps: false);
        ((TextBlock)head.Child).FontFamily = new FontFamily("Cascadia Mono, Consolas");
        head.HorizontalAlignment = HorizontalAlignment.Stretch;
        var where = new Grid { ColumnSpacing = 5 };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            where.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var number = new TextBlock { Text = "#" + pr.Pr.Number, FontSize = 11.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var into = MergeDialog.BranchPill(pr.Pr.Base, pr.Pr.Base);
        into.MaxWidth = 150; // a long target ends in "…" and leaves room for the branch it comes from
        var arrow = new FontIcon { Glyph = "\uE72B", FontSize = 10, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(into, 1);
        Grid.SetColumn(arrow, 2);
        Grid.SetColumn(head, 3);
        where.Children.Add(number);
        where.Children.Add(into);
        where.Children.Add(arrow);
        where.Children.Add(head);
        // The words give way, never the status.
        var meta = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var when = pr.State.Equals("MERGED", StringComparison.OrdinalIgnoreCase) ? "merged " + Ago(pr.UpdatedAt, now)
            : pr.State.Equals("CLOSED", StringComparison.OrdinalIgnoreCase) ? "closed " + Ago(pr.UpdatedAt, now) : Ago(pr.UpdatedAt, now);
        meta.Children.Add(new TextBlock { Text = (_link is null ? "" : Name(pr.Repo) + " · ") + $"{pr.Pr.Author} · {when}", FontSize = 11.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        if (StatusPill(pr) is { } status) { Grid.SetColumn(status, 1); meta.Children.Add(status); }
        var text = new StackPanel { Spacing = 4, Children = { titleLine, where, meta } };
        var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 9, 10, 9) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        var card = new Border { CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card, 0), Child = new Grid { Children = { mark, grid } } };
        var number_ = pr.Pr.Number;
        var row = Pressable(card, () => ShowPrByNumber(pr.Repo, number_));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"Pull request #{pr.Pr.Number} {pr.Pr.Title}");
        var menu = new MenuFlyout();
        // Filled as it opens, from the pull request as last read (its state may have changed since the row was built).
        menu.Opening += (_, _) => FillPrMenu(menu, row, AllPrs().FirstOrDefault(x => x.Pr.Number == number_ && x.Repo == pr.Repo) ?? pr);
        row.ContextFlyout = menu;
        return (row, mark);
    }

    /// <summary>
    /// A pull request row's menu: open it here or in Pull Requests, the shared links, switch to its branch, merge it
    /// when GitHub would, your review, Close (MergeDialog's shared items), Refresh.
    /// </summary>
    private void FillPrMenu(MenuFlyout menu, FrameworkElement row, PrDetails pr)
    {
        menu.Items.Clear();
        var number = pr.Pr.Number;
        var repo = pr.Repo;
        menu.Items.Add(MenuItem("Open", "\uE8A0", () => ShowPrByNumber(repo, number)));
        menu.Items.Add(MenuItem("Open in Pull Requests", "\uE8A7", () => _openPr(repo, number)));
        foreach (var item in MergeDialog.PrLinks(pr, row)) menu.Items.Add(item);
        var isOpen = pr.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase);
        var head = pr.Pr.Head;
        var side = repo == _prsRepo ? null : _parts.GetValueOrDefault(repo); // another repository of the linked project
        var current = side?.Current ?? _current;
        var local = (side?.Branches ?? _branches).Any(b => b.Name == head);
        var remote = (side?.Remotes ?? _remotes).Any(r => r.Branch == head);
        if (isOpen && head != current && (local || remote))
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Switch to " + MenuName(head), "\uE8AB", async () =>
            {
                if (side is not null) await SwitchLinkAsync(head, only: repo);
                else if (_branches.Any(b => b.Name == head)) await SwitchAsync(head);
                else if (_remotes.FirstOrDefault(r => r.Branch == head) is { } r) await CheckOutAsync(r.Name);
            }));
        }
        if (isOpen)
        {
            // Merge: the merge box with the method picked last (a project command runs from the Merge button only).
            var method = _host.Settings.MergeMethod is "merge" or "squash" or "rebase" ? _host.Settings.MergeMethod : "squash";
            var merge = MenuItem("Merge\u2026", "\uE8C8", () => MergeDialog.Show(row, [pr], method, merged => { ClosePrView(); _ = LoadPrsAsync("open", force: true); }),
                enabled: pr.CanMerge);
            if (!(head != current && (local || remote))) menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(merge);
        }
        foreach (var item in MergeDialog.PrActions(pr, row, closed => { if (_prShown is { } on && on.Pr.Number == number && on.Repo == repo) ClosePrView(); _ = LoadPrsAsync("open", force: true); }))
            menu.Items.Add(item);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Refresh", "\uE72C", () => _ = LoadPrsAsync(force: true)));
    }

    /// <summary>
    /// The PR's state as GitHub draws it: open green, draft grey, merged in the review colour, closed red. A PathIcon
    /// draws its 16-unit shape unscaled (cut off when smaller), so the icon is sized by a Viewbox around it.
    /// </summary>
    private static FrameworkElement StateIcon(PrDetails pr, double size = 16)
    {
        var p = P;
        var state = pr.State.ToUpperInvariant();
        var (merged, colour) = state switch
        {
            "MERGED" => (true, p.ReviewText),
            "CLOSED" => (false, p.CriticalText),
            _ => (false, pr.Pr.Draft ? p.Text3 : p.SuccessText),
        };
        try
        {
            var path = new PathIcon { Data = merged ? MergeDialog.MergeGeometry() : PrGeometry(), Width = 16, Height = 16, Foreground = Theme.B(colour) };
            return new Viewbox { Width = size, Height = size, Child = path, VerticalAlignment = VerticalAlignment.Center };
        }
        catch (Exception ex)
        {
            Log.Error("git pull request icon", ex);
            return new FontIcon { Glyph = "\uE8AB", FontSize = size - 2, Foreground = Theme.B(colour) };
        }
    }

    /// <summary>git-pull-request (Octicons, 16x16).</summary>
    private static Geometry PrGeometry() =>
        (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry),
            "M1.5 3.25a2.25 2.25 0 1 1 3 2.122v5.256a2.251 2.251 0 1 1-1.5 0V5.372A2.25 2.25 0 0 1 1.5 3.25Zm5.677-.177L9.573.677A.25.25 0 0 1 10 .854V2.5h1A2.5 2.5 0 0 1 13.5 5v5.628a2.251 2.251 0 1 1-1.5 0V5a1 1 0 0 0-1-1h-1v1.646a.25.25 0 0 1-.427.177L7.177 3.427a.25.25 0 0 1 0-.354ZM3.75 2.5a.75.75 0 1 0 0 1.5.75.75 0 0 0 0-1.5Zm0 9.5a.75.75 0 1 0 0 1.5.75.75 0 0 0 0-1.5Zm8.25.75a.75.75 0 1 0 1.5 0 .75.75 0 0 0-1.5 0Z");

    /// <summary>
    /// An open PR's one status, in the merge button's words (<see cref="PrDetails.MergeBlocker"/>): Conflicts, Draft,
    /// Changes requested, Needs approval, Checking…, or Ready when nothing blocks it. Merged and closed ones have none.
    /// </summary>
    private static Border? StatusPill(PrDetails pr)
    {
        if (!pr.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase)) return null;
        var p = P;
        if (pr.MergeBlocker is not { } blocker)
            return MergeDialog.Pill(pr.ReviewDecision == "APPROVED" ? "Approved" : "Ready", Theme.Soft(p.Success), Theme.B(Theme.TextOn(p.Success)), caps: false);
        // The author pushed after changes were asked for (or asked again): a reviewer's turn (design R4).
        if (pr.Reviewers.Any(r => r.State == PrReviewState.ReviewAgain) && PrDetails.BlockerLabel(blocker) == "Changes requested")
            return MergeDialog.Pill("Review again", Theme.Soft(p.Warning), Theme.B(Theme.TextOn(p.Warning)), caps: false);
        var label = PrDetails.BlockerLabel(blocker);
        var hex = label switch
        {
            "Conflicts" => p.Critical,
            "Changes requested" => p.Warning,
            "Needs approval" => p.Warning,
            _ => null,
        };
        return hex is null ? MergeDialog.Pill(label, Theme.B(p.Card2), Theme.B(p.Text2), caps: false)
            : MergeDialog.Pill(label, Theme.Soft(hex), Theme.B(Theme.TextOn(hex)), caps: false);
    }

    // ---- The picked pull request, in the middle -------------------------------------------------------------------------

    /// <summary>Every pull request read, of every state.</summary>
    private IEnumerable<PrDetails> AllPrs() => PrStates.SelectMany(s => PrsOf(s) ?? []);

    private void ShowPrByNumber(string repo, int number)
    {
        var pr = AllPrs().FirstOrDefault(x => x.Pr.Number == number && x.Repo == repo);
        if (pr is not null) ShowPrView(pr);
    }

    /// <summary>The pull request over the middle column: the shared DiffPage (its files, comments, conflicts, Merge).</summary>
    private void ShowPrView(PrDetails pr)
    {
        using var _ui = UiWatch.Doing("git pull request open");
        CloseWorkDiff();
        if (_prShown is { } shown && shown.Pr.Number == pr.Pr.Number && shown.Repo == pr.Repo && _prView.Visibility == Visibility.Visible) return;
        _prShown = pr;
        _prView.Children.Clear();
        var number = (pr.Repo, pr.Pr.Number);
        // Closed (its X, or after a merge or close there): the list is read again, so the row shows what happened.
        var page = new DiffPage(pr, close: () => { ClosePrView(); _ = LoadPrsAsync(force: true); if (PrStateNow != "open") _ = LoadPrsAsync("open", force: true); },
            fullScreen: WidenPrView);
        _prView.Children.Add(page.Root);
        _prView.Visibility = Visibility.Visible;
        foreach (var (n, kept) in _prRows) kept.Mark.Visibility = n == number ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The pull request's ⤢: it takes the whole page (the branches and Ask Claude step aside), or gives it back.</summary>
    private void WidenPrView(bool wide)
    {
        _prWide = wide;
        Grid.SetColumn(_middle, wide ? 0 : 1);
        Grid.SetColumnSpan(_middle, wide ? 3 : 1);
        _leftRoot.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        _aiHolder.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        if (_leftGrip is not null) _leftGrip.Visibility = wide ? Visibility.Collapsed : _leftPanel.Visibility;
        if (_aiGrip is not null) _aiGrip.Visibility = wide || _aiFolded || _aiWide ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool _prWide;

    private void ClosePrView()
    {
        if (_prWide) WidenPrView(false);
        _prShown = null;
        _prView.Children.Clear();
        _prView.Visibility = Visibility.Collapsed;
        foreach (var kept in _prRows.Values) kept.Mark.Visibility = Visibility.Collapsed;
    }

    /// <summary>A branch's open PR in the Pull requests tab (its line on the row, View PR).</summary>
    private void ShowPrOfBranch(PrDetails pr)
    {
        _prState.Select(0);
        _tabs.Select(1);
        ShowLeft();
        ShowPrView(pr);
    }

    // ---- The branches' side: a line on the row, View PR in the header ------------------------------------------------

    private void ShowBranchPrs()
    {
        foreach (var (name, row) in _branchRows) ShowRowPr(row, name);
        if (_selBranch is { } b) ShowPrButton(b);
    }

    /// <summary>"#921 into dev", with its status, under the branch's last commit; hidden with no open PR.</summary>
    private void ShowRowPr(BranchRow row, string name)
    {
        var pr = OpenPrOf(name);
        var face = pr is null ? "" : Face(pr, DateTimeOffset.MinValue);
        if ((string?)row.PrLine.Tag == face) return;
        row.PrLine.Tag = face;
        row.PrLine.Children.Clear();
        row.PrLine.Visibility = pr is null ? Visibility.Collapsed : Visibility.Visible;
        if (pr is null) return;
        var icon = StateIcon(pr, 12);
        row.PrLine.Children.Add(icon);
        row.PrLine.Children.Add(new TextBlock { Text = $"#{pr.Pr.Number} into", FontSize = 11.5, Foreground = Theme.B(P.Text2), VerticalAlignment = VerticalAlignment.Center });
        row.PrLine.Children.Add(MergeDialog.BranchPill(pr.Pr.Base, pr.Pr.Base));
        if (pr.MergeBlocker is { } blocker && StatusPill(pr) is { } status && PrDetails.BlockerLabel(blocker) is "Conflicts" or "Changes requested" or "Draft") row.PrLine.Children.Add(status);
    }

    /// <summary>A review sent from any menu: this repo's pull requests are read again (its pill and status follow).</summary>
    private void PrReviewed(string repo, int number)
    {
        if (!string.Equals(repo, _prsRepo, StringComparison.OrdinalIgnoreCase) && _link?.Has(repo) != true) return;
        _root.DispatcherQueue.TryEnqueue(() => _ = LoadPrsAsync("open", force: true));
    }

    /// <summary>The stashes' flyout, under Stashes at the top.</summary>
    private void ShowStashMenu() => _stashFlyout.ShowAt(_stashMenu);

    /// <summary>The header's Create PR becomes View PR when the branch has an open one.</summary>
    private void ShowPrButton(string branch)
    {
        if (_createPr.Visibility != Visibility.Visible && OpenPrOf(branch) is null) return;
        var has = OpenPrOf(branch) is not null;
        if (has) _createPr.Visibility = Visibility.Visible;
        Relabel(_createPr, "", has ? "View PR" : "Create PR");
    }

    /// <summary>The header's button: the branch's open PR when it has one, else the Create PR box.</summary>
    private void CreateOrViewPr(string branch)
    {
        if (OpenPrOf(branch) is { } pr) ShowPrOfBranch(pr);
        else CreatePr(_createPr, branch);
    }
}
