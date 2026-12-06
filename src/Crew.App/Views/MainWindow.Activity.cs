using Crew.App.Services;
using Crew.Core.Activity;
using Crew.Core.Settings;
using Crew.Core.State;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Home's Activity feed (right column, under New issue and Actions): day groups, status changes as pills, a quote pill
/// that opens the message, and runs of replies folded into one row (<see cref="ActivityFeed"/>). Every colour is the
/// theme's. Rows are built once per <see cref="ActivityItem.Key"/> and kept: a tab, the people filter or More only
/// re-arranges them, a poll builds only the new ones and changes the rest in place.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>One kept row: its root, the cells that change in place, and what it shows now.</summary>
    private sealed class ActivityRowView(Border root, Grid grid, TextBlock time)
    {
        public Border Root { get; } = root;
        public Grid Grid { get; } = grid;
        public TextBlock Time { get; } = time;
        public string LatestId { get; set; } = "";
        public int Count { get; set; }
    }

    /// <summary>A day heading in the list (an item of its own, so the list stays one virtualised repeater).</summary>
    private sealed record ActivityDayHead(string Label, DateOnly Date);

    private readonly Dictionary<string, ActivityRowView> _activityRows = [];
    private readonly Dictionary<DateOnly, TextBlock> _activityDays = [];
    /// <summary>Rows drawn without the divider under them: the last of each day.</summary>
    private readonly HashSet<string> _activityLastOfDay = [];
    private readonly ItemsRepeater _activityList = new();
    private readonly Button _activityMore = CrewButton("", "More");
    private readonly TextBlock _activityEmpty = new() { Text = "No activity yet.", Margin = new Thickness(0, 16, 0, 8), Visibility = Visibility.Collapsed };
    private Segments? _activityTabs;
    private ActivityTab _activityTab = ActivityTab.All;
    private int _activityShown = ActivityFeed.PageSize;
    /// <summary>The stored events from the last poll (read again only after a poll, not for a tab or filter change).</summary>
    private IReadOnlyList<CrewEvent>? _activityEvents;
    /// <summary>The keys the list shows now, in order: the same list again doesn't touch the repeater.</summary>
    private string _activityShownKeys = "";
    private double _activityNameWidth = 170;
    /// <summary>The change column's width now: its pills shorten their text to fit it (with …) instead of being cut off.</summary>
    private double _activityChangeWidth = 300;
    private bool _activityDrawnOnce;

    private const double ActivityRowHeight = 44;

    /// <summary>The framed panel: header (title, All / Status, people), the list, then More. Also the Activity jump target.</summary>
    private Border ActivityPanel()
    {
        var p = Theme.Current;
        var title = new TextBlock { Text = "Activity", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center };
        _activityTabs = new Segments([("", "All"), ("", "Status")], new Thickness(0));
        _activityTabs.Root.VerticalAlignment = VerticalAlignment.Center;
        _activityTabs.Picked += i =>
        {
            var tab = i == 1 ? ActivityTab.Status : ActivityTab.All;
            if (tab == _activityTab) return;
            _activityTab = tab;
            _activityShown = ActivityFeed.PageSize;
            RenderFeed(read: false);
        };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { _activityTabs.Root, _filter.Root } };
        var header = new Grid { MinHeight = 68, Padding = new Thickness(24, 10, 24, 10), ColumnSpacing = 12, BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 0, 1) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(tools, 1);
        header.Children.Add(title);
        header.Children.Add(tools);

        _activityEmpty.Foreground = Theme.B(p.Text3);
        _activityList.ItemTemplate = new RowFactory(ActivityElement);
        _activityMore.HorizontalAlignment = HorizontalAlignment.Center;
        _activityMore.Margin = new Thickness(0, 12, 0, 0);
        _activityMore.Visibility = Visibility.Collapsed;
        _activityMore.Click += (_, _) =>
        {
            _activityShown = Math.Min(_activityShown + ActivityFeed.PageSize, StateStore.FeedLimit);
            RenderFeed(read: false);
        };
        // Skeleton rows until the first events are read.
        _feed.Children.Clear();
        for (var i = 0; i < 4; i++)
            _feed.Children.Add(new Grid { Height = ActivityRowHeight, Children = { Bone(i % 2 == 0 ? 220 : 160, 12, 4) } });
        var list = new StackPanel { Padding = new Thickness(4, 0, 4, 16), Children = { _feed, _activityEmpty, _activityList, _activityMore } };
        // A narrow column: the name gives up room before the change does; then the change's pills shorten their text.
        list.SizeChanged += (_, e) =>
        {
            var name = Math.Clamp(Math.Round(e.NewSize.Width - 16 - 32 - 56 - 300), 90, 170);
            var change = Math.Max(120, Math.Round(e.NewSize.Width - 16 - 32 - 56 - name));
            if (name == _activityNameWidth && change == _activityChangeWidth) return;
            _activityNameWidth = name;
            _activityChangeWidth = change;
            foreach (var row in _activityRows.Values)
            {
                row.Grid.ColumnDefinitions[1].Width = new GridLength(name);
                if (ChangeCell(row.Grid)?.Tag is Action<double> fit) fit(change);
            }
        };
        return new Border
        {
            Background = Theme.B(p.Page),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = new StackPanel { Children = { header, list } },
        };
    }

    /// <summary>
    /// Brings the feed up to date. <paramref name="read"/>: read the stored events again (after a poll); a tab, the
    /// people filter or More only re-arrange what was read.
    /// </summary>
    private void RenderFeed(bool read = true)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        if (read || _activityEvents is null) _activityEvents = _host.State.RecentEvents(StateStore.FeedLimit);
        var who = _filter.Selected;
        var groupIds = who.StartsWith(GroupTag, StringComparison.Ordinal)
            ? TeamGroups.Members(_host.Settings.Team, who[GroupTag.Length..]).Select(m => m.AccountId).ToHashSet()
            : null;
        // Only the team ticked in Settings: events stored for people since removed from the team stay hidden. Crew's
        // own notices show for everyone.
        var team = _host.Settings.Team.Select(m => m.AccountId).ToHashSet();
        var events = _activityEvents
            .Where(e => e.Kind == EventKind.Notice || team.Contains(e.Member.AccountId))
            .Where(e => who == Everyone || e.Kind == EventKind.Notice || (groupIds is not null ? groupIds.Contains(e.Member.AccountId) : e.Member.AccountId == who));
        var all = ActivityFeed.Fold(events).Where(i => ActivityFeed.Shows(i, _activityTab)).ToList();
        var page = all.Take(_activityShown).ToList();
        var now = DateTimeOffset.UtcNow;

        _feed.Children.Clear(); // the skeleton, once
        _feed.Visibility = Visibility.Collapsed;
        _activityEmpty.Visibility = page.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _activityMore.Visibility = all.Count > page.Count ? Visibility.Visible : Visibility.Collapsed;

        var items = new List<object>();
        _activityLastOfDay.Clear();
        foreach (var day in ActivityFeed.ByDay(page, now, TimeZoneInfo.Local))
        {
            items.Add(new ActivityDayHead(day.Label, day.Date));
            items.AddRange(day.Items);
            _activityLastOfDay.Add(day.Items[^1].Key);
        }
        // Kept rows: what changed in each (a reply folding in, the time) is set in place; new rows are built when shown.
        foreach (var item in page)
            if (_activityRows.TryGetValue(item.Key, out var kept)) UpdateActivityRow(kept, item, now);
        foreach (var o in items)
            if (o is ActivityDayHead d && _activityDays.TryGetValue(d.Date, out var head) && head.Text != d.Label.ToUpperInvariant())
                head.Text = d.Label.ToUpperInvariant(); // "Today" became "Yesterday" overnight

        var keys = string.Join("|", items.Select(o => o is ActivityItem i ? i.Key + (_activityLastOfDay.Contains(i.Key) ? "." : "") : "d" + ((ActivityDayHead)o).Date.DayNumber));
        if (keys != _activityShownKeys)
        {
            _activityShownKeys = keys;
            _activityList.ItemsSource = items; // re-arranges: rows already built are handed back, not built again
        }
        if (!_activityDrawnOnce)
        {
            _activityDrawnOnce = true;
            Log.Write($"timing: activity feed first draw, {page.Count} of {all.Count} rows, {started.ElapsedMilliseconds} ms");
        }
    }

    /// <summary>The repeater's element for an item: the kept one, else built now and kept.</summary>
    private UIElement ActivityElement(object o)
    {
        if (o is ActivityDayHead d)
        {
            if (!_activityDays.TryGetValue(d.Date, out var head))
            {
                head = DescriptionView.Caps(d.Label, Theme.Current.Text3);
                head.Margin = new Thickness(0, 16, 0, 6);
                _activityDays[d.Date] = head;
            }
            return head;
        }
        var item = (ActivityItem)o;
        if (!_activityRows.TryGetValue(item.Key, out var row))
        {
            row = BuildActivityRow(item, DateTimeOffset.UtcNow);
            _activityRows[item.Key] = row;
        }
        row.Root.BorderThickness = new Thickness(0, 0, 0, _activityLastOfDay.Contains(item.Key) ? 0 : 1);
        return row.Root;
    }

    private ActivityRowView BuildActivityRow(ActivityItem item, DateTimeOffset now)
    {
        var p = Theme.Current;
        var e = item.Latest;
        var grid = new Grid { Height = ActivityRowHeight - 6 }; // inside the hover tile, 3 px from the dividers
        // Avatar, name, the change, time: no issue number (the row opens the issue).
        foreach (var w in new[] { 32.0, _activityNameWidth })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) }); // the time, 8 px in from the edge
        var time = new TextBlock { Text = ActivityFeed.Time(e.At, now), FontSize = 12, Foreground = Theme.B(p.Text3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        Grid.SetColumn(time, 3);

        if (e.Kind == EventKind.Notice)
        {
            // Crew's own notice: no issue or person, its text across the row.
            var text = new TextBlock { Text = e.Summary, FontSize = 13, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumnSpan(text, 3);
            grid.Children.Add(text);
        }
        else
        {
            var avatar = Avatar(e.Member.DisplayName, 22);
            avatar.HorizontalAlignment = HorizontalAlignment.Left;
            avatar.VerticalAlignment = VerticalAlignment.Center;
            var name = new TextBlock { Text = e.Member.DisplayName, FontSize = 13, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            Grid.SetColumn(name, 1);
            grid.Children.Add(avatar);
            grid.Children.Add(name);
            grid.Children.Add(ActivityChange(item));
        }
        grid.Children.Add(time);

        // Hover lights a rounded tile set in from the dividers, with room around the avatar and the time; the divider
        // line itself stays full width on the row under it.
        var tile = new Border { Child = grid, Background = Theme.B(p.Page), CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 0, 0, 0), Margin = new Thickness(0, 3, 0, 3) };
        var key = e.IssueKey;
        if (key.Length > 0)
        {
            // The quote pill is its own target: listed, so the row doesn't light up under it.
            var own = grid.Children.OfType<StackPanel>().SelectMany(s => s.Children.OfType<Button>()).Cast<FrameworkElement>().ToArray();
            tile = Pressable(tile, () => OpenIssueTab(key), own);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, $"{key} {e.Member.DisplayName} {item.Verb}".Trim());
        }
        var root = new Border { Child = tile, BorderBrush = Theme.B(p.Border) };
        return new ActivityRowView(root, grid, time) { LatestId = e.HistoryId, Count = item.Count };
    }

    /// <summary>A kept row brought up to date: its time, and its change cell when a reply folded in.</summary>
    private void UpdateActivityRow(ActivityRowView row, ActivityItem item, DateTimeOffset now)
    {
        var time = ActivityFeed.Time(item.Latest.At, now);
        if (row.Time.Text != time) row.Time.Text = time;
        if (row.LatestId == item.Latest.HistoryId && row.Count == item.Count) return;
        row.LatestId = item.Latest.HistoryId;
        row.Count = item.Count;
        if (ChangeCell(row.Grid) is { } old) row.Grid.Children.Remove(old);
        row.Grid.Children.Add(ActivityChange(item));
    }

    private static StackPanel? ChangeCell(Grid row) => row.Children.OfType<StackPanel>().FirstOrDefault(s => Grid.GetColumn(s) == 2);

    private static double MeasuredWidth(UIElement element)
    {
        element.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return element.DesiredSize.Width;
    }

    /// <summary>Caps a pill's text at <paramref name="max"/> pixels (it ends in … past that).</summary>
    private static void FitPill(FrameworkElement pill, double max)
    {
        var inner = pill is Button { Content: FrameworkElement c } ? c : pill;
        var text = inner switch
        {
            Border { Child: TextBlock t } => t,
            Border { Child: Panel panel } => panel.Children.OfType<TextBlock>().LastOrDefault(),
            _ => null,
        };
        if (text is not null) text.MaxWidth = Math.Max(36, Math.Floor(max));
    }

    /// <summary>
    /// The change, after the person: status from → to as pills, an Assigned pill, or the verb and a clickable quote
    /// pill (it opens the issue at that comment) with its "+N".
    /// </summary>
    private StackPanel ActivityChange(ActivityItem item)
    {
        var p = Theme.Current;
        var e = item.Latest;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(panel, 2);
        TextBlock Verb(string text) => new() { Text = text, FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };

        if (item.IsStatus)
        {
            if (e.From is { Length: > 0 } from)
            {
                panel.Children.Add(StatusPill(from));
                panel.Children.Add(new FontIcon { Glyph = "", FontSize = 10, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center });
            }
            else panel.Children.Add(Verb(item.Verb));
            var to = StatusPill(e.To ?? "?");
            panel.Children.Add(to);
            // Both pills share the room: each up to half of it, less the arrow, the gaps and its own padding.
            var pills = panel.Children.OfType<Border>().ToList();
            var other = e.From is { Length: > 0 } ? 26.0 : MeasuredWidth(panel.Children[0]) + 8;
            panel.Tag = (Action<double>)(width =>
            {
                foreach (var pill in pills) FitPill(pill, Math.Min(140, (width - other) / pills.Count - 20));
            });
        }
        else if (e.Kind is EventKind.Assigned or EventKind.Unassigned)
            panel.Children.Add(NeutralPill("", item.Verb)); // contact
        else if (item.IsMessage)
        {
            var quote = item.Quote;
            panel.Children.Add(Verb(quote is null && ActivityFeed.FoldLabel(item) is { } times ? $"{item.Verb} {times}" : item.Verb));
            if (quote is not null)
            {
                var pill = Style(new Button
                {
                    Content = NeutralPill("", quote), // comment
                    Padding = new Thickness(0),
                    MinHeight = 0,
                    CornerRadius = new CornerRadius(11),
                    BorderThickness = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                }, ButtonKind.Text);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pill, "Open the message " + quote);
                var key = e.IssueKey;
                var comment = item.CommentId;
                pill.Click += (_, _) => OpenIssueTab(key, focusComment: comment);
                panel.Children.Add(pill);
                var fold = ActivityFeed.FoldLabel(item) is { } more ? NeutralPill(null, more) : null;
                if (fold is not null) panel.Children.Add(fold);
                // The quote takes what the verb and the "+N" leave, less its icon and padding.
                var verbWidth = MeasuredWidth(panel.Children[0]) + 8 + (fold is null ? 0 : MeasuredWidth(fold) + 8);
                panel.Tag = (Action<double>)(width => FitPill(pill, width - verbWidth - 37));
            }
        }
        (panel.Tag as Action<double>)?.Invoke(_activityChangeWidth);
        return panel;
    }
}
