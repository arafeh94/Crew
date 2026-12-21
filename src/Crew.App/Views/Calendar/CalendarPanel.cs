using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The title bar's calendar (a dropdown under the calendar button, the chats' size and look): Today, Tomorrow or the
/// Week as a list of meetings (<see cref="MeetingRow"/>), a now-line between the past and what's next, a meeting's
/// details opening under its row; Connect the first time; "Couldn't read" with Retry when a read failed and Crew has no
/// copy. Reads Outlook when it opens (unless it read in the last minute) and at most every 5 minutes while it's open;
/// each meeting's row is built once and changed in place.
/// </summary>
internal sealed class CalendarPanel : ICalendarView
{
    private static readonly (string Glyph, string Label)[] Spans =
        [(CalendarGlyphs.Today, "Today"), (CalendarGlyphs.Tomorrow, "Tomorrow"), (CalendarGlyphs.Week, "Week")];

    /// <summary>Rows kept for the segments not on show.</summary>
    private const int KeepRows = 200;

    private readonly Grid _root;
    private readonly Grid _page = new() { RowSpacing = 10 };
    private readonly StackPanel _headerActions = new() { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _date;
    private readonly Segments _spans;
    private readonly StackPanel _list = new() { Spacing = 4 };
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _skeleton = new() { Spacing = 14, Margin = new Thickness(10, 6, 10, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _empty;
    private readonly CalendarFailed _failed;
    private readonly CalendarConnect _connect = new();
    private readonly FrameworkElement _nowLine = NowLine();
    private readonly Dictionary<string, MeetingRow> _rows = [];
    private readonly Dictionary<DateOnly, TextBlock> _days = [];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private CalendarRange? _shown;
    private int _reading;

    public CalendarPanel()
    {
        var t = Theme.Current;
        var title = new TextBlock { Text = "Calendar", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), VerticalAlignment = VerticalAlignment.Center };
        _date = new TextBlock { FontSize = 12.5, Foreground = Theme.B(t.Text3), VerticalAlignment = VerticalAlignment.Center };
        var header = new Grid { MinHeight = 32, Margin = new Thickness(4, 0, 0, 0) };
        header.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { title, _date } });
        header.Children.Add(_headerActions);

        _spans = new Segments(Spans, new Thickness(0));
        _spans.Picked += span => { _ = ShowAsync(opening: true); };

        _empty = new TextBlock { Text = "No meetings", FontSize = 12.5, Foreground = Theme.B(t.Text3), Margin = new Thickness(12, 8, 12, 0), Visibility = Visibility.Collapsed };
        _failed = new CalendarFailed(() => ShowAsync(opening: true));
        for (var i = 0; i < 4; i++) _skeleton.Children.Add(SkeletonRow());
        _scroll = new ScrollViewer
        {
            // Room on the right for the bar, so it never lies over a meeting's words or buttons.
            Content = new StackPanel { Padding = new Thickness(0, 0, 10, 0), Children = { _skeleton, _empty, _failed.Root, _list } },
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        _page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_spans.Root, 1);
        Grid.SetRow(_scroll, 2);
        _page.Children.Add(header);
        _page.Children.Add(_spans.Root);
        _page.Children.Add(_scroll);

        _root = new Grid
        {
            Width = 360,
            Height = 560,
            Padding = new Thickness(8, 14, 8, 10),
            Background = Theme.B(t.Card),
            Children = { _page, _connect.Root },
        };
        _clock.Tick += (_, _) => Tick();
        ShowState();
    }

    public FrameworkElement Root => _root;

    /// <summary>The dropdown is open.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>A header button (Open in a tab).</summary>
    public void AddAction(Button b) => _headerActions.Children.Add(b);

    /// <summary>The dropdown opened: the range picked last, read now unless read in the last minute.</summary>
    public void Opened()
    {
        IsOpen = true;
        _clock.Start();
        if (ShowState()) _ = ShowAsync(opening: true);
    }

    public void Closed()
    {
        IsOpen = false;
        _clock.Stop();
    }

    public void StateChanged()
    {
        var was = _page.Visibility == Visibility.Visible;
        if (ShowState() && IsOpen && (!was || _shown is null)) _ = ShowAsync(opening: true);
    }

    public void Patched(CalendarEvent e)
    {
        if (_rows.TryGetValue(e.Id, out var row)) row.Update(e, DateTimeOffset.Now);
    }

    /// <summary>The range the segments pick, for today.</summary>
    private static CalendarRange Range(int span, DateTimeOffset now)
    {
        var zone = TeamsCalendar.Zone;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return span switch
        {
            1 => CalendarRange.Day(today.AddDays(1), zone),
            2 => CalendarRange.Week(today, zone),
            _ => CalendarRange.Day(today, zone),
        };
    }

    /// <summary>Shows the picked range: the copy Crew has at once (skeleton rows when none), then Outlook's when it's due.</summary>
    private async Task ShowAsync(bool opening)
    {
        var range = Range(_spans.Selected, DateTimeOffset.Now);
        var changedRange = _shown?.Key != range.Key;
        _shown = range;
        _date.Text = range.Span == CalendarSpan.Week
            ? $"{range.First:d MMM}–{range.First.AddDays(6):d MMM}"
            : $"{range.First:ddd d MMM}";
        var had = TeamsCalendar.Instance.Cached(range);
        if (had is { } copy) Show(copy.Events, scrollToToday: changedRange);
        else Loading(true);
        var mine = Interlocked.Increment(ref _reading);
        var read = await TeamsCalendar.Instance.ReadAsync(range, opening);
        if (mine != _reading || _shown?.Key != range.Key) return; // another range was picked meanwhile
        Loading(false);
        if (read.Ok)
        {
            Show(read.Value!, scrollToToday: had is null);
            return;
        }
        // No copy: "Couldn't read" with Retry, not "No meetings". Connect or Settings show in its place when that's
        // the cause; a refresh that failed keeps the copy quietly (it tries again in 5 minutes).
        if (had is null) Show([], scrollToToday: false, failed: true);
        var blocked = !ShowState() || read.Problem is ChatProblem.NeedsSignIn or ChatProblem.SignedOut or ChatProblem.Forbidden;
        if (!blocked && opening) Toast(_root, read.Error ?? "Couldn't read your calendar.", error: true);
    }

    private void Loading(bool on)
    {
        _skeleton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on)
        {
            _empty.Visibility = Visibility.Collapsed;
            _failed.On = false;
            _list.Visibility = Visibility.Collapsed;
        }
        else _list.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Puts a range's meetings on the list: each meeting's row kept by its id (built the first time, changed in place
    /// when it changed), day headings on the week, the now-line on today; only the order is set again.
    /// <paramref name="failed"/>: none, because the read failed (not "No meetings").
    /// </summary>
    private void Show(IReadOnlyList<CalendarEvent> events, bool scrollToToday, bool failed = false)
    {
        var watch = Stopwatch.StartNew();
        var now = DateTimeOffset.Now;
        var zone = TeamsCalendar.Zone;
        var built = 0;
        var ordered = CalendarAgenda.Ordered(events);
        var seq = new List<UIElement>();
        var week = _shown?.Span == CalendarSpan.Week;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        FrameworkElement? todayHead = null;
        var first = _shown?.First ?? today;
        // Under the day it starts; one that began before the range (last night's, a week-long one) under its first day.
        foreach (var day in ordered.GroupBy(e => Max(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.Start, zone).DateTime), first)))
        {
            if (week)
            {
                var head = DayHead(day.Key, today);
                seq.Add(head);
                if (day.Key == today) todayHead = head;
            }
            var list = day.ToList();
            var nowAt = day.Key == today ? CalendarAgenda.NowIndex(list, now) : -1;
            for (var i = 0; i < list.Count; i++)
            {
                if (i == nowAt) seq.Add(_nowLine);
                seq.Add(Row(list[i], now, ref built).Root);
            }
            if (nowAt == list.Count) seq.Add(_nowLine);
        }
        ChatThreadView.Arrange(_list, seq);
        // Rows of the other segments stay for the way back (a meeting's row is the same in Today and Week); past a
        // few weeks' worth, only the ones on show.
        if (_rows.Count > KeepRows)
            foreach (var gone in _rows.Where(r => !seq.Contains(r.Value.Root)).Select(r => r.Key).ToList()) _rows.Remove(gone);
        _empty.Visibility = events.Count == 0 && !failed ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = week ? "No meetings this week" : "No meetings";
        _failed.On = failed;
        if (scrollToToday)
        {
            // The week at today; today at the now-line, with the last meeting that ended above it; else the top.
            if (todayHead is not null) todayHead.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            else if (seq.Contains(_nowLine)) _nowLine.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.25, AnimationDesired = false });
            else _scroll.ChangeView(null, 0, null, true);
        }
        if (built > 0) Log.Write($"timing: calendar dropdown {events.Count} meetings ({built} built) in {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>The meeting's kept row, changed in place if the meeting changed; built the first time it shows.</summary>
    private MeetingRow Row(CalendarEvent e, DateTimeOffset now, ref int built)
    {
        if (_rows.TryGetValue(e.Id, out var row))
        {
            if (!row.Event.SameAs(e)) row.Update(e, now);
            return row;
        }
        built++;
        row = new MeetingRow(e, Toggle);
        _rows[e.Id] = row;
        return row;
    }

    /// <summary>A row's click: its details open under it; any other open one closes (one at a time).</summary>
    private void Toggle(MeetingRow row)
    {
        var open = !row.Open;
        foreach (var other in _rows.Values.Where(r => r != row && r.Open)) other.ShowDetails(false);
        row.ShowDetails(open);
        if (open) row.Root.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.1 });
    }

    /// <summary>"Today · Mon 21 Dec": a day's heading on the week, kept per day.</summary>
    private TextBlock DayHead(DateOnly day, DateOnly today)
    {
        if (!_days.TryGetValue(day, out var head))
        {
            head = ChatSession.Caps("");
            head.Margin = new Thickness(10, 10, 0, 2);
            _days[day] = head;
        }
        var words = day == today ? $"Today · {day:ddd d MMM}" : day == today.AddDays(1) ? $"Tomorrow · {day:ddd d MMM}" : $"{day:dddd d MMM}";
        head.Text = words.ToUpperInvariant();
        head.Foreground = Theme.B(day == today ? Theme.Current.AccentText : Theme.Current.Text3);
        return head;
    }

    /// <summary>Every 30 s while open: rows dim as they end, Join comes and goes, the now-line moves; Outlook read when due.</summary>
    private void Tick()
    {
        if (!IsOpen) return;
        var now = DateTimeOffset.Now;
        foreach (var row in _rows.Values) row.Tick(now);
        if (_shown is not { } shown) return;
        if (Range(_spans.Selected, now).Key != shown.Key) _ = ShowAsync(opening: true); // past midnight: the new day
        else if (TeamsCalendar.Instance.Due(shown)) _ = ShowAsync(opening: false); // 5 minutes since Outlook was read
        else if (TeamsCalendar.Instance.Cached(shown) is { } copy) Show(copy.Events, scrollToToday: false); // the now-line moves
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    /// <summary>Connect when the calendar can't show, else the list. True when it works.</summary>
    private bool ShowState()
    {
        var blocked = TeamsCalendar.Instance.Blocked;
        _connect.Show();
        _connect.Root.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
        _page.Visibility = blocked ? Visibility.Collapsed : Visibility.Visible;
        return !blocked;
    }

    /// <summary>The line at the time now: an accent dot and rule between the meetings that ended and the next.</summary>
    internal static FrameworkElement NowLine()
    {
        var accent = Theme.B(Theme.Current.Accent);
        var line = new Grid { Margin = new Thickness(2, 2, 6, 2), Height = 10 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rule = new Border { Height = 2, Background = accent, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(1) };
        Grid.SetColumn(rule, 1);
        line.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = accent, VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(rule);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(line, "Now");
        return line;
    }

    private static Grid SkeletonRow()
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var time = new StackPanel { Spacing = 6, Children = { Bone(40, 12), Bone(30, 10) } };
        var lines = SkeletonLines(2, 10, 0.7);
        lines.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(lines, 1);
        row.Children.Add(time);
        row.Children.Add(lines);
        return row;
    }
}
