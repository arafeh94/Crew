using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A day's agenda: its meetings as rows (<see cref="MeetingRow"/>, details opening under them), the free time between
/// them and after the last (<see cref="CalendarAgenda.FreeTimes"/>), the now-line on today and the next meeting marked.
/// The Calendar tab's Day view and its week's Today panel. Rows are kept by meeting and changed in place; free-time
/// lines are kept by place and their words changed. With a <c>pick</c> (the Day view), a click picks the meeting for
/// the page's side panel instead of opening its details under it.
/// </summary>
internal sealed class DayAgenda
{
    private readonly StackPanel _list = new() { Spacing = 6 };
    private readonly Dictionary<string, MeetingRow> _rows = [];
    private readonly List<(Border Root, TextBlock Words)> _free = [];
    private readonly FrameworkElement _nowLine = CalendarPanel.NowLine();
    private readonly Border _empty;
    private readonly TextBlock _emptyWords;

    private readonly Action<CalendarEvent>? _pick;

    public DayAgenda(Action<CalendarEvent>? pick = null)
    {
        _pick = pick;
        (_empty, _emptyWords) = FreeLine(Theme.Current.Text3);
    }

    public FrameworkElement Root => _list;

    /// <summary>The day's meetings in the order shown (the last <see cref="Show"/>).</summary>
    public IReadOnlyList<CalendarEvent> Shown { get; private set; } = [];

    /// <summary>The meeting picked for the side panel (null: none), marked with the shared picked look.</summary>
    public void Picked(string? id)
    {
        foreach (var row in _rows.Values) row.Picked(row.Event.Id == id);
    }

    /// <summary>The meetings on <paramref name="day"/> among <paramref name="events"/>, at <paramref name="now"/>.</summary>
    public void Show(DateOnly day, IReadOnlyList<CalendarEvent> events, DateTimeOffset now)
    {
        var zone = TeamsCalendar.Zone;
        var onDay = CalendarAgenda.Ordered(CalendarLayout.AllDay(events, day, zone)
            .Concat(CalendarLayout.Blocks(events, day, zone).Select(b => b.Event)).DistinctBy(e => e.Id));
        Shown = onDay;
        var free = CalendarAgenda.FreeTimes(onDay, day, zone, now);
        var today = CalendarRange.Today(now, zone) == day;
        var nowAt = today ? CalendarAgenda.NowIndex(onDay, now) : -1;
        var next = today ? onDay.FirstOrDefault(e => CalendarAgenda.Counts(e) && e.Start > now)?.Id : null;
        var seq = new List<UIElement>();
        var used = 0;
        var nowShown = false;
        UIElement Free(FreeTime f)
        {
            if (used == _free.Count) _free.Add(FreeLine(Theme.TextOn(Theme.Current.Success)));
            var (root, words) = _free[used++];
            words.Text = CalendarAgenda.FreeLabel(f, zone);
            nowShown |= f.Now;
            return root;
        }
        var fi = 0;
        for (var i = 0; i < onDay.Count; i++)
        {
            var e = onDay[i];
            if (!e.IsAllDay)
                while (fi < free.Count && !free[fi].Last && free[fi].To <= e.Start) seq.Add(Free(free[fi++]));
            if (i == nowAt && !nowShown) seq.Add(_nowLine);
            var row = Row(e, now);
            row.Mark(e.Id == next);
            seq.Add(row.Root);
        }
        while (fi < free.Count) seq.Add(Free(free[fi++]));
        if (nowAt == onDay.Count && !nowShown && onDay.Count > 0) seq.Add(_nowLine);
        if (onDay.Count == 0)
        {
            _emptyWords.Text = today ? "Nothing planned today" : "Nothing planned";
            seq.Add(_empty);
        }
        ChatThreadView.Arrange(_list, seq);
    }

    /// <summary>Every 30 s: rows dim as they end, Join comes and goes.</summary>
    public void Tick(DateTimeOffset now)
    {
        foreach (var row in _rows.Values) row.Tick(now);
    }

    private MeetingRow Row(CalendarEvent e, DateTimeOffset now)
    {
        if (_rows.TryGetValue(e.Id, out var row))
        {
            if (!row.Event.SameAs(e)) row.Update(e, now);
            return row;
        }
        row = new MeetingRow(e, r => { if (_pick is { } pick) pick(r.Event); else Toggle(r); });
        _rows[e.Id] = row;
        return row;
    }

    /// <summary>A row's click: its details open under it; any other open one closes (one at a time).</summary>
    private void Toggle(MeetingRow row)
    {
        var open = !row.Open;
        foreach (var other in _rows.Values.Where(r => r != row && r.Open)) other.ShowDetails(false);
        row.ShowDetails(open);
    }

    /// <summary>A free-time line: a clock and the words in <paramref name="colour"/> (success; muted for "Nothing planned"), in an outlined row.</summary>
    private static (Border Root, TextBlock Words) FreeLine(string colour)
    {
        var t = Theme.Current;
        var words = new TextBlock { FontSize = 12.5, Foreground = Theme.B(colour), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var root = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.B(t.Border),
            Padding = new Thickness(12, 7, 12, 7),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { new FontIcon { Glyph = CalendarGlyphs.Free, FontSize = 13, Foreground = words.Foreground }, words },
            },
        };
        return (root, words);
    }
}
