using System.Diagnostics;
using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;
using TextDecorations = Windows.UI.Text.TextDecorations;

namespace Crew.App.Views;

/// <summary>
/// The Calendar tab: a day or a week as a time grid (an hour per 48 px, an all-day row, a now-line on today), each
/// meeting a block sized by its length and set side by side with the ones it overlaps; Today, previous / next and a
/// date picker to move; a meeting's details in a side panel (<see cref="MeetingDetails"/>, with Join); "Couldn't read"
/// with Retry when a read failed and Crew has no copy. Each block is built once, kept by its meeting and day, and moved
/// or changed in place on a refresh. Reads Outlook when it comes to the front (unless read in the last minute) and at
/// most every 5 minutes while it's in front.
/// </summary>
internal sealed class CalendarPage : ICalendarView
{
    private const double HourHeight = 48;
    private const double Gutter = 56;
    private const int Days = CalendarRange.WeekDays;

    /// <summary>Blocks and chips kept for the weeks gone through.</summary>
    private const int KeepElements = 400;

    private readonly Grid _root = new();
    private readonly Grid _columns = new();
    private readonly TextBlock _title;
    private readonly CalendarDatePicker _pick = DateBox("Pick a date", minWidth: 150);
    private readonly Segments _spans;
    private readonly Grid _heads = new();
    private readonly Grid _allDay = new() { MinHeight = 0 };
    private readonly Grid _grid = new();
    private readonly ScrollViewer _scroll;
    private readonly DayColumn[] _days = new DayColumn[Days];
    private readonly Dictionary<string, Block> _blocks = [];
    private readonly Dictionary<string, Button> _chips = [];
    private readonly FrameworkElement _nowLine;
    private readonly Border _detailsColumn;
    private readonly Border _detailsRule;
    private readonly TextBlock _detailsTitle;
    private readonly StackPanel _detailsAnswer = MeetingText.Answer();
    private readonly Button _detailsJoin = ChatSession.JoinButton();
    private readonly MeetingDetails _details = new();
    private readonly StackPanel _skeleton;
    private readonly CalendarFailed _failed;
    private readonly CalendarConnect _connect = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private DateOnly _day = CalendarRange.Today(DateTimeOffset.Now, TeamsCalendar.Zone);
    private CalendarRange? _range;
    private IReadOnlyList<CalendarEvent> _events = [];
    private string? _selected;
    private bool _shown;
    private bool _scrolled;
    private bool _picking;
    private int _reading;

    public CalendarPage()
    {
        var t = Theme.Current;

        // The bar: Today, previous / next, what's shown, then a date and Day / Week.
        var today = CrewButton(CalendarGlyphs.Today, "Today");
        today.Click += (_, _) => Go(CalendarRange.Today(DateTimeOffset.Now, TeamsCalendar.Zone));
        var previous = IconButton(CalendarGlyphs.Previous, "Previous");
        previous.Click += (_, _) => Go(_day.AddDays(Week ? -Days : -1));
        var next = IconButton(CalendarGlyphs.Next, "Next");
        next.Click += (_, _) => Go(_day.AddDays(Week ? Days : 1));
        _title = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0) };
        _pick.DateChanged += (_, e) =>
        {
            if (_picking || e.NewDate is not { } d) return;
            Go(DateOnly.FromDateTime(d.Date));
        };
        _spans = new Segments([(CalendarGlyphs.Day, "Day"), (CalendarGlyphs.Week, "Week")], new Thickness(0));
        _spans.Root.Width = 190;
        _spans.Select(1);
        _spans.Picked += _ => Go(_day);
        var bar = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 0, 0, 12) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Put(bar, today, 0);
        Put(bar, previous, 1);
        Put(bar, next, 2);
        Put(bar, _title, 3);
        Put(bar, _pick, 4);
        Put(bar, _spans.Root, 5);
        _pick.VerticalAlignment = VerticalAlignment.Center;

        // Day headings, the all-day row and the hours: the same columns (the hours' gutter, then a column a day).
        foreach (var g in new[] { _heads, _allDay, _grid })
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gutter) });
            for (var i = 0; i < Days; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        _heads.Margin = new Thickness(0, 0, 0, 4);
        _allDay.Children.Add(new TextBlock { Text = "All day", FontSize = 11, Foreground = Theme.B(t.Text3), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 8, 0), HorizontalAlignment = HorizontalAlignment.Right });
        _grid.Height = 24 * HourHeight;
        var lines = new Grid();
        for (var h = 0; h < 24; h++)
        {
            lines.Children.Add(new Border { Height = 1, Background = Theme.B(t.Border), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, h * HourHeight, 0, 0) });
            if (h > 0)
                _grid.Children.Add(new TextBlock
                {
                    Text = $"{h:00}:00",
                    FontSize = 11,
                    Foreground = Theme.B(t.Text3),
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, h * HourHeight - 8, 10, 0),
                });
        }
        Grid.SetColumn(lines, 1);
        Grid.SetColumnSpan(lines, Days);
        _grid.Children.Add(lines);
        for (var i = 0; i < Days; i++)
        {
            var column = new DayColumn(this);
            _days[i] = column;
            Grid.SetColumn(column.Root, i + 1);
            Grid.SetColumn(column.Head, i + 1);
            Grid.SetColumn(column.AllDay, i + 1);
            _grid.Children.Add(column.Root);
            _heads.Children.Add(column.Head);
            _allDay.Children.Add(column.AllDay);
        }
        _nowLine = CalendarPanel.NowLine();
        _nowLine.Margin = new Thickness(-4, 0, 0, 0);
        _nowLine.IsHitTestVisible = false;
        Canvas.SetZIndex(_nowLine, 10);
        _scroll = new ScrollViewer
        {
            Content = _grid,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _skeleton = new StackPanel { Spacing = 18, Margin = new Thickness(Gutter, 16, 16, 0), Visibility = Visibility.Collapsed };
        for (var i = 0; i < 4; i++) _skeleton.Children.Add(SkeletonLines(2, 12, 0.5));
        _failed = new CalendarFailed(() => ShowAsync(opening: true));

        var main = new Grid { Padding = new Thickness(20, 16, 12, 0) };
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_heads, 1);
        Grid.SetRow(_allDay, 2);
        Grid.SetRow(_scroll, 3);
        Grid.SetRow(_skeleton, 3);
        Grid.SetRow(_failed.Root, 3);
        main.Children.Add(bar);
        main.Children.Add(_heads);
        main.Children.Add(_allDay);
        main.Children.Add(_scroll);
        main.Children.Add(_skeleton);
        main.Children.Add(_failed.Root);

        // The side panel: the meeting picked, its answer and Join, then its details.
        _detailsTitle = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var close = IconButton(CalendarGlyphs.Close, "Close");
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Click += (_, _) => Select(null);
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Put(head, _detailsTitle, 0);
        Put(head, close, 1);
        _detailsJoin.HorizontalAlignment = HorizontalAlignment.Left;
        _detailsJoin.Click += async (_, _) =>
        {
            if (Find(_selected) is { } e) await MeetingText.JoinAsync(_detailsJoin, e);
        };
        var side = new StackPanel { Spacing = 12, Padding = new Thickness(18, 16, 18, 16), Children = { head, _detailsAnswer, _detailsJoin, _details.Root } };
        _detailsColumn = new Border
        {
            Width = 340,
            Child = new ScrollViewer { Content = side, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            Visibility = Visibility.Collapsed,
        };
        _detailsRule = new Border { Width = 1, Background = Theme.B(t.Border), Visibility = Visibility.Collapsed };

        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Put(_columns, main, 0);
        Put(_columns, _detailsRule, 1);
        Put(_columns, _detailsColumn, 2);
        _root.Children.Add(_columns);
        _root.Children.Add(_connect.Root);
        Header = new TextBlock { Text = "Calendar" };
        _clock.Tick += (_, _) => Tick();
        Frame();
        ShowState();
    }

    public FrameworkElement Root => _root;

    /// <summary>The tab's header.</summary>
    public FrameworkElement Header { get; }

    private bool Week => _spans.Selected == 1;

    /// <summary>The tab came to the front (read now unless read in the last minute; then every 5 minutes) or left it.</summary>
    public void Shown(bool on)
    {
        if (_shown == on) return;
        _shown = on;
        if (!on)
        {
            _clock.Stop();
            return;
        }
        _clock.Start();
        if (ShowState()) _ = ShowAsync(opening: true);
    }

    public void StateChanged()
    {
        var was = _columns.Visibility == Visibility.Visible;
        if (ShowState() && _shown && !was) _ = ShowAsync(opening: true);
    }

    public void Patched(CalendarEvent e)
    {
        if (!_events.Any(x => x.Id == e.Id)) return;
        _events = _events.Select(x => x.Id == e.Id ? e : x).ToList();
        Draw(scroll: false);
    }

    /// <summary>Moves to the day (or its week) and reads it.</summary>
    private void Go(DateOnly day)
    {
        _day = day;
        Frame();
        _ = ShowAsync(opening: true);
    }

    /// <summary>The range on show: its title, the date picker, the day columns and their headings.</summary>
    private void Frame()
    {
        var zone = TeamsCalendar.Zone;
        _range = Week ? CalendarRange.Week(_day, zone) : CalendarRange.Day(_day, zone);
        var days = _range.Days;
        var first = days[0];
        var last = days[^1];
        _title.Text = !Week ? $"{first:dddd d MMMM yyyy}"
            : first.Month == last.Month ? $"{first:d}–{last:d MMMM yyyy}"
            : first.Year == last.Year ? $"{first:d MMM}–{last:d MMM yyyy}" : $"{first:d MMM yyyy}–{last:d MMM yyyy}";
        _picking = true;
        _pick.Date = new DateTimeOffset(_day.ToDateTime(TimeOnly.MinValue));
        _picking = false;
        var today = CalendarRange.Today(DateTimeOffset.Now, zone);
        for (var i = 0; i < Days; i++)
        {
            var on = i < days.Count;
            foreach (var g in new[] { _heads, _allDay, _grid })
                g.ColumnDefinitions[i + 1].Width = on ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            _days[i].Show(on ? days[i] : null, today);
        }
    }

    /// <summary>The range's meetings: the copy Crew has at once (a skeleton when none), then Outlook's when it's due.</summary>
    private async Task ShowAsync(bool opening)
    {
        if (_range is not { } range) return;
        var had = TeamsCalendar.Instance.Cached(range);
        if (had is { } copy) Take(copy.Events);
        else Loading(true);
        var mine = Interlocked.Increment(ref _reading);
        var read = await TeamsCalendar.Instance.ReadAsync(range, opening);
        if (mine != _reading || _range?.Key != range.Key) return; // moved on meanwhile
        Loading(false);
        if (read.Ok)
        {
            Take(read.Value!);
            return;
        }
        // No copy: "Couldn't read" with Retry over the hours, not an empty week.
        if (had is null)
        {
            Take([]);
            Failed(true);
        }
        var blocked = !ShowState() || read.Problem is ChatProblem.NeedsSignIn or ChatProblem.SignedOut or ChatProblem.Forbidden;
        if (!blocked && opening) Toast(_root, read.Error ?? "Couldn't read your calendar.", error: true);
    }

    private void Loading(bool on)
    {
        _skeleton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Opacity = on ? 0 : 1;
        if (on) _failed.On = false;
    }

    /// <summary>The read failed with no copy: the hours give way to <see cref="CalendarFailed"/>; or they come back.</summary>
    private void Failed(bool on)
    {
        _failed.On = on;
        _scroll.Opacity = on ? 0 : 1;
    }

    private void Take(IReadOnlyList<CalendarEvent> events)
    {
        if (_failed.On) Failed(false);
        _events = events;
        Draw(scroll: !_scrolled);
    }

    /// <summary>
    /// Places the meetings: each day's blocks (built the first time, kept by meeting and day, changed in place when the
    /// meeting changed, moved when its place did), the all-day chips, the now-line; the details follow the meeting.
    /// </summary>
    private void Draw(bool scroll)
    {
        if (_range is not { } range) return;
        var watch = Stopwatch.StartNew();
        var now = DateTimeOffset.Now;
        var zone = TeamsCalendar.Zone;
        var built = 0;
        var anyAllDay = false;
        var days = range.Days;
        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            var blocks = new List<Block>();
            foreach (var b in CalendarLayout.Blocks(_events, day, zone))
            {
                if (!_blocks.TryGetValue(b.Key, out var block))
                {
                    block = new Block(this);
                    _blocks[b.Key] = block;
                    built++;
                }
                block.Update(b, now, b.Event.Id == _selected);
                blocks.Add(block);
            }
            var chips = new List<UIElement>();
            foreach (var e in CalendarLayout.AllDay(_events, day, zone))
            {
                var key = $"{e.Id}|{day.DayNumber}";
                if (!_chips.TryGetValue(key, out var chip))
                {
                    chip = Chip();
                    _chips[key] = chip;
                    built++;
                }
                PaintChip(chip, e, now, e.Id == _selected);
                chips.Add(chip);
            }
            anyAllDay |= chips.Count > 0;
            _days[i].Place(blocks, chips);
        }
        _allDay.Visibility = anyAllDay ? Visibility.Visible : Visibility.Collapsed;
        PlaceNow(now);
        // Blocks of the weeks gone through stay for the way back; past a few weeks' worth, only the ones on show.
        if (_blocks.Count + _chips.Count > KeepElements)
        {
            var on = _days.SelectMany(d => d.Canvas.Children.Concat(d.AllDay.Children)).ToHashSet();
            foreach (var gone in _blocks.Where(b => !on.Contains(b.Value.Root)).Select(b => b.Key).ToList()) _blocks.Remove(gone);
            foreach (var gone in _chips.Where(c => !on.Contains(c.Value)).Select(c => c.Key).ToList()) _chips.Remove(gone);
        }
        if (Find(_selected) is { } shown) ShowDetails(shown, now);
        else if (_selected is not null && _events.Count > 0 && !_events.Any(e => e.Id == _selected)) Select(null);
        if (scroll) ScrollToNow(now);
        if (built > 0) Log.Write($"timing: calendar tab {_events.Count} meetings ({built} built) in {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>The first time: the grid at an hour before now on today, else at 08:00.</summary>
    private void ScrollToNow(DateTimeOffset now)
    {
        if (_range is not { } range) return;
        var zone = TeamsCalendar.Zone;
        var today = CalendarRange.Today(now, zone);
        var hour = range.Days.Contains(today) ? Math.Max(0, CalendarLayout.Minutes(now, today, zone) / 60 - 1) : 8;
        _scrolled = _scroll.ChangeView(null, hour * HourHeight, null, true) || _scroll.ScrollableHeight > 0;
    }

    /// <summary>The now-line in today's column, at the time now; nowhere when today isn't shown.</summary>
    private void PlaceNow(DateTimeOffset now)
    {
        var zone = TeamsCalendar.Zone;
        var today = CalendarRange.Today(now, zone);
        var column = _days.FirstOrDefault(d => d.Day == today);
        if (_nowLine.Parent is Canvas was && (column is null || was != column.Canvas)) was.Children.Remove(_nowLine);
        if (column is null) return;
        if (_nowLine.Parent is null) column.Canvas.Children.Add(_nowLine);
        Canvas.SetTop(_nowLine, CalendarLayout.Minutes(now, today, zone) / 60 * HourHeight - 5);
        _nowLine.Width = column.Canvas.ActualWidth + 4;
    }

    private CalendarEvent? Find(string? id) => id is null ? null : _events.FirstOrDefault(e => e.Id == id);

    /// <summary>A meeting picked (its details in the side panel) or none (the panel closes).</summary>
    private void Select(string? id)
    {
        _selected = id;
        var on = Find(id) is not null;
        _detailsColumn.Visibility = _detailsRule.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Draw(scroll: false);
    }

    /// <summary>
    /// The side panel for the meeting picked: Join follows the time on every draw; the words only when the meeting
    /// changed (a refresh of the same meeting keeps them, and a selection in them).
    /// </summary>
    private void ShowDetails(CalendarEvent e, DateTimeOffset now)
    {
        MeetingText.ShowJoin(_detailsJoin, e, now);
        if (_details.Event?.SameAs(e) == true) return;
        MeetingText.Linked(_detailsTitle, e.Title);
        _detailsTitle.TextDecorations = e.IsCancelled ? TextDecorations.Strikethrough : TextDecorations.None;
        _detailsAnswer.Visibility = e.IsMeeting && !e.IsCancelled ? Visibility.Visible : Visibility.Collapsed;
        MeetingText.PaintAnswer(_detailsAnswer, e.MyResponse);
        _details.Show(e);
    }

    /// <summary>Every 30 s while in front: the now-line moves, blocks dim as they end, Join comes and goes; a read when due.</summary>
    private void Tick()
    {
        if (!_shown || _range is not { } range) return;
        var now = DateTimeOffset.Now;
        if (TeamsCalendar.Instance.Due(range)) _ = ShowAsync(opening: false);
        foreach (var b in _blocks.Values) b.Tick(now);
        PlaceNow(now);
        if (Find(_selected) is { } e) MeetingText.ShowJoin(_detailsJoin, e, now);
    }

    /// <summary>Connect when the calendar can't show, else the grid. True when it works.</summary>
    private bool ShowState()
    {
        var blocked = TeamsCalendar.Instance.Blocked;
        _connect.Show();
        _connect.Root.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
        _columns.Visibility = blocked ? Visibility.Collapsed : Visibility.Visible;
        return !blocked;
    }

    private static void Put(Grid grid, FrameworkElement e, int column)
    {
        Grid.SetColumn(e, column);
        grid.Children.Add(e);
    }

    /// <summary>A meeting's colours: the accent's tint once answered; outlined while not answered or tentative.</summary>
    private static (string Back, byte Alpha, string Edge, double Opacity) Look(CalendarEvent e, DateTimeOffset now, bool selected)
    {
        var t = Theme.Current;
        var open = e.MyResponse is MeetingResponse.NotAnswered or MeetingResponse.Tentative;
        var alpha = selected ? (byte)0x66 : open ? (byte)0x10 : t.Dark ? (byte)0x2E : (byte)0x22;
        var dim = e.IsCancelled || e.MyResponse == MeetingResponse.Declined ? 0.5 : e.Ended(now) ? 0.6 : 1;
        return (t.Accent, alpha, e.MyResponse == MeetingResponse.Tentative ? t.WarningText : t.Accent, dim);
    }

    private Button Chip()
    {
        var chip = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 2, 6, 3),
            MinHeight = 0,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(3, 0, 0, 0),
            Content = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis },
        };
        chip.Click += (_, _) => Select(chip.Tag as string);
        return chip;
    }

    private static void PaintChip(Button chip, CalendarEvent e, DateTimeOffset now, bool selected)
    {
        var t = Theme.Current;
        var (back, alpha, edge, opacity) = Look(e, now, selected);
        chip.Tag = e.Id;
        if (chip.Content is TextBlock words)
        {
            words.Text = e.Title;
            words.TextDecorations = e.IsCancelled ? TextDecorations.Strikethrough : TextDecorations.None;
        }
        Paint(chip, Theme.B(back, alpha), Theme.B(back, (byte)Math.Min(255, alpha + 0x22)), Theme.B(back, (byte)Math.Min(255, alpha + 0x22)),
            Theme.B(t.Text1), Theme.B(t.Text1), Theme.B(edge), Theme.B(edge));
        chip.Opacity = opacity;
        AutomationProperties.SetName(chip, $"{e.Title}, all day");
        Hint(chip, e.Title);
    }

    /// <summary>A day's column: its heading, its all-day chips and its hours (a canvas the blocks sit on).</summary>
    private sealed class DayColumn
    {
        private readonly CalendarPage _page;
        private readonly TextBlock _weekday;
        private readonly TextBlock _date;
        private readonly Border _dateBack;
        private List<Block> _blocks = [];

        public DayColumn(CalendarPage page)
        {
            _page = page;
            var t = Theme.Current;
            _weekday = new TextBlock { FontSize = 11, Foreground = Theme.B(t.Text3), HorizontalAlignment = HorizontalAlignment.Center };
            _date = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _dateBack = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), HorizontalAlignment = HorizontalAlignment.Center, Child = _date };
            Head = new StackPanel { Spacing = 2, Children = { _weekday, _dateBack } };
            AllDay = new StackPanel { Spacing = 2, Margin = new Thickness(2, 0, 2, 6) };
            Canvas = new Canvas();
            Root = new Border { BorderThickness = new Thickness(1, 0, 0, 0), BorderBrush = Theme.B(t.Border), Child = Canvas };
            Canvas.SizeChanged += (_, _) => Layout();
        }

        public Border Root { get; }
        public Canvas Canvas { get; }
        public StackPanel Head { get; }
        public StackPanel AllDay { get; }
        public DateOnly? Day { get; private set; }

        /// <summary>The day it shows (none: hidden, on the day view), and its heading; today's date in an accent circle.</summary>
        public void Show(DateOnly? day, DateOnly today)
        {
            Day = day;
            var on = day is not null ? Visibility.Visible : Visibility.Collapsed;
            Root.Visibility = Head.Visibility = AllDay.Visibility = on;
            if (day is not { } d) return;
            var t = Theme.Current;
            _weekday.Text = d.ToString("ddd").ToUpperInvariant();
            _date.Text = d.Day.ToString();
            var isToday = d == today;
            _dateBack.Background = isToday ? Theme.B(t.Accent) : null;
            _date.Foreground = Theme.B(isToday ? t.OnAccent : t.Text1);
            _weekday.Foreground = Theme.B(isToday ? t.AccentText : t.Text3);
            AutomationProperties.SetName(Head, d.ToString("dddd d MMMM") + (isToday ? ", today" : ""));
        }

        /// <summary>The day's blocks and chips: only the ones that came or went are added or taken away.</summary>
        public void Place(List<Block> blocks, List<UIElement> chips)
        {
            foreach (var gone in _blocks.Except(blocks)) Canvas.Children.Remove(gone.Root);
            foreach (var come in blocks.Except(_blocks))
            {
                if (come.Root.Parent is Canvas other) other.Children.Remove(come.Root);
                Canvas.Children.Add(come.Root);
            }
            _blocks = blocks;
            ChatThreadView.Arrange(AllDay, chips);
            Layout();
        }

        /// <summary>Each block's place from its times and its column among the ones it overlaps.</summary>
        private void Layout()
        {
            var width = Canvas.ActualWidth;
            if (width <= 0) return;
            foreach (var b in _blocks) b.Place(width);
            if (_page._nowLine.Parent == Canvas) _page._nowLine.Width = width + 4;
        }
    }

    /// <summary>A meeting's block on a day: its title (struck through when cancelled), time and place; a click shows its details.</summary>
    private sealed class Block
    {
        private readonly TextBlock _title;
        private readonly TextBlock _when;
        private DayBlock? _shape;

        public Block(CalendarPage page)
        {
            var t = Theme.Current;
            _title = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis };
            _when = new TextBlock { FontSize = 11, Foreground = Theme.B(t.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
            Root = new Button
            {
                Padding = new Thickness(6, 3, 4, 3),
                MinHeight = 0,
                MinWidth = 0,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(3, 0, 0, 0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                Content = new StackPanel { Spacing = 1, Children = { _title, _when } },
            };
            Root.Click += (_, _) => page.Select(Event?.Id);
        }

        public Button Root { get; }

        public CalendarEvent? Event => _shape?.Event;

        /// <summary>The meeting's words and colours, changed only when they changed.</summary>
        public void Update(DayBlock b, DateTimeOffset now, bool selected)
        {
            var was = _shape;
            _shape = b;
            var e = b.Event;
            if (was is null || !was.Event.SameAs(e))
            {
                _title.Text = e.Title;
                _title.TextDecorations = e.IsCancelled ? TextDecorations.Strikethrough : TextDecorations.None;
                var where = e.Where;
                _when.Text = CalendarAgenda.TimeRange(e, TeamsCalendar.Zone) + (where.Length > 0 ? " · " + where : "");
                AutomationProperties.SetName(Root, $"{e.Title}, {CalendarAgenda.TimeRange(e, TeamsCalendar.Zone)}");
                Hint(Root, e.Title);
            }
            Paint(now, selected);
            if (was is not null && Root.Parent is Canvas c && c.ActualWidth > 0) Place(c.ActualWidth);
        }

        public void Tick(DateTimeOffset now)
        {
            if (Event is { } e) Root.Opacity = Look(e, now, false).Opacity;
        }

        private void Paint(DateTimeOffset now, bool selected)
        {
            if (Event is not { } e) return;
            var t = Theme.Current;
            var (back, alpha, edge, opacity) = Look(e, now, selected);
            WindowHelpers.Paint(Root, Theme.B(back, alpha), Theme.B(back, (byte)Math.Min(255, alpha + 0x22)), Theme.B(back, (byte)Math.Min(255, alpha + 0x22)),
                Theme.B(t.Text1), Theme.B(t.Text1), Theme.B(edge), Theme.B(edge));
            Root.Opacity = opacity;
        }

        /// <summary>Top and height from the times; left and width from its column among the ones it overlaps.</summary>
        public void Place(double width)
        {
            if (_shape is not { } b) return;
            var top = b.From / 60 * HourHeight;
            var height = Math.Max((b.To - b.From) / 60 * HourHeight, CalendarLayout.MinMinutes / 60 * HourHeight) - 2;
            var lane = width / b.Columns;
            Canvas.SetTop(Root, top + 1);
            Canvas.SetLeft(Root, b.Column * lane + 2);
            Root.Width = Math.Max(0, lane - 4);
            Root.Height = Math.Max(14, height);
            // A short block: one line, the title then the time.
            _when.Visibility = height >= 34 ? Visibility.Visible : Visibility.Collapsed;
            _title.MaxLines = Math.Max(1, (int)((height - (height >= 34 ? 18 : 4)) / 16));
        }
    }
}
