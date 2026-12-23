using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The issue page's tabs and cards: Overview (plan card, description, sub-tasks, details, git, history, comments),
/// Assign, Comments, Git and History. The same cards in the side panel (one column) and the full page (two columns
/// that stack below 760 px).
/// </summary>
public sealed partial class IssuePage
{
    private static Palette P => Theme.Current;

    // ---------------------------------------------------------------- Tabs

    /// <summary>Label positions in the side panel's tabs (and where Overview keeps its comment box).</summary>
    private const int TabOverview = 0, TabComments = 2, TabGit = 3, TabHistory = 4;
    private Segments? _tabs;
    private ScrollViewer? _viewer;
    /// <summary>The page's content (the scrolling area's child): the skeleton, then the issue's cards.</summary>
    private readonly Grid _view = new();
    /// <summary>Where the comment box goes (the comments card of the last draw).</summary>
    private readonly Dictionary<int, Panel> _composerSlots = [];
    /// <summary>What the page shows, and whether history, moves and git are still on their way.</summary>
    private IssueContext? _drawn;
    private bool _drawnPartial;

    /// <summary>The cards the side panel's tabs jump to (null until drawn).</summary>
    private FrameworkElement? _secDetails, _secComments, _secGit, _secHistory;

    /// <summary>
    /// The side panel's tabs: each scrolls the one column to its card, and the highlight follows the scroll (the
    /// shared section tabs). Labels only, so "Comments (12)" isn't cut short in the narrow panel.
    /// </summary>
    private Segments Tabs(ScrollViewer viewer, Thickness margin) =>
        _tabs = SectionSegments(viewer, _view,
        [
            ("", "Overview", () => _view),
            ("", "Details", () => _secDetails),
            ("", "Comments", () => _secComments),
            ("", "Git", () => _secGit),
            ("", "History", () => _secHistory),
        ], margin);

    /// <summary>Draws the issue's cards in place of the skeleton or the last draw.</summary>
    private void ShowOverview()
    {
        if (_drawn is not { } ctx) return; // still the skeleton
        var content = Overview(ctx, _drawnPartial);
        _view.Children.Clear();
        _view.Children.Add(content);
        if (_composerSlots.TryGetValue(TabOverview, out var slot)) AddComposer(slot);
    }

    private static FrameworkElement Loading() => Card(new StackPanel { Spacing = 12, Children = { Bone(90, 14, 4), SkeletonLines(3) } });

    private static FrameworkElement Skeleton()
    {
        var s = new StackPanel { Spacing = 16 };
        foreach (var lines in new[] { 5, 4, 3 })
            s.Children.Add(Card(new StackPanel { Spacing = 12, Children = { Bone(120, 14, 4), SkeletonLines(lines) } }));
        return s;
    }

    /// <param name="partial">Only the issue itself is known yet: Git and History show as skeletons until they arrive.</param>
    private void RenderFacts(IssueContext ctx, bool partial = false)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var i = ctx.Issue;
        _drawnStatus = i.Status;
        _redraws.Drop(); // this is the redraw a closed dropdown would have run
        _title.Text = i.Summary;
        // The one hover hint the lead asked for: long titles are cut with "…", so hovering shows the whole title.
        Hint(_title, i.Summary);
        TitleChanged?.Invoke(i.Summary);
        WirePriority();
        WireType();
        WireParent();
        _currentPriority = i.Priority;
        _currentParent = i.Parent?.Key ?? "";
        _parentPicker.For(i.Summary + "\n" + i.Description, i.Key, i.Parent);
        // Auto: Jeff picks the epic this issue belongs under.
        _parentPicker.Picker.Auto = _host.AutoAssigner.ForParent(() => new Crew.Core.Ai.AutoAssign.Issue(i.Key, i.Summary, i.Description, i.Type));
        if (!partial) _ = _parentPicker.LoadAsync(); // for the Suggested parent, ready before a click
        _typeIcon.Glyph = Glyphs.Type(i.Type ?? "task");

        _drawn = ctx;
        _drawnPartial = partial;
        _secDetails = _secComments = _secGit = _secHistory = null;
        _composerSlots.Clear();
        _commentRows.Clear();
        _subtaskSlots.Clear();
        _linkPills.Clear();
        _statusTile = null;
        _priorityTile = null;
        _typeTile = null;
        _assigneeTile = null;
        _rolesCount = null;
        _parentSlot = null;

        if (_tabs is { } tabs)
        {
            tabs.SetLabel(TabComments, i.CommentTotal > 0 ? $"Comments ({i.CommentTotal})" : "Comments");
            tabs.SetLabel(TabGit, GitLabel(ctx.Git));
            tabs.SetLabel(TabHistory, partial ? "History" : HistoryItems(ctx) is { Count: > 0 } h ? $"History ({h.Count})" : "History");
        }
        ShowOverview();
        ShowFocusedComment();
        Log.Write($"timing: issue {_key} drew in {started.ElapsedMilliseconds} ms{(partial ? " (partial)" : "")}");
    }

    /// <summary>The comments drawn now, by Jira comment id (each in its frame).</summary>
    private readonly Dictionary<string, Border> _commentRows = [];

    /// <summary>Your comment being edited in the comment box (it's tinted until saved or cancelled).</summary>
    private readonly CommentEdit _commentEdit = new();
    private string? _tintedComment;

    /// <summary>The comment being edited gets the tint; the one before goes back.</summary>
    private void TintEditedComment()
    {
        if (_tintedComment is { } was && _commentRows.TryGetValue(was, out var old)) old.Background = Theme.B(P.Card, 0);
        _tintedComment = _commentEdit.Id;
        if (_tintedComment is { } now && _commentRows.TryGetValue(now, out var row)) row.Background = Theme.Soft(P.Accent);
    }
    /// <summary>The comment to scroll to once it's drawn, and how many more draws to wait for it.</summary>
    private string? _focusComment;
    private int _focusDraws;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _focusTimer;

    /// <summary>
    /// Scrolls to a comment and tints it for a moment (an Activity quote pill). If it isn't drawn yet (the page is
    /// still loading, or its copy is older than the comment), the next draws try again; failing that, the comments card.
    /// </summary>
    public void FocusComment(string commentId)
    {
        _focusComment = commentId;
        _focusDraws = 3;
        ShowFocusedComment();
        if (_focusComment is not null && _drawn is not null) Refresh(); // an open page from before the comment: load it
    }

    private void ShowFocusedComment()
    {
        if (_focusComment is not { } id || _drawn is null) return;
        var found = _commentRows.TryGetValue(id, out var row);
        if (!found && --_focusDraws > 0) return; // a later draw may have it
        _focusComment = null;
        if (((FrameworkElement?)row ?? _secComments) is not { } target) return;
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        // After layout: the new draw has no size yet.
        queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            target.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.3 });
            if (row is null) return;
            row.Background = Theme.Soft(P.Accent);
            _focusTimer?.Stop();
            var timer = _focusTimer = queue.CreateTimer(); // kept in a field: a timer nothing holds can be collected
            timer.Interval = TimeSpan.FromSeconds(2.5);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => row.Background = Theme.B(P.Card, 0);
            timer.Start();
        });
    }

    /// <summary>Overview: everything at a glance. Full page: two columns (7:3), stacked below 1040 px. Side panel: one column.</summary>
    private FrameworkElement Overview(IssueContext ctx, bool partial)
    {
        var i = ctx.Issue;
        var placed = AttachmentPlacement.Of(i); // which attachment shows where (see AttachmentPlacement)
        var desc = _descSlot = new Border { Child = DescriptionCard(i, placed) };
        var comments = CommentsCard(i, placed, TabOverview);
        var details = DetailsCard(ctx);
        var git = GitSection(ctx, partial, mini: _panel);
        var history = partial ? Loading() : HistoryCard(ctx);
        _secDetails = details;
        _secComments = comments;
        _secGit = git;
        _secHistory = history;

        if (_panel)
        {
            var column = new StackPanel { Spacing = 16 };
            foreach (var e in new UIElement?[] { PlanCard(), desc, details, git, history, comments })
                if (e is not null) column.Children.Add(e);
            return column;
        }

        // The AI's cards are made once and moved into each draw (an element has one place): its suggested actions right
        // under the description, its summary in the right column under Details.
        // The Plan card sits over the description only (the right column starts with Details beside it).
        var left = new StackPanel { Spacing = 16, VerticalAlignment = VerticalAlignment.Top };
        left.Children.Add(PlanCard());
        left.Children.Add(desc);
        if (_suggestedCard is null)
        {
            _suggestedCard = Card(new StackPanel { Spacing = 10, Children = { DescriptionView.Caps("Suggested actions", P.Text2), _suggested } });
            // Settings → Relay → AI suggested actions: an open tab follows it when shown again.
            _suggestedCard.Loaded += (_, _) => ShowSuggestedCard();
        }
        ShowSuggestedCard();
        Put(_suggestedCard, left);
        left.Children.Add(comments);
        var right = new StackPanel { Spacing = 16, VerticalAlignment = VerticalAlignment.Top };
        right.Children.Add(details);
        Put(_aiCard ??= Card(new StackPanel { Spacing = 10, Children = { DescriptionView.Caps("AI summary", P.Text2), _ai } }), right);
        foreach (var e in new UIElement?[] { git, history })
            if (e is not null) right.Children.Add(e);
        return Columns(left, right);
    }

    private Border? _aiCard, _suggestedCard;

    private void ShowSuggestedCard()
    {
        if (_suggestedCard is not null)
            _suggestedCard.Visibility = _host.Settings.AiSuggestedActions ? Visibility.Visible : Visibility.Collapsed;
    }
    private readonly Dictionary<UIElement, Panel> _homes = [];

    /// <summary>Moves a kept element into <paramref name="into"/>, out of the panel it was in (WinUI's Parent isn't reliable once that panel left the page).</summary>
    private void Put(UIElement e, Panel into)
    {
        if (_homes.TryGetValue(e, out var old)) old.Children.Remove(e);
        into.Children.Add(e);
        _homes[e] = into;
    }

    /// <summary>Two columns, 7:3; the right one goes under the left below 1040 px (at 30% it would be too narrow for Details).</summary>
    private static Grid Columns(FrameworkElement left, FrameworkElement right)
    {
        var g = new Grid { ColumnSpacing = 16, RowSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(right, 1);
        g.Children.Add(left);
        g.Children.Add(right);
        bool? stacked = null;
        g.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 1040;
            if (stacked == narrow) return;
            stacked = narrow;
            Grid.SetColumn(right, narrow ? 0 : 1);
            Grid.SetRow(right, narrow ? 1 : 0);
            g.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(3, GridUnitType.Star);
            g.ColumnSpacing = narrow ? 0 : 16;
        };
        return g;
    }

    /// <summary>A card's header: a small caps title with a muted note beside it, and buttons on the right.</summary>
    private static Grid Head(string title, string? note = null, params UIElement[] buttons)
    {
        var g = new Grid { ColumnSpacing = 8, MinHeight = 28 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { DescriptionView.Caps(title, P.Text2) } };
        if (note is { Length: > 0 }) left.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = Theme.B(P.Text3), VerticalAlignment = VerticalAlignment.Center });
        g.Children.Add(left);
        if (buttons.Length > 0)
        {
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            foreach (var b in buttons) right.Children.Add(b);
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
        }
        return g;
    }

    private static Border Divider() => new() { Height = 1, Background = Theme.B(P.Border) };

    // ---------------------------------------------------------------- Plan card

    /// <summary>"Plan this task with Claude": Ask Claude plans it read only in the Git tab, on the issue's branch (see PlanButton).</summary>
    private UIElement PlanCard()
    {
        var plan = PlanButton();
        plan.HorizontalAlignment = HorizontalAlignment.Right;
        plan.VerticalAlignment = VerticalAlignment.Center;
        plan.Padding = new Thickness(12, 6, 14, 6); // compact: the card is one slim row
        var icon = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(6),
            Background = Theme.Soft(P.Accent),
            VerticalAlignment = VerticalAlignment.Center,
            Child = ClaudeMark(14),
        };
        var words = new StackPanel
        {
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Plan this task with Claude", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(P.Text1), TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = "Claude plans before any code.", FontSize = 12, Foreground = Theme.B(P.Text2), TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        var g = new Grid { ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1);
        Grid.SetColumn(plan, 3);
        g.Children.Add(icon);
        g.Children.Add(words);
        g.Children.Add(plan);
        // A thread already works on the issue (its Start plan, then its steps to a pull request): one click back to it.
        if (_host.Settings.GitUi && _host.GitThreads.ForIssue(_host.Settings.GitRepos(), _key) is { } linked)
        {
            var open = CrewButton("\uE8BD", "Open thread");
            open.VerticalAlignment = VerticalAlignment.Center;
            open.Click += (_, _) =>
            {
                if (App.OpenGitThread(linked.Repo, linked.Thread.Id)) { if (_panel) _back(); }
                else WindowHelpers.Toast(open, "The Git tab can't show that repo now: check Settings → Git.", error: true);
            };
            Grid.SetColumn(open, 2);
            g.Children.Add(open);
        }
        var card = Card(g);
        card.BorderBrush = Theme.B(P.Accent, 0x66);
        card.Padding = new Thickness(12, 8, 10, 8);
        return card;
    }

    // ---------------------------------------------------------------- Description

    private Border? _descSlot;

    /// <summary>"N Crew blocks" beside the Description title.</summary>
    private static Border CountBadge(string text) => new()
    {
        Background = Theme.Soft(P.Accent),
        CornerRadius = new CornerRadius(9),
        Padding = new Thickness(8, 1, 8, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(P.AccentText) },
    };

    /// <summary>Long content cut to <paramref name="max"/> px with Show all / Show less under it (<see cref="ShowMore"/>).</summary>
    private static FrameworkElement Clamp(FrameworkElement content, double max)
    {
        var box = new Grid { MaxHeight = max };
        box.Children.Add(content);
        box.SizeChanged += (_, e) => box.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        var more = new ShowMore(box, "Show all");
        content.SizeChanged += (_, e) => more.Long = e.NewSize.Height > max + 1;
        more.Toggled += open => box.MaxHeight = open ? double.PositiveInfinity : max;
        return new StackPanel { Spacing = 6, Children = { box, more.Button } };
    }

    private readonly Dictionary<string, string?> _linkStatus = new(StringComparer.OrdinalIgnoreCase); // null = not found
    private readonly Dictionary<string, List<Border>> _linkPills = new(StringComparer.OrdinalIgnoreCase);
    private bool _linkFetchQueued;

    /// <summary>A linked issue's status pill: filled now if known, else when Jira answers.</summary>
    private Border LinkPill(string key)
    {
        var pill = WindowHelpers.StatusPill(null); // hidden until its status is known
        if (!_linkPills.TryGetValue(key, out var list)) _linkPills[key] = list = [];
        list.Add(pill);
        if (_linkStatus.TryGetValue(key, out var status)) WindowHelpers.PaintStatusPill(pill, status);
        else if (!_linkFetchQueued)
        {
            _linkFetchQueued = true;
            Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = FillLinksAsync());
        }
        return pill;
    }

    private async Task FillLinksAsync()
    {
        _linkFetchQueued = false;
        var want = _linkPills.Keys.Where(k => !_linkStatus.ContainsKey(k)).ToList();
        if (want.Count == 0) return;
        try
        {
            var found = await _host.IssuesAsync(want, CancellationToken.None);
            foreach (var k in want) _linkStatus[k] = found.FirstOrDefault(f => f.Key.Equals(k, StringComparison.OrdinalIgnoreCase))?.Status;
        }
        catch (Exception ex) { Log.Write("linked issues: " + ex.Message); return; }
        foreach (var (k, pills) in _linkPills)
            if (_linkStatus.TryGetValue(k, out var s))
                foreach (var p in pills) WindowHelpers.PaintStatusPill(p, s);
    }

    // ---------------------------------------------------------------- Sub-tasks

    /// <summary>The issue's sub-tasks (null while they load) and the cards showing them.</summary>
    private IReadOnlyList<JiraIssue>? _subtasks;
    private string? _subtasksError;
    private string? _subtasksStamp;
    private readonly List<Border> _subtaskSlots = [];

    private async Task LoadSubtasksAsync()
    {
        string? error = null;
        IReadOnlyList<JiraIssue> found;
        try { found = await _host.SubtasksAsync(_key, CancellationToken.None); }
        catch (Exception ex) { found = _subtasks ?? []; error = "Couldn't read the sub-tasks: " + (ex is JiraException je ? je.Message : ex.Message); }
        var stamp = error + "|" + string.Join(";", found.Select(s => $"{s.Key}={s.Summary}={s.Status}={s.Assignee?.AccountId}"));
        if (stamp == _subtasksStamp) return; // the same: nothing to redraw
        _subtasksStamp = stamp;
        _subtasks = found;
        _subtasksError = error;
        foreach (var slot in _subtaskSlots) FillSubtasks(slot);
    }

    /// <summary>The sub-tasks, inside the Details card (null for a sub-task, which has none).</summary>
    private Border? Subtasks(IssueDetail i)
    {
        if (IsSubtask(i.Type)) return null;
        var slot = new Border();
        _subtaskSlots.Add(slot);
        FillSubtasks(slot);
        return slot;
    }

    private static bool IsDone(JiraIssue s) => s.StatusCategory == "done" || Theme.Status(s.Status) == P.Success;

    private void FillSubtasks(Border slot)
    {
        var body = new StackPanel { Spacing = 10 };
        var list = _subtasks;
        var done = list?.Count(IsDone) ?? 0;

        // Add: a title box at the bottom of the card, Enter creates the sub-task in Jira.
        var box = new TextBox { PlaceholderText = "Sub-task title, then Enter", Visibility = Visibility.Collapsed };
        var add = CrewButton("\uE710", "Add", text: true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(add, "Add sub-task");
        add.Click += (_, _) =>
        {
            box.Visibility = Visibility.Visible;
            box.Focus(FocusState.Programmatic);
        };
        box.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape) { box.Text = ""; box.Visibility = Visibility.Collapsed; e.Handled = true; return; }
            if (e.Key != Windows.System.VirtualKey.Enter || box.Text.Trim().Length == 0) return;
            e.Handled = true;
            box.IsEnabled = false;
            try
            {
                var created = await _host.CreateSubtaskAsync(_key, box.Text.Trim(), CancellationToken.None);
                WindowHelpers.Toast(_title, $"{created.Key} added");
                _subtasksStamp = null;
                await LoadSubtasksAsync();
            }
            catch (Exception ex)
            {
                Failed("Couldn't add the sub-task: " + (ex is JiraException je ? je.Message : ex.Message));
                box.IsEnabled = true;
            }
        };

        body.Children.Add(Head("Sub-tasks", list is { Count: > 0 } ? $"{done} of {list.Count} done" : null, add));
        if (list is null) body.Children.Add(SkeletonLines(2));
        else
        {
            if (list.Count > 0)
            {
                var fill = new Grid();
                fill.ColumnDefinitions.Add(new ColumnDefinition { Width = done == 0 ? new GridLength(0) : new GridLength(done, GridUnitType.Star) });
                fill.ColumnDefinitions.Add(new ColumnDefinition { Width = done == list.Count ? new GridLength(0) : new GridLength(list.Count - done, GridUnitType.Star) });
                fill.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Theme.B(P.Success) });
                body.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Theme.B(P.Border), Child = fill });
                var rows = new StackPanel { Spacing = 2 };
                foreach (var s in list) rows.Children.Add(SubtaskRow(s));
                body.Children.Add(rows);
            }
            else body.Children.Add(Text("No sub-tasks yet.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)));
            if (_subtasksError is { } err) body.Children.Add(Text(err, "CaptionTextBlockStyle", Theme.B(Theme.Current.Critical)));
        }
        body.Children.Add(box);
        slot.Child = body;
    }

    private FrameworkElement SubtaskRow(JiraIssue s)
    {
        // Who: the avatar (or a dashed + when nobody), which opens the people picker for this sub-task.
        Button pick;
        {
            UIElement face = s.Assignee is { } a ? Avatar(PeopleNames.Of(a), 22) : new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                BorderBrush = Theme.B(P.Text3),
                Child = new FontIcon { Glyph = "\uE710", FontSize = 10, Foreground = Theme.B(P.Text3) },
            };
            pick = ToolButton(face, s.Assignee is { } p ? $"{s.Key}: {PeopleNames.Of(p)}. Change" : $"Assign {s.Key}", 30);
        }
        pick.Click += (_, _) => AssignSubtask(s, pick);
        return IssueRow(s.Key, s.Summary, s.Type ?? "subtask", s.Status, IsDone(s), pick);
    }

    /// <summary>
    /// One issue as a row, shared by Sub-tasks and Linked work items: its type icon, key, title (struck through when
    /// done) and status, with a button at the end (the sub-task's person, the link's ✕). A click opens it in a dropdown
    /// at the row (<see cref="IssueDialog"/>: the whole issue, every edit); a middle click in a tab behind this one.
    /// </summary>
    /// <param name="endOnHover">The end button shows only while the mouse is over the row.</param>
    private static FrameworkElement IssueRow(string issueKey, string summary, string? type, string? status, bool done, Button end, bool endOnHover = false)
    {
        var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 6, 8, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = Glyphs.Type(type ?? "task"), FontSize = 13, Foreground = Theme.B(P.Text3), VerticalAlignment = VerticalAlignment.Center };
        var key = new TextBlock { Text = issueKey, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Theme.B(P.Text3), VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = summary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Theme.B(done ? P.Text3 : P.Text1),
            TextDecorations = done ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None,
        };
        var pill = WindowHelpers.StatusPill(status);
        Grid.SetColumn(key, 1);
        Grid.SetColumn(title, 2);
        Grid.SetColumn(pill, 3);
        Grid.SetColumn(end, 4);
        g.Children.Add(icon);
        g.Children.Add(key);
        g.Children.Add(title);
        g.Children.Add(pill);
        g.Children.Add(end);
        var row = new Border { CornerRadius = new CornerRadius(6), Child = g };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{issueKey} {summary}, {status}");
        if (endOnHover)
        {
            // Hidden: not clickable either.
            void Show(bool on) { end.Opacity = on ? 1 : 0; end.IsHitTestVisible = on; }
            Show(false);
            Hover(row, () => Show(true), () => Show(false));
        }
        OnMiddleClick(row, () => App.OpenIssue(issueKey, select: false));
        return Pressable(row, () => IssueDialog.Show(row, issueKey), end);
    }

    // ---------------------------------------------------------------- Linked work items

    /// <summary>The issue's linked work items as last read (Jira's issuelinks) and the slots showing them.</summary>
    private IReadOnlyList<WorkLink> _links = [];
    private string? _linksStamp;
    private readonly List<Border> _linkSlots = [];
    private LinkAdder? _linkAdder;
    private Border? _linkAdderHost;
    private bool _linkAdding;

    private static string LinksStamp(IReadOnlyList<WorkLink>? links) =>
        string.Join(";", (links ?? []).Select(l => $"{l.Id}={l.Relation}={l.Key}={l.Summary}={l.Status}"));

    /// <summary>The linked work items, inside the Details card under the sub-tasks.</summary>
    private Border LinkedItems(IssueDetail i)
    {
        ShowLinks(i.Links, redraw: false);
        var slot = new Border();
        _linkSlots.Add(slot);
        FillLinks(slot);
        return slot;
    }

    /// <summary>Jira's links as they are now: the slots are filled again only when they differ from what's shown.</summary>
    private void ShowLinks(IReadOnlyList<WorkLink>? links, bool redraw = true)
    {
        var stamp = LinksStamp(links);
        if (stamp == _linksStamp) return;
        _linksStamp = stamp;
        _links = links ?? [];
        if (redraw) foreach (var slot in _linkSlots) FillLinks(slot);
    }

    /// <summary>The links taken in after an edit made here (no read of the whole issue).</summary>
    private void KeepLinks(IReadOnlyList<WorkLink> links)
    {
        if (_ctx is { } c) _ctx = c with { Issue = c.Issue with { Links = links } };
        ShowLinks(links);
    }

    private void FillLinks(Border slot)
    {
        var body = new StackPanel { Spacing = 8 };
        var toggle = _linkAdding ? CrewButton("\uE711", "Close", text: true) : CrewButton("\uE710", "Add", text: true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, _linkAdding ? "Close adding a link" : "Add linked work item");
        toggle.Click += (_, _) =>
        {
            _linkAdding = !_linkAdding;
            foreach (var s in _linkSlots) FillLinks(s);
            if (_linkAdding) _ = OpenAdderAsync();
        };
        body.Children.Add(Head("Linked work items", _links.Count > 0 ? _links.Count.ToString() : null, toggle));
        if (_linkAdding)
        {
            // The one add row, moved into the newest slot (an element can be in one place only).
            if (_linkAdderHost is { } was) was.Child = null;
            _linkAdderHost = new Border { Child = Adder().Root };
            body.Children.Add(_linkAdderHost);
        }
        if (_links.Count == 0 && !_linkAdding)
            body.Children.Add(Text("No linked work items.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)));
        foreach (var (relation, group) in WorkLinks.Groups(_links))
        {
            body.Children.Add(new TextBlock { Text = relation, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(P.Text2), Margin = new Thickness(0, 2, 0, -4) });
            var rows = new StackPanel { Spacing = 2 };
            foreach (var l in group) rows.Children.Add(LinkRow(l));
            body.Children.Add(rows);
        }
        slot.Child = body;
    }

    private async Task OpenAdderAsync()
    {
        var adder = Adder();
        await adder.LoadAsync();
        if (_linkAdding) adder.OpenSearch();
    }

    /// <summary>The add row: links at once and shows the links as Jira has them after.</summary>
    private LinkAdder Adder()
    {
        if (_linkAdder is { } kept) return kept;
        var adder = _linkAdder = new LinkAdder("Link") { Self = _key, Taken = () => _links.Select(l => l.Key).ToList() };
        adder.Add = async (relation, other) =>
        {
            var links = await _host.LinkAsync(_key, relation, other.Key, _links.Select(l => l.Id).ToList(), CancellationToken.None);
            WindowHelpers.Toast(_title, $"{_key} {relation.Label} {other.Key}");
            KeepLinks(links);
        };
        return adder;
    }

    /// <summary>A linked issue: the shared issue row, with ✕ on hover to unlink it.</summary>
    private FrameworkElement LinkRow(WorkLink l)
    {
        var unlink = ToolButton("\uE711", $"Unlink {l.Key}", 11); // as a new link's ✕ (LinksPill)
        unlink.Click += async (_, _) =>
        {
            unlink.IsEnabled = false;
            try
            {
                await _host.UnlinkAsync(_key, l.Id, CancellationToken.None);
                WindowHelpers.Toast(_title, $"Unlinked {l.Key}");
                KeepLinks(_links.Where(x => x.Id != l.Id).ToList());
            }
            catch (Exception ex)
            {
                Failed($"Couldn't unlink {l.Key}: " + (ex is JiraException je ? je.Message : ex.Message));
                unlink.IsEnabled = true;
            }
        };
        var done = l.StatusCategory == "done" || Theme.Status(l.Status ?? "") == P.Success;
        return IssueRow(l.Key, l.Summary, l.Type, l.Status, done, unlink, endOnHover: true);
    }

    private PeoplePicker? _subPicker;
    private JiraIssue? _subPicking;

    /// <summary>Assigns a sub-task with the shared people picker, opened at its row.</summary>
    private void AssignSubtask(JiraIssue s, FrameworkElement anchor)
    {
        var team = _host.Settings.Team;
        if (_subPicker is null)
        {
            _subPicker = new PeoplePicker(pickGroups: false);
            _subPicker.Auto = _host.AutoAssigner.For(() => _subPicking is { } picking
                ? new Crew.Core.Ai.AutoAssign.Issue(picking.Key, picking.Summary, $"A sub-task of {_key}.", picking.Type) : null);
            _subPicker.Changed += async id =>
            {
                if (_subPicking is not { } sub) return;
                try
                {
                    if (id.Length == 0)
                    {
                        await _host.UnassignAsync(sub.Key, CancellationToken.None);
                        WindowHelpers.Toast(_title, $"{sub.Key} unassigned");
                    }
                    else if (_host.Settings.Team.FirstOrDefault(m => m.AccountId == id) is { } member)
                    {
                        await _host.AssignAsync(sub.Key, member, CancellationToken.None);
                        WindowHelpers.Toast(_title, $"{sub.Key} assigned to {PeopleNames.Of(member)}");
                    }
                    await LoadSubtasksAsync();
                }
                catch (Exception ex) { Failed($"Couldn't assign {sub.Key}: " + ex.Message); }
            };
        }
        _subPicking = s;
        _subPicker.Set([("", "Unassigned")], team, s.Assignee?.AccountId ?? "");
        _subPicker.OpenAt(anchor);
    }

    // ---------------------------------------------------------------- Details

    private GridPicker? _statusPicker;
    private PeoplePicker? _assignPicker;
    private bool _statusBusy, _assigning;
    /// <summary>The Status tile's dot and value, changed in place when a move is announced (before the reload).</summary>
    private (Border Dot, TextBlock Value, TextBlock? Note)? _statusTile;
    private (StackPanel Meter, TextBlock Text)? _priorityTile;
    private (FontIcon Icon, TextBlock Text, FrameworkElement Tile)? _typeTile;
    private (StackPanel Value, TextBlock Text)? _assigneeTile;

    /// <summary>The Assignee tile's Message: shown for someone other than the user, named for them.</summary>
    private void ShowMessage(Button message, JiraUser? assignee)
    {
        var show = assignee is not null && assignee.AccountId != _host.Settings.MyAccountId;
        message.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (assignee is not null) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(message, "Message " + PeopleNames.Of(assignee));
    }
    private (Grid Grid, FrameworkElement Tile)? _parentSlot;

    /// <summary>The Status tile's second line: "since Dec 6 · from In Progress".</summary>
    private static string StatusNote(IssueDetail i, IReadOnlyList<ChangeHistory> history)
    {
        var (since, from) = StatusSince.Of(i.Status, history, i.StatusCategoryChanged, i.Created);
        return $"since {since.ToLocalTime().ToString("MMM d", System.Globalization.CultureInfo.CurrentCulture)}{(from is null ? "" : " · from " + from)}";
    }

    /// <summary>
    /// The issue's shared fields as they are now (an edit made in Crew, or Jira's copy), shown in the elements already
    /// on the page: the title, the Type, Status, Priority and Assignee tiles and the epic. Only what changed is touched;
    /// nothing else is drawn again, and an open dropdown stays open.
    /// </summary>
    private void ShowInPlace(IssueContext before, IssueContext now)
    {
        var (a, b) = (before.Issue, now.Issue);
        _drawn = now;
        ShowLinks(b.Links); // only when they differ from what's shown
        if (a.Due != b.Due) ShowDueDate(b.Due);
        if (a.Summary != b.Summary)
        {
            _title.Text = b.Summary;
            Hint(_title, b.Summary);
            TitleChanged?.Invoke(b.Summary);
        }
        if (!a.Status.Equals(b.Status, StringComparison.OrdinalIgnoreCase) || a.StatusCategoryChanged != b.StatusCategoryChanged || before.History.Count != now.History.Count)
        {
            _drawnStatus = b.Status;
            if (_statusTile is { } t)
            {
                t.Value.Text = b.Status;
                t.Dot.Background = Theme.B(Theme.Status(b.Status));
                if (t.Note is { } note) note.Text = StatusNote(b, now.History);
            }
        }
        if (a.Type != b.Type)
        {
            _typeIcon.Glyph = Glyphs.Type(b.Type ?? "task");
            if (_typeTile is { } ty)
            {
                ty.Icon.Glyph = Glyphs.Type(b.Type ?? "task");
                ty.Text.Text = b.Type ?? "Unknown";
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ty.Tile, $"Type: {b.Type ?? "unknown"}. Change");
            }
        }
        if (a.Priority != b.Priority)
        {
            _currentPriority = b.Priority;
            if (_priorityTile is { } pr)
            {
                pr.Text.Text = b.Priority is { Length: > 0 } ? b.Priority : "None";
                FillMeter(pr.Meter, b.Priority);
            }
        }
        if (a.Assignee?.AccountId != b.Assignee?.AccountId)
        {
            // The people dropdown's Assignee row follows; the other people fields are as they were.
            if (_assignments is { } fields)
                _assignments = fields.Select(f => f.Field.Id == AssignmentFields.Assignee ? (f.Field, b.Assignee is { } who ? [who] : (IReadOnlyList<JiraUser>)[]) : f).ToList();
            ShowRolesCount();
            if (_assigneeTile is { } tile)
            {
                tile.Value.Children[0] = Avatar(b.Assignee is { } person ? PeopleNames.Of(person) : null, 20);
                tile.Text.Text = PeopleNames.Of(b.Assignee, "Unassigned");
                tile.Text.Foreground = Theme.B(b.Assignee is null ? P.Text3 : P.Text1);
                if (tile.Value.Children.OfType<Button>().FirstOrDefault() is { } message) ShowMessage(message, b.Assignee);
            }
        }
        if (a.Parent?.Key != b.Parent?.Key || a.Parent?.Summary != b.Parent?.Summary)
        {
            _currentParent = b.Parent?.Key ?? "";
            _parentPicker.For(b.Summary + "\n" + b.Description, b.Key, b.Parent);
            if (_parentSlot is { } slot && slot.Grid.Children.IndexOf(slot.Tile) is var at and >= 0)
            {
                // The epic tile alone (its buttons differ with and without an epic); the card around it stays.
                var tile = ParentTile(b);
                Grid.SetRow(tile, 3);
                Grid.SetColumnSpan(tile, 2);
                slot.Grid.Children[at] = tile;
                _parentSlot = (slot.Grid, tile);
            }
        }
    }

    /// <summary>A tile: small caps label, the value, an optional note; tinted for the parent.</summary>
    /// <param name="corner">Shown at the right of the label (the Assignee tile's role count).</param>
    private static Border Tile(string label, UIElement value, string? note = null, string? tint = null, FrameworkElement? corner = null)
    {
        var s = new StackPanel { Spacing = 4 };
        var caps = DescriptionView.Caps(label, tint is null ? P.Text3 : Theme.TextOn(tint));
        if (corner is null) s.Children.Add(caps);
        else
        {
            corner.HorizontalAlignment = HorizontalAlignment.Right;
            corner.VerticalAlignment = VerticalAlignment.Center;
            s.Children.Add(new Grid { Children = { caps, corner } });
        }
        s.Children.Add(value);
        if (note is not null) s.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = Theme.B(P.Text3), TextTrimming = TextTrimming.CharacterEllipsis });
        return new Border
        {
            // Clear at rest (a border only), so Pressable's hover and press fill show.
            Background = tint is null ? Theme.B(P.Card, 0) : Theme.Soft(tint),
            BorderBrush = Theme.B(tint ?? P.Border, tint is null ? (byte)255 : (byte)0x55),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 10),
            Child = s,
        };
    }

    /// <param name="hex">The value's colour (muted for "Unassigned", "No epic").</param>
    private static StackPanel Value(UIElement lead, TextBlock text, string? hex = null)
    {
        text.FontWeight = FontWeights.SemiBold;
        text.Foreground = Theme.B(hex ?? P.Text1);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.VerticalAlignment = VerticalAlignment.Center;
        if (lead is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { lead, text } };
    }

    private static Border StatusDot(string status) => new()
    {
        Width = 9,
        Height = 9,
        CornerRadius = new CornerRadius(4.5),
        Background = Theme.B(Theme.Status(status)),
    };

    /// <summary>Priority as three bars: low fills one, medium two, high three.</summary>
    private static StackPanel Meter(string? priority)
    {
        var m = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        for (var k = 0; k < 3; k++)
            m.Children.Add(new Border
            {
                Width = 4,
                Height = 6 + k * 3,
                CornerRadius = new CornerRadius(1),
                VerticalAlignment = VerticalAlignment.Bottom,
            });
        FillMeter(m, priority);
        return m;
    }

    /// <summary>Fills the meter's bars for a priority (also in place, when the priority changes).</summary>
    private static void FillMeter(StackPanel m, string? priority)
    {
        var level = priority?.ToLowerInvariant() switch
        {
            null or "" => 0,
            "highest" or "high" or "critical" or "blocker" => 3,
            "low" or "lowest" or "trivial" => 1,
            _ => 2,
        };
        for (var k = 0; k < m.Children.Count; k++)
            if (m.Children[k] is Border bar) bar.Background = Theme.B(k < level ? Theme.Priority(priority) : P.Border);
    }

    /// <summary>
    /// Details: Type, Status, Priority, Due date, Assignee and Reporter tiles, then the parent at full width. All but
    /// Reporter open their pickers (the same ones as everywhere) and change the issue right on pick.
    /// </summary>
    private FrameworkElement DetailsCard(IssueContext ctx)
    {
        var i = ctx.Issue;
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < 4; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Place(FrameworkElement e, int row, int col, int span = 1)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            Grid.SetColumnSpan(e, span);
            grid.Children.Add(e);
        }

        // Type: the project's own types in the tile picker. A sub-task's is shown only.
        var typeIcon = new FontIcon { Glyph = Glyphs.Type(i.Type ?? "task"), FontSize = 14, Foreground = Theme.B(P.Text1) };
        var typeText = new TextBlock { Text = i.Type ?? "Unknown" };
        var typeTile = Tile("Type", Value(typeIcon, typeText));
        _typeTile = (typeIcon, typeText, typeTile);
        if (IsSubtask(i.Type)) Place(typeTile, 0, 0);
        else
        {
            Place(Pressable(typeTile, async () =>
            {
                try
                {
                    var all = await _host.IssueTypeNamesAsync(_key[.._key.LastIndexOf('-')], CancellationToken.None);
                    var current = _ctx?.Issue.Type ?? i.Type;
                    _typePicker.Set(all.Select(n => (n, n, Glyphs.Type(n))).ToList(), all.FirstOrDefault(n => n.Equals(current, StringComparison.OrdinalIgnoreCase)) ?? "");
                    _typePicker.OpenAt(typeTile);
                }
                catch (Exception ex) { Failed("Couldn't read the types: " + ex.Message); }
            }), 0, 0);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(typeTile, $"Type: {i.Type ?? "unknown"}. Change");
        }

        // Status: where it is, since when and from where.
        var dot = StatusDot(i.Status);
        var statusText = new TextBlock { Text = i.Status };
        var statusTile = Tile("Status", Value(dot, statusText), StatusNote(i, ctx.History));
        _statusTile = (dot, statusText, ((StackPanel)statusTile.Child).Children.OfType<TextBlock>().LastOrDefault());
        // The issue as it is at the click (a change since the draw is shown in place, not drawn again).
        Place(Pressable(statusTile, () => _ = OpenStatusAsync(_ctx?.Issue ?? i, statusTile)), 0, 1);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(statusTile, $"Status: {i.Status}. Change");

        // Priority: the meter and the name; Jira's priorities in the tile picker.
        var meter = Meter(i.Priority);
        var priorityText = new TextBlock { Text = i.Priority is { Length: > 0 } ? i.Priority : "None" };
        var priorityTile = Tile("Priority", Value(meter, priorityText));
        _priorityTile = (meter, priorityText);
        Place(Pressable(priorityTile, async () =>
        {
            try
            {
                var all = await _host.PrioritiesAsync(CancellationToken.None);
                var current = _ctx?.Issue.Priority ?? i.Priority;
                _priorityPicker.Set(all.Select(n => (n, n, PriorityGlyph(n))).ToList(), all.FirstOrDefault(n => n.Equals(current, StringComparison.OrdinalIgnoreCase)) ?? "");
                _priorityPicker.OpenAt(priorityTile);
            }
            catch (Exception ex) { Failed("Couldn't read the priorities: " + ex.Message); }
        }), 1, 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(priorityTile, $"Priority: {i.Priority ?? "none"}. Change");

        Place(DueTile(i.Due), 1, 1);

        // Assignee: one person (the shared people picker).
        var assigneeText = new TextBlock { Text = PeopleNames.Of(i.Assignee, "Unassigned") };
        var assigneeValue = Value(Avatar(i.Assignee is { } who ? PeopleNames.Of(who) : null, 20), assigneeText, i.Assignee is null ? P.Text3 : null);
        // Message: the assignee's Teams chat (not the user's own, nor nobody's).
        var message = ChatWith.Button("Message", 24);
        message.Margin = new Thickness(-2, -4, 0, -4);
        message.Click += (_, _) =>
        {
            if ((_ctx?.Issue ?? i).Assignee is { } a) _ = ChatWith.JiraAsync(message, a.AccountId, PeopleNames.Of(a));
        };
        assigneeValue.Children.Add(message);
        ShowMessage(message, i.Assignee);
        // Its corner: how many of the people fields (Assignee, Lead, QA, Developer…) are filled, green when all are.
        _rolesCount = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Visibility = Visibility.Collapsed };
        var assignTile = Tile("Assignee", assigneeValue, corner: _rolesCount);
        _assigneeTile = (assigneeValue, assigneeText);
        ShowRolesCount();
        if (_assignments is null) _ = LoadRolesAsync();
        // The people picker for the issue as it is at the click.
        Place(Pressable(assignTile, () => { if (!_assigning) _ = OpenAssignmentsAsync(assignTile, AssignPicker(_ctx?.Issue ?? i)); }, message), 2, 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(assignTile, $"Assignee: {PeopleNames.Of(i.Assignee, "unassigned")}. Change");

        // Reporter: shown, not changed here.
        Place(Tile("Reporter", Value(Avatar(i.Reporter is { } by ? PeopleNames.Of(by) : null, 20), new TextBlock { Text = PeopleNames.Of(i.Reporter, "Unknown") })), 2, 1);

        // The parent at full width, so its title has room (green when there is one, with Change and remove).
        var parentTile = ParentTile(i);
        Place(parentTile, 3, 0, 2);
        _parentSlot = (grid, parentTile);

        var body = new StackPanel { Spacing = 10, Children = { Head("Details"), grid } };
        if (Subtasks(i) is { } subtasks)
        {
            body.Children.Add(new Border { Height = 1, Background = Theme.B(P.Border), Margin = new Thickness(0, 6, 0, 2) });
            body.Children.Add(subtasks);
        }
        body.Children.Add(new Border { Height = 1, Background = Theme.B(P.Border), Margin = new Thickness(0, 6, 0, 2) });
        body.Children.Add(LinkedItems(i));
        return Card(body);
    }

    private FrameworkElement ParentTile(IssueDetail i)
    {
        var parent = i.Parent;
        async void Open(FrameworkElement anchor)
        {
            await _parentPicker.LoadAsync();
            _parentPicker.Picker.OpenAt(anchor);
        }
        var value = parent is null
            ? Value(new FontIcon { Glyph = "\uE81E", FontSize = 14, Foreground = Theme.B(P.Text3) }, new TextBlock { Text = "No epic" }, P.Text3)
            : Value(new FontIcon { Glyph = Glyphs.Type(parent.Type ?? "epic"), FontSize = 14, Foreground = Theme.B(Theme.TextOn(P.Success)) },
                new TextBlock { Inlines = { new Run { Text = parent.Key + "  ", FontFamily = new FontFamily("Cascadia Mono, Consolas") }, new Run { Text = parent.Summary } } });
        // Icon only, like Remove beside it: a narrow tile (the side panel) left "No epic" cut to "No e" beside a SET label.
        var change = ToolButton(parent is null ? "\uE710" : "\uE70F", parent is null ? "Set the epic" : "Change the epic", 12, size: 30);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { change } };
        Button? remove = null;
        if (parent is not null)
        {
            remove = ToolButton("\uE711", "Remove the epic", 12, size: 30);
            remove.Click += async (_, _) =>
            {
                try
                {
                    await _host.SetParentAsync(_key, null, CancellationToken.None);
                    _currentParent = "";
                    Done($"{_key} has no epic now.");
                }
                catch (Exception ex) { Failed("Couldn't remove the epic: " + ex.Message); }
            };
            buttons.Children.Add(remove);
        }
        var inner = new Grid { ColumnSpacing = 8 };
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Spacing = 4, Children = { DescriptionView.Caps("Epic", parent is null ? P.Text3 : Theme.TextOn(P.Success)), value } };
        // No Suggested chip in the tile (the user removed it): Set opens the picker.
        Grid.SetColumn(buttons, 1);
        inner.Children.Add(left);
        inner.Children.Add(buttons);
        var tile = Tile("", inner, tint: parent is null ? null : P.Success);
        ((StackPanel)tile.Child).Children.RemoveAt(0); // the label is in the inner grid, beside the buttons
        change.Click += (_, _) => Open(tile);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, parent is null ? "Epic: none. Set" : $"Epic: {parent.Key} {parent.Summary}. Change");
        FrameworkElement[] own = new FrameworkElement?[] { change, remove }.OfType<FrameworkElement>().ToArray();
        return Pressable(tile, () => Open(tile), own);
    }

    /// <summary>Status: the current one, then the moves Jira allows (tiles name where each move leads).</summary>
    /// <summary>The shared move picker (the board's ⏩ shows the same): the statuses it can go to, not the one it's in.</summary>
    /// <summary>
    /// Opens the move menu, in this user's order (<see cref="MovePicker.MenuAsync"/>). "Back to where it was" reads
    /// the issue's history now, when the menu opens, so it's always the latest.
    /// </summary>
    private async Task OpenStatusAsync(IssueDetail i, FrameworkElement at)
    {
        if (_statusBusy || _statusOpening) return;
        _statusOpening = true;
        try
        {
            // The moves from the status shown now: after a move made here they come from Crew's moves per status, and
            // are read from Jira only when Crew hasn't met that status yet.
            var transitions = _ctx?.Transitions is { Count: > 0 } known ? known : await _host.MovesAsync(_key, i.Status, CancellationToken.None);
            if (_ctx is { } c && c.Transitions.Count == 0) _ctx = c with { Transitions = transitions };
            var menu = await MovePicker.MenuAsync(_key, i.Status, transitions);
            if (StatusPicker(i, transitions, menu) is { } picker) picker.OpenAt(at);
            else Done(MovePicker.Nowhere(_key, i.Status));
        }
        finally { _statusOpening = false; }
    }

    private bool _statusOpening;

    private GridPicker? StatusPicker(IssueDetail i, IReadOnlyList<Transition> transitions, MovePicker.Menu menu)
    {
        var status = _statusPicker = MovePicker.Build(_key, i.Status, menu);
        if (status is null) return null;
        status.Changed += async name =>
        {
            if (_statusBusy) return;
            _statusBusy = true; // one change at a time
            try
            {
                var t = await _host.TransitionAsync(_key, name, CancellationToken.None, transitions);
                Done($"{_key} moved to {t.ToStatus}.");
            }
            catch (Exception ex) { Failed("Couldn't change the status: " + ex.Message); }
            finally { _statusBusy = false; }
        };
        return status;
    }

    /// <summary>Unassigned, the team, and the current assignee when they aren't on the team (still shown).</summary>
    private List<(string Tag, string Label)> AssigneeChoices(IssueDetail i)
    {
        var choices = new List<(string Tag, string Label)> { ("", "Unassigned") };
        if (i.Assignee is { } a && _host.Settings.Team.All(m => m.AccountId != a.AccountId)) choices.Add((a.AccountId, a.DisplayName));
        return choices;
    }

    private PeoplePicker AssignPicker(IssueDetail i)
    {
        var picker = _assignPicker = new PeoplePicker(pickGroups: false);
        picker.Auto = _host.AutoAssigner.For(() => new Crew.Core.Ai.AutoAssign.Issue(i.Key, i.Summary, i.Description, i.Type));
        var choices = AssigneeChoices(i);
        picker.Set(choices, _host.Settings.Team, i.Assignee?.AccountId ?? "");
        picker.Changed += id => _ = AssignToAsync(id, () => picker.Set(choices, _host.Settings.Team, i.Assignee?.AccountId ?? ""));
        return picker;
    }

    private AssignmentsPicker? _roles;
    private RedrawHold? _redrawHold;
    private RedrawHold _redraws => _redrawHold ??= new RedrawHold(Root);

    /// <summary>The cards drawn again, once no dropdown, menu or flyout is open (a redraw would close it).</summary>
    private void Redraw(IssueContext ctx) => _redraws.Run(() => RenderFacts(_ctx ?? ctx));
    private string? _drawnStatus; // the status the cards were last drawn for (a move changes the moves, the plan…)
    private List<AssignmentsPicker.Row> _roleRows = [];
    /// <summary>The people fields and who is in each, as last read (null: read again at the next click).</summary>
    private IReadOnlyList<(AssignmentField Field, IReadOnlyList<JiraUser> People)>? _assignments;
    private TextBlock? _rolesCount;
    private bool _rolesLoading;

    /// <summary>
    /// The people fields read once when the issue shows (for the Assignee tile's count); afterwards they're kept in
    /// step in place (a pick, the 5 s check's assignee, the tile's own read at a click), never read again for it.
    /// </summary>
    private async Task LoadRolesAsync()
    {
        if (_rolesLoading) return;
        _rolesLoading = true;
        try
        {
            var read = await _host.Jira.AssignmentsAsync(_key, CancellationToken.None);
            _assignments ??= read;
            ShowRolesCount();
        }
        catch (Exception ex) { Log.Write($"roles count {_key}: " + ex.Message); }
        finally { _rolesLoading = false; }
    }

    /// <summary>
    /// The Assignee tile's corner: "2/4 roles" in grey while some people fields are empty, "✓ 4/4 roles" in green once
    /// all are. Hidden until they're read, and when Assignee is the only people field.
    /// </summary>
    private void ShowRolesCount()
    {
        if (_rolesCount is not { } count) return;
        if (_assignments is not { Count: > 1 } fields) { count.Visibility = Visibility.Collapsed; return; }
        var filled = fields.Count(f => f.People.Count > 0);
        var all = filled == fields.Count;
        count.Text = (all ? "✓ " : "") + $"{filled}/{fields.Count} roles";
        count.Foreground = Theme.B(all ? P.SuccessText : P.Text3);
        count.Visibility = Visibility.Visible;
    }

    /// <summary>One people field now holds <paramref name="id"/> ("" for nobody): kept in place, and the count follows.</summary>
    private void SetRoleKept(AssignmentField field, string id)
    {
        if (_assignments is not { } fields) return;
        var person = id.Length == 0 ? null
            : _host.Settings.Team.FirstOrDefault(m => m.AccountId == id) is { } m ? new JiraUser(m.AccountId, m.DisplayName)
            : _roleRows.FirstOrDefault(r => r.Field.Id == field.Id)?.Fixed.FirstOrDefault(c => c.Tag == id) is { Tag.Length: > 0 } c ? new JiraUser(c.Tag, c.Label)
            : new JiraUser(id, "");
        _assignments = fields.Select(f => f.Field.Id == field.Id ? (f.Field, person is null ? [] : (IReadOnlyList<JiraUser>)[person]) : f).ToList();
        ShowRolesCount();
    }

    /// <summary>
    /// The Assignee tile's click: with more people fields than Assignee (QA, Dev, Lead…), a row for each; else the
    /// people picker as before. What was read last shows at once (a skeleton the first time); then what Jira says now.
    /// </summary>
    private async Task OpenAssignmentsAsync(FrameworkElement tile, PeoplePicker assign)
    {
        if (_assignments is { } known && known.All(a => a.Field.Id == AssignmentFields.Assignee)) { assign.OpenAt(tile); return; }
        var roles = _roles ??= NewRoles();
        if (_assignments is { } shown) roles.Set(RoleRows(shown), _host.Settings.Team);
        else roles.Loading();
        roles.ShowAt(tile);
        try
        {
            var fresh = _assignments = await _host.Jira.AssignmentsAsync(_key, CancellationToken.None);
            ShowRolesCount();
            if (fresh.All(a => a.Field.Id == AssignmentFields.Assignee))
            {
                roles.Hide();
                assign.OpenAt(tile);
            }
            else if (roles.IsOpen) roles.Set(RoleRows(fresh), _host.Settings.Team);
        }
        catch (Exception ex)
        {
            roles.Hide();
            Failed("Couldn't read who works on the issue: " + ex.Message);
        }
    }

    private List<AssignmentsPicker.Row> RoleRows(IReadOnlyList<(AssignmentField Field, IReadOnlyList<JiraUser> People)> all)
    {
        var team = _host.Settings.Team;
        return _roleRows = all.Select(a => new AssignmentsPicker.Row(a.Field, a.People.FirstOrDefault()?.AccountId ?? "",
            AssignmentsPicker.Fixed(a.Field, a.People, team, [("", "Unassigned")]))).ToList();
    }

    private AssignmentsPicker NewRoles()
    {
        // Jeff reads the issue as it is at the click, told which field it fills and who holds the others.
        var roles = new AssignmentsPicker((f, others) => _host.AutoAssigner.For(() => _ctx?.Issue is { } cur
            ? new Crew.Core.Ai.AutoAssign.Issue(cur.Key, cur.Summary, cur.Description, cur.Type,
                Role: f.Id == AssignmentFields.Assignee ? null : f.Name, People: others().Names, FieldId: f.Id, Held: others().Held)
            : null))
        {
            Counts = f => _host.RoleCountsAsync(f, _key), // other open tasks each person holds in the role
            Joint = _host.AutoAssigner.JointAsync, // ⚡ Auto: the roles chosen together, as the team's history goes
        };
        roles.Changed += (f, id) => _ = SetRoleAsync(f, id);
        roles.SaveAsync = SetRoleAsync; // ⚡ Auto: each pick written one at a time
        return roles;
    }

    /// <summary>A row's pick written to Jira at once; the row goes back to who it was when Jira refuses.</summary>
    private async Task SetRoleAsync(AssignmentField field, string id)
    {
        var row = _roleRows.FirstOrDefault(r => r.Field.Id == field.Id);
        void Revert() { if (row is not null) _roles?.Revert(row, _host.Settings.Team); }
        if (field.Id == AssignmentFields.Assignee)
        {
            await AssignToAsync(id, Revert); // Jira's yes publishes the new assignee: the kept fields and the count follow
            return;
        }
        if (_assigning) { Revert(); return; } // one change at a time
        _assigning = true;
        try
        {
            await _host.Jira.SetAssignmentAsync(_key, field, id.Length > 0 ? id : null, CancellationToken.None);
            var who = _host.Settings.Team.FirstOrDefault(m => m.AccountId == id) is { } member ? PeopleNames.Of(member)
                : row?.Fixed.FirstOrDefault(c => c.Tag == id).Label ?? "";
            Done(id.Length > 0 ? $"{_key}: {field.Name} is {who}." : $"{_key}: {field.Name} cleared.");
            SetRoleKept(field, id); // the count follows; the next click reads Jira again anyway
            _host.KeepRole(_key, field.Id, id.Length > 0 ? id : null); // and the roles dropdown's numbers
        }
        catch (Exception ex)
        {
            Revert();
            Failed($"Couldn't change {field.Name}: " + ex.Message);
        }
        finally { _assigning = false; }
    }

    /// <summary>Assigns the issue ("" = unassign); <paramref name="revert"/> puts the picker back when Jira refuses.</summary>
    private async Task AssignToAsync(string id, Action? revert = null)
    {
        if (_assigning) { revert?.Invoke(); return; } // one change at a time
        _assigning = true;
        try
        {
            if (id.Length == 0)
            {
                await _host.UnassignAsync(_key, CancellationToken.None);
                Done($"{_key} unassigned.");
            }
            else if ((_host.Settings.Team.FirstOrDefault(m => m.AccountId == id) ?? (_host.Settings.Me() is { } me && me.AccountId == id ? me : null)) is { } member)
            {
                await _host.AssignAsync(_key, member, CancellationToken.None);
                Done($"{_key} assigned to {PeopleNames.Of(member)}.");
            }
        }
        catch (Exception ex)
        {
            revert?.Invoke();
            Failed("Couldn't change the assignee: " + ex.Message);
        }
        finally { _assigning = false; }
    }

    // ---------------------------------------------------------------- Git

    private string GitLabel(Crew.Core.Git.GitFacts? g) => g is { Branches.Count: > 0 }
        ? _panel ? $"Git ({g.Branches.Count})" : $"Git ({g.Branches.Count} {(g.Branches.Count == 1 ? "branch" : "branches")})"
        : "Git";

    /// <summary>
    /// The issue's git came in while Jira's history is still coming: its card takes the skeleton's place, that element
    /// alone (the History card keeps its skeleton until the rest arrives and the issue is drawn whole).
    /// </summary>
    private void ShowGitFirst(Crew.Core.Git.GitFacts g)
    {
        if (!_drawnPartial || _drawn is not { } drawn || _secGit is not { Parent: Panel parent } skeleton) return;
        var at = parent.Children.IndexOf(skeleton);
        var ctx = drawn with { Git = g };
        if (at < 0 || GitSection(ctx, partial: true, mini: _panel) is not { } card) return;
        parent.Children[at] = card;
        _secGit = card;
        _drawn = ctx;
        _tabs?.SetLabel(TabGit, GitLabel(g));
    }

    /// <summary>
    /// The Git card, a skeleton while it loads, or null when there's nothing to show: no repo set up and Jira's
    /// Development panel (its GitHub link) knows of nothing either.
    /// </summary>
    private FrameworkElement? GitSection(IssueContext ctx, bool partial, bool mini)
    {
        var repos = _host.Settings.GitRepos().Count > 0;
        return ctx.Git is { } g && (g.Any || repos) ? GitCard(g, ctx.Issue, mini)
            : partial && (repos || ctx.Issue.Dev is { Any: true }) ? Loading()
            : null;
    }

    /// <summary>
    /// The Git card: "{n} branches · {m} merged" with Diff (the files the branches change; opens the Diff tab), Create
    /// (no branch yet: Create git branch) and Merge (while a branch is unmerged or the issue is in review), then a row per branch and, in the full card,
    /// the latest commits naming the issue (5 in the side panel, mini; 8 on the full page).
    /// </summary>
    private FrameworkElement GitCard(Crew.Core.Git.GitFacts g, IssueDetail i, bool mini)
    {
        var now = DateTimeOffset.UtcNow;
        var buttons = new List<UIElement>();
        // From Jira (no local repo has the issue): its branches aren't on this PC, so no Diff and no Create.
        if (g.Branches.Count > 0) { if (!g.FromJira) buttons.Add(DiffButton(g.Branches)); }
        else if (!g.FromJira)
        {
            // No branch yet: Create opens Create git branch, which switches to the branch it makes.
            var create = CrewButton(BranchIcon(), "Create");
            create.Click += (_, _) => OpenBranchPicker(create);
            buttons.Add(create);
        }
        // Merge while a branch isn't merged yet (whatever the status), or in review (the pull request may be from a
        // branch Crew can't see locally). The picker finds the issue's open pull request itself.
        if ((!g.FromJira || _host.Settings.GitRepos().Count > 0)
            && (g.Branches.Any(b => !b.Merged) || i.Status.Contains("review", StringComparison.OrdinalIgnoreCase)))
        {
            var merge = CrewButton("\uE73E", "Merge");
            merge.Click += (_, _) => OpenMergePicker(merge);
            buttons.Add(merge);
        }
        var merged = g.Branches.Count(b => b.Merged);
        var note = g.Branches.Count == 0 ? null : $"{g.Branches.Count} {(g.Branches.Count == 1 ? "branch" : "branches")} · {merged} merged";
        if (g.FromJira) note = note is null ? "from Jira" : note + " · from Jira";
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Head("Git", note, buttons.ToArray()));
        if (!g.Any)
            body.Children.Add(Text($"No branch or commit mentions {g.IssueKey}.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)));

        var rows = new StackPanel();
        foreach (var b in g.Branches.OrderByDescending(b => b.LastCommit))
        {
            if (rows.Children.Count > 0) rows.Children.Add(Divider());
            rows.Children.Add(BranchRow(b, now));
        }
        if (rows.Children.Count > 0) body.Children.Add(rows);

        if (g.Commits.Count > 0)
        {
            body.Children.Add(DescriptionView.Caps("Commits", P.Text3));
            var commits = new StackPanel();
            foreach (var c in g.Commits.OrderByDescending(c => c.At).Take(mini ? 5 : 8))
            {
                if (commits.Children.Count > 0) commits.Children.Add(Divider());
                commits.Children.Add(CommitRow(c, now));
            }
            body.Children.Add(commits);
        }
        foreach (var e in g.Errors) body.Children.Add(Text(e, "CaptionTextBlockStyle", Theme.B(Theme.Current.Warning)));
        return Card(body);
    }

    private static FrameworkElement BranchRow(Crew.Core.Git.GitBranch b, DateTimeOffset now)
    {
        var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 8, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dot = new Border
        {
            Width = 9,
            Height = 9,
            CornerRadius = new CornerRadius(4.5),
            Background = Theme.B(b.Merged ? P.Success : P.Info),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 0, 0),
        };
        var name = new TextBlock { Text = b.Name, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, Foreground = Theme.B(P.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        line.Inlines.Add(new Run { Text = b.Repo, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.ProjectText(Theme.Project(b.Repo))) });
        var tags = b.TagList.Count == 0 ? "" : " · tagged " + string.Join(", ", b.TagList.Count > 3 ? b.TagList.Take(3).Append($"+{b.TagList.Count - 3}") : b.TagList);
        line.Inlines.Add(new Run { Text = $" · {b.State}{tags}", Foreground = Theme.B(b.Merged ? Theme.TextOn(P.Success) : P.Text2) });
        // Who started it (git's best guess, GitBranch.Author): a team member by their short name, else git's name.
        if (b.Author is { Length: > 0 } author)
        {
            var who = AppHost.Instance.Settings.Team.FirstOrDefault(m => string.Equals(m.DisplayName, author, StringComparison.OrdinalIgnoreCase)) is { } member
                ? PeopleNames.Of(member) : author;
            line.Inlines.Add(new Run { Text = " · ", Foreground = Theme.B(P.Text2) });
            line.Inlines.Add(new Run { Text = who, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(P.Text1) });
        }
        var text = new StackPanel { Spacing = 2, Children = { name, line } };
        var ago = new TextBlock { Text = b.LastCommit == DateTimeOffset.MinValue ? "" : BoardView.Ago(b.LastCommit, now), FontSize = 12, Foreground = Theme.B(P.Text3), VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(ago, 2);
        g.Children.Add(dot);
        g.Children.Add(text);
        g.Children.Add(ago);
        return g;
    }

    private static FrameworkElement CommitRow(Crew.Core.Git.GitCommit c, DateTimeOffset now)
    {
        var subject = new TextBlock { Text = c.Subject, Foreground = Theme.B(P.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        // Which repo the commit is in, in its project colour (the list mixes repos).
        line.Inlines.Add(new Run { Text = c.Repo, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.ProjectText(Theme.Project(c.Repo))) });
        // Jira may not say who or when (a commit from its Development panel): only what's known.
        var parts = new[] { c.Author.Length > 0 ? Names.Short(c.Author) : "", c.At == DateTimeOffset.MinValue ? "" : BoardView.Ago(c.At, now),
            c.Merged ? "in " + string.Join(", ", c.Targets) : "" }.Where(x => x.Length > 0);
        line.Inlines.Add(new Run { Text = " · " + string.Concat(parts.Select(x => x + " · ")), Foreground = Theme.B(P.Text2) });
        // The short hash last, in the code font.
        line.Inlines.Add(new Run { Text = c.Hash[..Math.Min(7, c.Hash.Length)], FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Theme.B(P.Text3) });
        return new StackPanel { Spacing = 2, Padding = new Thickness(0, 7, 0, 7), Children = { subject, line } };
    }

    // ---------------------------------------------------------------- Comments

    /// <summary>
    /// The discussion in a card: the latest 15, oldest first (like a chat, the newest right above the box), then the
    /// comment box, which is moved here when this card's tab shows.
    /// </summary>
    private FrameworkElement CommentsCard(IssueDetail i, AttachmentPlacement placed, int tab)
    {
        var now = DateTimeOffset.UtcNow;
        var unnamed = placed.UnnamedImages;
        var unnamedFiles = placed.UnnamedFiles;
        var write = IconButton("\uE70F", "Write a comment");
        write.Click += (_, _) => FocusComposer();
        var note = i.CommentTotal == 0 ? null : i.CommentTotal > i.Comments.Count ? $"latest {i.Comments.Count} of {i.CommentTotal}" : $"{i.CommentTotal}";
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(Head("Comments", note, WidgetRow(ButtonPlaces.Comments).Root, write));
        if (i.Comments.Count == 0)
            body.Children.Add(Text("Quiet in here. The first comment also posts to Jira.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)));
        foreach (var c in i.Comments.OrderByDescending(c => c.Created).Take(15).Reverse())
        {
            // Like the description: a reference where each picture or file is, the cards together under the text.
            var refs = new RichText.References(Failed, _key);
            var text = FormattedText(c.Text, i.Attachments ?? [], unnamed.TryGetValue(c, out var u) ? u : [], unnamedFiles.TryGetValue(c, out var uf) ? uf : [], refs: refs);
            if (refs.Row() is { } row) text.Children.Add(row);
            var who = new TextBlock { FontSize = 12.5 };
            who.Inlines.Add(new Run { Text = PeopleNames.Of(c.Author, "Someone"), FontWeight = FontWeights.SemiBold, Foreground = Theme.B(P.Text1) });
            who.Inlines.Add(new Run { Text = "  " + BoardView.Ago(c.Created, now), Foreground = Theme.B(P.Text3) });
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var avatar = Avatar(c.Author is { } au ? PeopleNames.Of(au) : null, 28);
            avatar.VerticalAlignment = VerticalAlignment.Top;
            var right = new StackPanel { Spacing = 3, Children = { who, text } };
            Grid.SetColumn(right, 1);
            g.Children.Add(avatar);
            g.Children.Add(right);
            // In a see-through frame that FocusComment tints for a moment.
            var frame = new Border { Child = g, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(-8, -6, -8, -6), Background = Theme.B(P.Card, 0) };
            if (c.Id is { } id) _commentRows[id] = frame;
            // Your own comment: a pencil while the mouse is over it loads it into the comment box below to edit.
            if (c.Id is { } own && c.Author is { } by && _host.Settings.Me() is { } me && by.AccountId == me.AccountId)
            {
                var pencil = IconButton("\uE70F", "Edit your comment");
                pencil.VerticalAlignment = VerticalAlignment.Top;
                pencil.Opacity = 0;
                Grid.SetColumn(pencil, 2);
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(pencil);
                var markup = c.Text;
                var files = (i.Attachments ?? []).Select(f => f.FileName).ToList();
                pencil.Click += (_, _) =>
                {
                    _commentEdit.Start(own, markup, files);
                    FocusComposer();
                };
                pencil.IsHitTestVisible = false; // hidden: not clickable either
                Hover(frame, () => { pencil.Opacity = 1; pencil.IsHitTestVisible = true; }, () => { pencil.Opacity = 0; pencil.IsHitTestVisible = false; });
                if (_commentEdit.Id == own) frame.Background = Theme.Soft(P.Accent); // still being edited after a redraw
            }
            body.Children.Add(frame);
        }
        body.Children.Add(Divider());
        var slot = new StackPanel();
        body.Children.Add(slot);
        _composerSlots[tab] = slot;
        return Card(body);
    }

    // ---------------------------------------------------------------- History

    private static List<(ChangeHistory h, ChangeItem x)> HistoryItems(IssueContext ctx) => ctx.History
        .SelectMany(h => h.Items.Where(x => x.Field.ToLowerInvariant() is "status" or "assignee" or "priority" or "resolution").Select(x => (h, x)))
        .OrderByDescending(p => p.h.Created).Take(25).ToList();

    /// <summary>
    /// History in the Activity feed's rows (<see cref="FeedRow"/>), under day headings: who, the change as pills
    /// (status from → to, the new assignee, priority or resolution), and how long ago.
    /// </summary>
    private static FrameworkElement HistoryCard(IssueContext ctx)
    {
        var items = HistoryItems(ctx);
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Head("History", items.Count > 0 ? $"{items.Count}" : null));
        if (items.Count == 0)
        {
            body.Children.Add(Text("No status or assignee changes.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)));
            return Card(body);
        }
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var list = new StackPanel();
        var rows = new List<Grid>();
        var (nameWidth, changeWidth) = (130.0, 200.0);
        foreach (var day in items.GroupBy(i => DateOnly.FromDateTime(i.h.Created.ToLocalTime().Date)))
        {
            var head = FeedRow.DayHead(Crew.Core.Activity.ActivityFeed.DayLabel(day.Key, today));
            if (list.Children.Count == 0) head.Margin = new Thickness(0, 0, 0, 6);
            list.Children.Add(head);
            var dayItems = day.ToList();
            for (var i = 0; i < dayItems.Count; i++)
            {
                var (h, x) = dayItems[i];
                var who = h.Author is { } au ? PeopleNames.Of(au) : null;
                var change = HistoryChange(x);
                var row = FeedRow.Build(who ?? "Jira", who ?? "Jira", change, Crew.Core.Activity.ActivityFeed.Time(h.Created, now), nameWidth);
                FeedRow.Fit(change, changeWidth);
                row.Root.BorderThickness = new Thickness(0, 0, 0, i == dayItems.Count - 1 ? 0 : 1); // no divider under a day's last row
                rows.Add(row.Grid);
                list.Children.Add(row.Root);
            }
        }
        // The card's column width decides the name's and the change's room, as in the Activity feed.
        list.SizeChanged += (_, e) =>
        {
            var (name, room) = FeedRow.Widths(e.NewSize.Width, 0);
            if (name == nameWidth && room == changeWidth) return;
            (nameWidth, changeWidth) = (name, room);
            foreach (var r in rows) FeedRow.Resize(r, name, room);
        };
        body.Children.Add(list);
        return Card(body);
    }

    /// <summary>One history change as the feed draws it.</summary>
    private static StackPanel HistoryChange(ChangeItem x)
    {
        var panel = FeedRow.Change();
        switch (x.Field.ToLowerInvariant())
        {
            case "status":
                return FeedRow.Status(panel, x.FromText, x.ToText ?? "?", "Moved to");
            case "assignee":
                return FeedRow.FromTo(panel, x.ToText is null ? null : "Assigned", null, NeutralPill("\uE77B", x.To is { Length: > 0 } id ? PeopleNames.Of(id, x.ToText ?? id) : x.ToText ?? "Unassigned"));
            default: // priority, resolution
                var field = char.ToUpperInvariant(x.Field[0]) + x.Field[1..];
                return FeedRow.FromTo(panel, field, x.FromText is { Length: > 0 } from ? NeutralPill(null, from) : null, NeutralPill(null, x.ToText ?? "none"));
        }
    }
}
