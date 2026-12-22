using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Inbox: every Windows notification Crew showed (last 30 days), newest first, grouped by day. New ones since
/// the lead last looked are marked; a notification about an issue opens it in a Crew tab.
/// </summary>
public sealed class InboxPage
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private long _seenBefore;

    /// <summary>Rows drawn at first; "Show older" adds this many more each time (hundreds of cards made the tab stutter).</summary>
    private const int Page = 40;
    private int _shown = Page;
    private long _drawnNewest = -1;
    private bool _renderQueued;
    private IReadOnlyList<WidgetButton> _inboxButtons = [];

    /// <summary>
    /// One card per notification, built the first time it is shown and kept (by its id). A tab switch only
    /// re-arranges these cards, a read mark changes its card in place, and a new notification builds only its own
    /// card: rebuilding every card on each click made switching tabs slow.
    /// </summary>
    private readonly Dictionary<long, RowView> _rows = [];

    /// <summary>An issue opened from a notification slides in over the list (the Diff panel), instead of a new tab.</summary>
    private readonly DiffPanel _issuePanel;
    private readonly HashSet<Border> _issueCards = [];
    private Border? _openCard;

    /// <summary>
    /// Opens the issue in the side panel and marks its notification's card. Another notification loads it afresh
    /// (even about the same issue: it answers the click); the open one clicked again closes it, as a click outside does.
    /// </summary>
    private void OpenIssue(string key, Border card)
    {
        if (_issuePanel.IsOpen && card == _openCard)
        {
            Log.Write($"inbox: issue panel closed by its notification ({key})");
            _issuePanel.Close();
            return;
        }
        Log.Write($"inbox: issue panel {(_issuePanel.IsOpen ? "now shows" : "opened on")} {key}");
        _issuePanel.Show("issue:" + key.ToUpperInvariant(), close =>
            new IssuePage(key, back: close, panel: true, openTab: () => { _issuePanel.Close(); App.OpenIssue(key); }).Root, again: true);
        MarkOpen(card);
    }

    /// <summary>The card whose issue is in the panel gets the accent edge; the one before goes back.</summary>
    private void MarkOpen(Border? card)
    {
        if (_openCard is { } was && was != card)
        {
            was.BorderBrush = Theme.B(Theme.Current.Border);
            was.BorderThickness = new Thickness(1);
            was.Padding = new Thickness(was.Padding.Left + 2, was.Padding.Top, was.Padding.Right, was.Padding.Bottom);
        }
        if (card is null || card == _openCard) { _openCard = card; return; }
        _openCard = card;
        // A thicker left edge, its 2 px taken from the padding so the text doesn't move.
        card.BorderBrush = Theme.B(Theme.Current.Accent);
        card.BorderThickness = new Thickness(3, 1, 1, 1);
        card.Padding = new Thickness(card.Padding.Left - 2, card.Padding.Top, card.Padding.Right, card.Padding.Bottom);
    }

    private sealed class RowView
    {
        public required Border Card { get; init; }
        public required Border Dot { get; init; }
        public required TextBlock Title { get; init; }
        public required TextBlock Ago { get; init; }
        public required UIElement Read { get; init; }
        public required UIElement Important { get; init; }
        public required WidgetButtonRow Widgets { get; init; }
        public bool IsNew { get; set; }
    }

    /// <summary>The Inbox's notifications, read once per change (null: read them again), not on every tab switch.</summary>
    private IReadOnlyList<Crew.Core.State.StateStore.SentToast>? _toasts;
    private Button? _older;

    /// <summary>Clears every "new" mark at once; shown only while some are left.</summary>
    private readonly Button _markAll = CrewButton("", "Mark all read", text: true);

    /// <summary>Settings → Notifications: the rules that sort, quiet and delete what arrives here.</summary>
    private readonly Button _rules = CrewButton("", "Rules", text: true);

    public InboxPage()
    {
        var header = Text("Inbox", "TitleTextBlockStyle");
        var note = Text("The notifications Crew showed on Windows, newest first.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text2));
        _markAll.Click += (_, _) =>
        {
            // With Mine or Focused on, only those: the others stay new for when you look at All.
            if (View != "all") foreach (var t in _host.State.Toasts().Where(t => !t.Read && Shows(t, View))) _host.State.MarkToastRead(t.Id);
            else _host.State.MarkToastRead(null);
            _toasts = null;
            QueueRender();
        };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _markAll.VerticalAlignment = _rules.VerticalAlignment = VerticalAlignment.Center;
        _rules.Click += (_, _) => App.ShowSettings("notifications");
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { _rules, _scope, _markAll } };
        Grid.SetColumn(tools, 1);
        top.Children.Add(new StackPanel { Spacing = 4, Children = { header, note } });
        top.Children.Add(tools);
        DrawScope();
        // The list, with the issue panel sliding in over its right (the Diff panel's, shared) when an issue is opened.
        var host = new Grid
        {
            Children =
            {
                new ScrollViewer { Content = new StackPanel { Spacing = 16, Padding = new Thickness(24, 16, 24, 24), Children = { top, _list } } },
            },
        };
        _issuePanel = new DiffPanel(host, new Thickness(0), keepsOpen: d => d is Border b && _issueCards.Contains(b)); // another issue's card swaps it
        _issuePanel.Closed += () => { MarkOpen(null); Log.Write("inbox: issue panel closed"); };
        Root = host;
        _seenBefore = _host.State.InboxSeen();
        // Many notifications can arrive in one poll: arranged once for all of them (only the new ones get cards built).
        Action kept = () => App.RunOnUi(() => { _toasts = null; QueueRender(); });
        // Widgets' buttons changed: refill them inside the kept cards (the cards stay).
        Action buttons = () =>
        {
            var now = WidgetHost.Instance.Buttons(ButtonPlaces.Inbox).Select(x => x.Button).ToList();
            if (now.SequenceEqual(_inboxButtons)) return;
            _inboxButtons = now;
            foreach (var row in _rows.Values) row.Widgets.Fill();
        };
        // Rules saved in Settings change what the tabs hold and what's important: arranged again, no card rebuilt.
        Action reloaded = () => App.RunOnUi(() => { _ruled.Clear(); _decided = null; DrawScope(); QueueRender(); });
        Toasts.Kept += kept;
        WidgetHost.Instance.ButtonsChanged += buttons;
        _host.SettingsReloaded += reloaded;
        _host.RulesChanged += reloaded;
        _host.Decisions.Decided += reloaded; // the decision model's pick for a notification: arranged again
        _unhook = () => { Toasts.Kept -= kept; WidgetHost.Instance.ButtonsChanged -= buttons; _host.SettingsReloaded -= reloaded; _host.RulesChanged -= reloaded; _host.Decisions.Decided -= reloaded; };
        // The tab shows at once with a skeleton; the rows are drawn right after, not during the click.
        _list.Children.Add(Card(SkeletonLines(6)));
        QueueRender();
    }

    private readonly Action _unhook;

    /// <summary>Stops listening to Crew's events: the window that owns the page closed (a theme change makes a new one).</summary>
    public void Unhook() => _unhook();

    private void QueueRender()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _renderQueued = false;
            Render();
        });
    }

    public UIElement Root { get; }

    /// <summary>
    /// The first time (nothing kept yet): fills the Inbox from the stored activity, the same changes Crew notified
    /// about in the last 30 days, all marked seen so the bell doesn't light up for old news.
    /// </summary>
    public static void Backfill(AppHost host)
    {
        var state = host.State;
        if (state.Toasts(1).Count > 0) return;
        var since = DateTimeOffset.UtcNow.AddDays(-30);
        foreach (var e in state.RecentEvents(Crew.Core.State.StateStore.FeedLimit, since)
                     .Where(e => Crew.Core.Changes.ChangeDetector.ShouldToast(e, host.Settings)).OrderBy(e => e.At))
        {
            var (title, body) = Crew.Core.Changes.EventText.For(e);
            if (Crew.Core.Changes.InboxRules.Apply(title, body, host.Settings.InboxRules, host.Settings.MyName()).Delete) continue; // a rule deletes these
            state.AddToast(title, body, e.IssueKey, e.At);
        }
        if (state.Toasts(1).FirstOrDefault() is { } newest) state.SetInboxSeen(newest.Id);
        state.MarkToastRead(null); // old news: not marked new
    }

    /// <summary>Marks everything shown as seen (the bell's badge clears); what was new stays marked until next time.</summary>
    public void MarkSeen()
    {
        var newest = _host.State.Toasts(1).FirstOrDefault()?.Id ?? 0;
        if (newest > _host.State.InboxSeen()) _host.State.SetInboxSeen(newest);
    }

    /// <summary>Called when the tab is shown again: what arrived since is marked new.</summary>
    public void Reopened()
    {
        var seen = _host.State.InboxSeen();
        var newest = _host.State.Toasts(1).FirstOrDefault()?.Id ?? 0;
        if (seen == _seenBefore && newest == _drawnNewest) return; // nothing changed: keep what is drawn
        _seenBefore = seen;
        _shown = Page;
        _toasts = null;
        QueueRender();
    }

    // ---- All | Mine | Focused ----
    // A switch: the picked one filled with the accent's soft colour, the others plain. Remembered in settings.
    private readonly StackPanel _scope = new() { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(2), CornerRadius = new CornerRadius(8) };

    /// <summary>Yours: about your own task, or a comment answering or @mentioning you (<see cref="Crew.Core.Changes.InboxMine"/>).</summary>
    private bool Mine(Crew.Core.State.StateStore.SentToast t) =>
        Crew.Core.Changes.InboxMine.IsMine(t.Title, _host.Settings.MyName());

    /// <summary>What the Inbox rules (Settings → Notifications) do to each notification, by id: worked out once, again after a rule change.</summary>
    private readonly Dictionary<long, Crew.Core.Changes.InboxRules.Outcome> _ruled = [];

    /// <summary>The decision model's pick for each notification it decided (id → action): read once, again after a decision.</summary>
    private IReadOnlyDictionary<long, string>? _decided;

    private IReadOnlyDictionary<long, string> Decided => _decided ??= _host.State.DecidedToasts();

    /// <summary>What happens to a notification: the decision model's pick first (Jeff first), else the Inbox rules'.</summary>
    private Crew.Core.Changes.InboxRules.Outcome Ruled(Crew.Core.State.StateStore.SentToast t)
    {
        if (!_ruled.TryGetValue(t.Id, out var o))
            _ruled[t.Id] = o = Decided.TryGetValue(t.Id, out var action) ? Crew.Core.Ai.DecisionEngine.Outcome(action)
                : Crew.Core.Changes.InboxRules.Apply(t.Title, t.Body, _host.Settings.InboxRules, _host.Settings.MyName());
        return o;
    }

    /// <summary>A rule sends it to this tab ("Focused", "Favorites" or one the lead named).</summary>
    private bool InTab(Crew.Core.State.StateStore.SentToast t, string tab) => Ruled(t).Tabs.Contains(tab, StringComparer.OrdinalIgnoreCase);

    /// <summary>The rules' own tabs besides Focused ("Favorites", or ones the lead named), as "tab:Name" views.</summary>
    private IEnumerable<string> RuleTabs => Crew.Core.Changes.InboxRules.Tabs(_host.Settings.InboxRules)
        .Concat(Decided.Values.Contains("flag_report") ? [Crew.Core.Ai.DecisionEngine.ReportedTab] : [])
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(t => Crew.Core.Settings.InboxRule.TabPrefix + t);

    /// <summary>
    /// The tab picked: all, mine, focused, or a rule's tab ("tab:Favorites") while a rule still sends there
    /// (InboxMineOnly, from before Focused existed, when not set yet).
    /// </summary>
    private string View => _host.Settings.InboxView is "all" or "mine" or "focused" ? _host.Settings.InboxView
        : _host.Settings.InboxView is { } v && RuleTabs.Contains(v, StringComparer.OrdinalIgnoreCase) ? v
        : _host.Settings.InboxMineOnly ? "mine" : "all";

    private bool Shows(Crew.Core.State.StateStore.SentToast t, string view) => view switch
    {
        "mine" => Mine(t),
        "focused" => InTab(t, "Focused"),
        _ when Crew.Core.Settings.InboxRule.TabOf(view) is { } tab => InTab(t, tab),
        _ => true,
    };

    private void DrawScope()
    {
        var p = Theme.Current;
        _scope.Background = Theme.B(p.Card2);
        _scope.Children.Clear();
        var tabs = new[] { ("All", "all"), ("Mine", "mine"), ("Focused", "focused") }
            .Concat(RuleTabs.Select(v => (Crew.Core.Settings.InboxRule.TabOf(v)!, v)));
        foreach (var (label, view) in tabs)
        {
            var on = string.Equals(View, view, StringComparison.OrdinalIgnoreCase);
            var b = new Button
            {
                Content = new TextBlock { Text = label, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal },
                Padding = new Thickness(14, 5, 14, 5),
                MinWidth = 0,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
            };
            var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Paint(b, on ? Theme.Soft(p.Accent) : clear, on ? Theme.Soft(p.Accent) : Theme.B(p.Border), Theme.B(p.Border), on ? Theme.B(p.AccentText) : Theme.B(p.Text2), Theme.B(p.Text1), clear, clear);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, view switch { "mine" => "Show only mine", "focused" => "Show focused", "all" => "Show all", _ => "Show " + label });
            b.Click += (_, _) =>
            {
                if (string.Equals(View, view, StringComparison.OrdinalIgnoreCase)) return;
                _host.Settings.InboxView = view;
                _host.Settings.InboxMineOnly = view == "mine";
                var saved = _host.SettingsStore.Load();
                saved.InboxView = view;
                saved.InboxMineOnly = view == "mine";
                _host.SettingsStore.Save(saved);
                _shown = Page;
                DrawScope();
                Render();
            };
            _scope.Children.Add(b);
        }
    }

    /// <summary>
    /// Puts the picked tab's notifications on the page: the kept card of each (built only for a notification never
    /// shown before), under its day's heading. Nothing is rebuilt for a tab switch, a read mark or a rule change.
    /// </summary>
    private void Render()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var toasts = _toasts ??= _host.State.Toasts();
        var view = View;
        var all = view == "all" ? toasts : toasts.Where(t => Shows(t, view)).ToList();
        _drawnNewest = toasts.FirstOrDefault()?.Id ?? 0;
        _markAll.Visibility = all.Any(t => !t.Read) ? Visibility.Visible : Visibility.Collapsed;
        var items = all.Take(_shown).ToList();
        var now = DateTimeOffset.UtcNow;
        var built = 0;
        var next = new List<UIElement>();
        if (items.Count == 0)
            next.Add(Card(Text(view switch
            {
                "mine" => "Nothing about you yet. Changes to your tasks and replies to you show up here; All has the rest of the team's.",
                "focused" => !_host.Settings.InboxRules.Any(r => r.Enabled && r.Actions.Contains(Crew.Core.Settings.InboxRule.Focus))
                    ? "No rule sends anything here yet. Right-click a notification and pick Create rule to send ones like it here."
                    : "Nothing your rules catch yet. Notifications they match show up here.",
                _ when Crew.Core.Settings.InboxRule.TabOf(view) is { } tab => $"Nothing your rules send to {tab} yet. Notifications they match show up here.",
                _ => "No notifications yet. Changes to your team's issues show up here as Crew notifies you.",
            }, "BodyTextBlockStyle", Theme.B(Theme.Current.Text2))));
        // One timeline, newest first, by day: read or not (unread rows keep their dot), so what just came is on top
        // even when its Windows toast was clicked (which marks it read).
        foreach (var day in items.GroupBy(t => t.At.ToLocalTime().Date))
        {
            var label = day.Key == DateTime.Today ? "Today" : day.Key == DateTime.Today.AddDays(-1) ? "Yesterday" : day.Key.ToString("dddd d MMMM");
            var fresh = day.Count(t => !t.Read);
            var head = Text(fresh > 0 ? $"{label} · {fresh} new" : label, "BodyStrongTextBlockStyle", Theme.B(Theme.Current.Text2));
            head.Margin = new Thickness(2, next.Count == 0 ? 0 : 10, 0, 0);
            next.Add(head);
            foreach (var t in day)
            {
                if (!_rows.TryGetValue(t.Id, out var row)) { _rows[t.Id] = row = Row(t); built++; }
                if (row.IsNew == t.Read) SetNew(row, !t.Read); // read elsewhere (its toast, Mark all read)
                row.Important.Visibility = Ruled(t).Important ? Visibility.Visible : Visibility.Collapsed; // a rule may have changed
                row.Ago.Text = BoardView.Ago(t.At, now);
                next.Add(row.Card);
            }
        }
        if (all.Count > items.Count)
        {
            if (_older is null)
            {
                _older = CrewButton("\uE70D", "Show older", text: true);
                _older.HorizontalAlignment = HorizontalAlignment.Center;
                _older.Click += (_, _) => { _shown += Page; Render(); };
            }
            next.Add(_older);
        }
        // Notifications that left the Inbox (older than 30 days): their cards go too.
        if (_rows.Count > toasts.Count)
        {
            var ids = toasts.Select(t => t.Id).ToHashSet();
            foreach (var id in _rows.Keys.Where(id => !ids.Contains(id)).ToList()) _rows.Remove(id);
        }
        if (!_list.Children.SequenceEqual(next)) // same cards in the same order (e.g. one marked read): leave the page alone
        {
            _list.Children.Clear();
            foreach (var e in next) _list.Children.Add(e);
        }
        Log.Write($"timing: inbox {view} arranged {items.Count} rows ({built} built) in {sw.ElapsedMilliseconds} ms");
    }

    /// <summary>A card's "new" look: the dot, the bold title and its READ button, changed in place.</summary>
    private static void SetNew(RowView row, bool isNew)
    {
        row.IsNew = isNew;
        row.Dot.Background = isNew ? Theme.B(Theme.Current.Accent) : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        row.Title.FontWeight = isNew ? FontWeights.SemiBold : FontWeights.Normal;
        row.Read.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
    }

    private static readonly System.Text.RegularExpressions.Regex Keys = new(@"\b[A-Z][A-Z0-9]+-\d+\b");
    private static readonly System.Text.RegularExpressions.Regex Move = new(@": (?<from>[^:→]+?) → (?<to>.+)$");
    private static readonly System.Text.RegularExpressions.Regex People = new(
        @"^(?<p>.+?) (?=started |moved |replied on |commented on |unassigned from |finished reviewing |couldn't review )|moved (?<p>.+?)'s |assigned to (?<p>.+)$");

    /// <summary>
    /// The title with its main parts in the palette's colours: people in the accent colour, issue keys in the info
    /// colour, and a move's statuses each in their own status colour ("In Progress → In Review").
    /// </summary>
    private static void ColorTitle(TextBlock block, string text)
    {
        var spans = new List<(int Start, int Length, Microsoft.UI.Xaml.Media.Brush Brush)>();
        foreach (System.Text.RegularExpressions.Match m in People.Matches(text))
            if (m.Groups["p"].Success) spans.Add((m.Groups["p"].Index, m.Groups["p"].Length, Theme.B(Theme.Current.AccentText)));
        foreach (System.Text.RegularExpressions.Match m in Keys.Matches(text))
            spans.Add((m.Index, m.Length, Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.Info)));
        if (Move.Match(text) is { Success: true } mv)
            foreach (var g in new[] { mv.Groups["from"], mv.Groups["to"] })
                spans.Add((g.Index, g.Length, Crew.App.Services.Theme.B(Crew.App.Services.Theme.Status(g.Value.Trim()))));
        var at = 0;
        foreach (var (start, length, brush) in spans.OrderBy(x => x.Start))
        {
            if (start < at) continue; // overlapping: the first wins
            if (start > at) block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text[at..start] });
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text.Substring(start, length), Foreground = brush });
            at = start + length;
        }
        if (at < text.Length) block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text[at..] });
    }

    private static readonly string ReadGlyph = "";

    /// <summary>
    /// A row's action (READ, and widgets' buttons): icon and upper-case text, lit only while the mouse is on it.
    /// Not a Button: a button inside a clickable card lit up together with the card (two highlights). This one is
    /// drawn here, and while the mouse is over it only it is lit (Pressable's "own" keeps the card normal).
    /// </summary>
    private static Border RowAction(UIElement icon, string text, Action onClick)
    {
        var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var b = new Border
        {
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    icon,
                    new TextBlock { Text = text.ToUpperInvariant(), FontSize = 12.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 50 },
                },
            },
            Padding = new Thickness(14, 6, 16, 6),
            CornerRadius = new CornerRadius(4),
            Background = clear,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, text);
        b.PointerEntered += (_, _) => b.Background = Theme.B(Theme.Current.Border);
        b.PointerExited += (_, _) => b.Background = clear;
        b.PointerPressed += (_, e) => { e.Handled = true; b.Background = Theme.B(Theme.Current.Text3, 0x60); }; // not a card press
        // READ redraws the list this row is in: run it after the pointer event (see AfterPointerEvent).
        b.PointerReleased += (_, e) => { e.Handled = true; b.Background = clear; AfterPointerEvent(onClick); };
        return b;
    }

    /// <summary>Builds a notification's card, once (see <see cref="_rows"/>); its "new" look is set by SetNew.</summary>
    private RowView Row(Crew.Core.State.StateStore.SentToast t)
    {
        RowView row = null!; // set below, once its parts exist
        var dot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 7, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
        ColorTitle(title, t.Title);
        var body = Text(t.Body, "BodyTextBlockStyle", Theme.B(Theme.Current.Text2));
        body.TextWrapping = TextWrapping.Wrap;
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        // What a click opens: an issue (its key), a pull request ("pr:repo#n", a Claude review or a failed merge), or a
        // Settings section ("settings:General": a Crew update, by its Update button).
        var pr = Crew.Core.Git.ReviewNotice.ParsePr(t.IssueKey);
        var section = Crew.Core.Changes.InboxTarget.SettingsSection(t.IssueKey);
        var brief = t.IssueKey == Crew.Core.Changes.InboxTarget.Actions; // the daily brief: Home's Actions panel
        var thread = Crew.Core.Changes.InboxTarget.ParseThread(t.IssueKey); // an Ask Claude thread: the Git tab
        var issueKey = pr is null && section is null && !brief && thread is null ? t.IssueKey : null;
        if ((pr is { } shown ? Crew.Core.Git.ReviewNotice.Label(shown) : section is not null ? "Settings" : brief ? "Actions" : thread is not null ? "Ask Claude" : issueKey) is { } key)
        {
            var k = Text(key, "CaptionTextBlockStyle");
            k.Foreground = Theme.B(Theme.Current.AccentText);
            k.FontWeight = FontWeights.SemiBold;
            meta.Children.Add(k);
        }
        var ago = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text3)); // set on each arrange
        meta.Children.Add(ago);
        // A rule's Mark as important: a flag in the accent colour, shown or hidden on each arrange.
        var accent = Theme.B(Theme.Current.Accent);
        var important = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Visibility = Visibility.Collapsed,
            Children =
            {
                new FontIcon { Glyph = "\uE7C1", FontSize = 11, Foreground = accent, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "Important", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = accent, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        meta.Children.Insert(0, important);
        var text = new StackPanel { Spacing = 3, Children = { title } };
        if (t.Body.Trim().Length > 0) text.Children.Add(body);
        text.Children.Add(meta);

        // "Read" clears the mark without opening anything; shown only while the notification is new.
        // Not a Button: a button inside a clickable card lit up together with the card (two highlights). This one
        // is drawn here, and while the mouse is over it only it is lit (Pressable's "own" keeps the card normal).
        var read = RowAction(new FontIcon { Glyph = ReadGlyph, FontSize = 13 }, "Read", () => MarkRead());
        // Widgets' buttons for notifications (place "inbox"), next to READ: only those for this kind of notification.
        var kind = NotificationKinds.Of(t.Title);
        var widgetRow = new WidgetButtonRow(ButtonPlaces.Inbox, () => new InboxClick(
                new InboxNotification(t.Id, t.Title, t.Body, issueKey, t.At, kind), issueKey is { } about ? WidgetHost.IssueOf(about) : null),
            (b, click) => RowAction(WidgetButtonRow.IconOf(b, 13), b.Label, () => { MarkRead(); click(); }), live: false, where: b => b.ShowsOn(kind));
        var widgets = widgetRow.Root;
        widgets.VerticalAlignment = VerticalAlignment.Center;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { widgets, read } };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(dot);
        grid.Children.Add(text);
        grid.Children.Add(actions);
        var card = Card(grid);
        card.Padding = new Thickness(14, 12, 16, 12);
        // Opening a notification clears its mark (its card changes in place); one about an issue also opens it in the
        // side panel over the list (not Jira, not a new tab). The day's "new" count and Mark all read follow on the next turn, after the click.
        void MarkRead()
        {
            if (!row.IsNew) return;
            _host.State.MarkToastRead(t.Id);
            SetNew(row, false);
            _toasts = null;
            QueueRender();
        }
        Pressable(card, () =>
        {
            MarkRead();
            if (pr is { } openPr) App.OpenPrInPanel(openPr.Repo, openPr.Number);
            else if (section is { } go) App.ShowSettings(go);
            else if (brief) App.ShowActions();
            else if (thread is { } th) App.OpenGitThread(th.Repo, th.Id);
            else if (issueKey is { } open) OpenIssue(open, card); // in the side panel, not a new tab
        }, read, widgets);
        if (issueKey is not null) _issueCards.Add(card);
        // Right-click: a rule for notifications like this one: a new rule in Settings → Notifications with its words
        // filled in from it; picking what it does there saves it.
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("Create rule", "\uE71C", () =>
        {
            SettingsPage.PendingRule = new Crew.Core.Settings.InboxRule(Crew.Core.Changes.InboxRules.Suggest(t.Title));
            App.ShowSettings("Rules");
        }));
        card.ContextFlyout = menu;
        row = new RowView { Card = card, Dot = dot, Title = title, Ago = ago, Read = read, Important = important, Widgets = widgetRow };
        SetNew(row, !t.Read); // new until opened here (or "Mark all read")
        return row;
    }
}
