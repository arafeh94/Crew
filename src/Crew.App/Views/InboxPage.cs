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

    /// <summary>Clears every "new" mark at once; shown only while some are left.</summary>
    private readonly Button _markAll = CrewButton("", "Mark all read", text: true);

    public InboxPage()
    {
        var header = Text("Inbox", "TitleTextBlockStyle");
        var note = Text("The notifications Crew showed on Windows, newest first.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        _markAll.Click += (_, _) =>
        {
            // With Mine or Focused on, only those: the others stay new for when you look at All.
            if (View != "all") foreach (var t in _host.State.Toasts().Where(t => !t.Read && Shows(t))) _host.State.MarkToastRead(t.Id);
            else _host.State.MarkToastRead(null);
            QueueRender();
        };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _markAll.VerticalAlignment = VerticalAlignment.Center;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { _scope, _markAll } };
        Grid.SetColumn(tools, 1);
        top.Children.Add(new StackPanel { Spacing = 4, Children = { header, note } });
        top.Children.Add(tools);
        DrawScope();
        Root = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 16, Padding = new Thickness(24, 16, 24, 24), Children = { top, _list } },
        };
        _seenBefore = _host.State.InboxSeen();
        // Many notifications can arrive in one poll: redraw once for all of them.
        Action kept = () => App.RunOnUi(QueueRender);
        Action buttons = () =>
        {
            var now = WidgetHost.Instance.Buttons(ButtonPlaces.Inbox).Select(x => x.Button).ToList();
            if (now.SequenceEqual(_inboxButtons)) return;
            _inboxButtons = now;
            QueueRender();
        };
        // Rules saved in Settings change what Focused holds.
        Action reloaded = () => App.RunOnUi(() => { DrawScope(); QueueRender(); });
        Toasts.Kept += kept;
        WidgetHost.Instance.ButtonsChanged += buttons;
        _host.SettingsReloaded += reloaded;
        _unhook = () => { Toasts.Kept -= kept; WidgetHost.Instance.ButtonsChanged -= buttons; _host.SettingsReloaded -= reloaded; };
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
        QueueRender();
    }

    // ---- All | Mine | Focused ----
    // A switch: the picked one filled with the accent's soft colour, the others plain. Remembered in settings.
    private readonly StackPanel _scope = new() { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(2), CornerRadius = new CornerRadius(8) };

    /// <summary>Yours: about your own task, or a comment answering or @mentioning you (<see cref="Crew.Core.Changes.InboxMine"/>).</summary>
    private bool Mine(Crew.Core.State.StateStore.SentToast t) =>
        Crew.Core.Changes.InboxMine.IsMine(t.Title, _host.Settings.Me()?.DisplayName ?? _host.Settings.MyDisplayName);

    /// <summary>Sent to Focused by one of the Inbox rules (Settings → Rules).</summary>
    private bool Focused(Crew.Core.State.StateStore.SentToast t) =>
        Crew.Core.Changes.InboxRules.IsFocused(t.Title, t.Body, _host.Settings.InboxRules);

    /// <summary>The tab picked: all, mine or focused (InboxMineOnly, from before Focused existed, when not set yet).</summary>
    private string View => _host.Settings.InboxView is "all" or "mine" or "focused" ? _host.Settings.InboxView : _host.Settings.InboxMineOnly ? "mine" : "all";

    private bool Shows(Crew.Core.State.StateStore.SentToast t) => View switch { "mine" => Mine(t), "focused" => Focused(t), _ => true };

    private void DrawScope()
    {
        var p = Theme.Current;
        _scope.Background = Theme.B(p.Card2);
        _scope.Children.Clear();
        foreach (var (label, view) in new[] { ("All", "all"), ("Mine", "mine"), ("Focused", "focused") })
        {
            var on = View == view;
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
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, view switch { "mine" => "Show only mine", "focused" => "Show focused", _ => "Show all" });
            b.Click += (_, _) =>
            {
                if (View == view) return;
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

    private void Render()
    {
        _list.Children.Clear();
        var all = _host.State.Toasts();
        if (View != "all") all = all.Where(Shows).ToList();
        _drawnNewest = all.FirstOrDefault()?.Id ?? 0;
        _markAll.Visibility = all.Any(t => !t.Read) ? Visibility.Visible : Visibility.Collapsed;
        var items = all.Take(_shown).ToList();
        if (items.Count == 0)
        {
            _list.Children.Add(Card(Text(View switch
            {
                "mine" => "Nothing about you yet. Changes to your tasks and replies to you show up here; All has the rest of the team's.",
                "focused" => _host.Settings.InboxRules.Count == 0
                    ? "No rules yet. Right-click a notification and pick Create rule to send ones like it here."
                    : "Nothing your rules catch yet. Notifications they match show up here.",
                _ => "No notifications yet. Changes to your team's issues show up here as Crew notifies you.",
            }, "BodyTextBlockStyle", "TextFillColorSecondaryBrush")));
            return;
        }
        var now = DateTimeOffset.UtcNow;
        void Head(string label)
        {
            var head = Text(label, "BodyStrongTextBlockStyle", "TextFillColorSecondaryBrush");
            head.Margin = new Thickness(2, _list.Children.Count == 0 ? 0 : 10, 0, 0);
            _list.Children.Add(head);
        }
        // One timeline, newest first, by day: read or not (unread rows keep their dot), so what just came is on top
        // even when its Windows toast was clicked (which marks it read).
        foreach (var day in items.GroupBy(t => t.At.ToLocalTime().Date))
        {
            var label = day.Key == DateTime.Today ? "Today" : day.Key == DateTime.Today.AddDays(-1) ? "Yesterday" : day.Key.ToString("dddd d MMMM");
            var fresh = day.Count(t => !t.Read);
            Head(fresh > 0 ? $"{label} · {fresh} new" : label);
            foreach (var t in day) _list.Children.Add(Row(t, now));
        }
        if (all.Count > items.Count)
        {
            var older = CrewButton("", "Show older", text: true);
            older.HorizontalAlignment = HorizontalAlignment.Center;
            older.Click += (_, _) => { _shown += Page; Render(); };
            _list.Children.Add(older);
        }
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
            if (m.Groups["p"].Success) spans.Add((m.Groups["p"].Index, m.Groups["p"].Length, Brush("AccentTextFillColorPrimaryBrush")));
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
        b.PointerReleased += (_, e) => { e.Handled = true; b.Background = clear; onClick(); };
        return b;
    }

    private UIElement Row(Crew.Core.State.StateStore.SentToast t, DateTimeOffset now)
    {
        var isNew = !t.Read; // new until opened here (or "Mark all read")
        var dot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 7, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = isNew ? Brush("AccentFillColorDefaultBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        var title = new TextBlock { FontWeight = isNew ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap };
        ColorTitle(title, t.Title);
        var body = Text(t.Body, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        body.TextWrapping = TextWrapping.Wrap;
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        // What a click opens: an issue (its key), a pull request ("pr:repo#n", a Claude review or a failed merge), or a
        // Settings section ("settings:General": a Crew update, by its Update button).
        var pr = Crew.Core.Git.ReviewNotice.ParsePr(t.IssueKey);
        var section = Crew.Core.Changes.InboxTarget.SettingsSection(t.IssueKey);
        var issueKey = pr is null && section is null ? t.IssueKey : null;
        if ((pr is { } shown ? Crew.Core.Git.ReviewNotice.Label(shown) : section is not null ? "Settings" : issueKey) is { } key)
        {
            var k = Text(key, "CaptionTextBlockStyle");
            k.Foreground = Brush("AccentTextFillColorPrimaryBrush");
            k.FontWeight = FontWeights.SemiBold;
            meta.Children.Add(k);
        }
        meta.Children.Add(Text(BoardView.Ago(t.At, now), "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
        var text = new StackPanel { Spacing = 3, Children = { title } };
        if (t.Body.Trim().Length > 0) text.Children.Add(body);
        text.Children.Add(meta);

        // "Read" clears the mark without opening anything; shown only while the notification is new.
        // Not a Button: a button inside a clickable card lit up together with the card (two highlights). This one
        // is drawn here, and while the mouse is over it only it is lit (Pressable's "own" keeps the card normal).
        var read = RowAction(new FontIcon { Glyph = ReadGlyph, FontSize = 13 }, "Read", () => MarkRead());
        read.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
        // Widgets' buttons for notifications (place "inbox"), next to READ: only those for this kind of notification.
        var kind = NotificationKinds.Of(t.Title);
        var widgets = new WidgetButtonRow(ButtonPlaces.Inbox, () => new InboxClick(
                new InboxNotification(t.Id, t.Title, t.Body, issueKey, t.At, kind), issueKey is { } about ? WidgetHost.IssueOf(about) : null),
            (b, click) => RowAction(WidgetButtonRow.IconOf(b, 13), b.Label, () => { MarkRead(); click(); }), live: false, where: b => b.ShowsOn(kind)).Root;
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
        // Opening a notification clears its mark; one about an issue also opens it in a Crew tab (not Jira).
        // Read: it moves down among the read ones, and the next new one slides into its place (under the mouse).
        void MarkRead()
        {
            if (!isNew) return;
            _host.State.MarkToastRead(t.Id);
            isNew = false;
            Render();
        }
        Pressable(card, () =>
        {
            MarkRead();
            if (pr is { } openPr) App.OpenPrInPanel(openPr.Repo, openPr.Number);
            else if (section is { } go) App.ShowSettings(go);
            else if (issueKey is { } open) App.OpenIssue(open);
        }, read, widgets);
        // Right-click: a rule that sends notifications like this one to Focused (Settings → Rules, filled in from it).
        var menu = new MenuFlyout();
        var createRule = new MenuFlyoutItem { Text = "Create rule", Icon = new FontIcon { Glyph = "\uE71C" } };
        createRule.Click += (_, _) =>
        {
            SettingsPage.PendingRule = new Crew.Core.Settings.InboxRule(Crew.Core.Changes.InboxRules.Suggest(t.Title));
            App.ShowSettings("Rules");
        };
        menu.Items.Add(createRule);
        card.ContextFlyout = menu;
        return card;
    }
}
