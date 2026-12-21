using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Xaml;

namespace Crew.App.Views;

/// <summary>
/// The Teams calendar in the title bar (a <see cref="TitleBarPanelButton"/>, beside the chats): the day's meetings drop
/// down on a click, the Calendar tab opens on a double-click. A dot on the button while a meeting starts within 10
/// minutes or goes on, with its name and when on a long hover ("Standup in 6 min"). It hears the calendar's events for
/// the window's life and passes them to the calendar views; a reminder is a toast with Join, Crew's or Windows'. Shown
/// while the calendar is on in Settings.
/// </summary>
internal sealed class CalendarButton
{
    private readonly TitleBarPanelButton _host;
    private readonly CalendarPanel _panel = new();
    private readonly List<ICalendarView> _views = [];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly Action _unhook;

    public CalendarButton(Func<bool> windowShown)
    {
        WindowShown = windowShown;
        _host = new TitleBarPanelButton(CalendarGlyphs.Calendar, "Calendar", _panel.Root);
        _views.Add(_panel);
        _host.Opened += _panel.Opened;
        _host.Closed += _panel.Closed;

        // The calendar's events come on any thread: passed on, on the UI thread.
        Action changed = () => App.RunOnUi(() =>
        {
            ShowOn();
            ShowMark();
            foreach (var v in _views) v.StateChanged();
        });
        Action<CalendarEvent> patched = e => App.RunOnUi(() => { foreach (var v in _views) v.Patched(e); });
        Action<CalendarEvent> due = e => App.RunOnUi(() => Remind(e));
        var calendar = TeamsCalendar.Instance;
        calendar.Changed += changed;
        calendar.Patched += patched;
        calendar.ReminderDue += due;
        _unhook = () =>
        {
            calendar.Changed -= changed;
            calendar.Patched -= patched;
            calendar.ReminderDue -= due;
        };
        // The mark's words count down ("in 6 min", "in 5 min"…) from what Crew has: no Outlook read.
        _clock.Tick += (_, _) => ShowMark();
        _clock.Start();
        ShowOn();
        ShowMark();
    }

    /// <summary>The title-bar button with its dropdown, for the title bar's row.</summary>
    public TitleBarPanelButton Host => _host;

    /// <summary>The dropdown's content, for a host that adds to it (Open in a tab).</summary>
    public CalendarPanel Panel => _panel;

    /// <summary>Whether Crew's window is on screen.</summary>
    public Func<bool> WindowShown { get; }

    /// <summary>Another view of the calendar (the Calendar tab): it gets the calendar's news too.</summary>
    public void Add(ICalendarView view)
    {
        if (!_views.Contains(view)) _views.Add(view);
    }

    /// <summary>Stops listening: the window closed (a theme change makes a new one).</summary>
    public void Unhook()
    {
        _unhook();
        _clock.Stop();
        _host.Close();
    }

    public void Close() => _host.Close();

    /// <summary>The button shows while the calendar is on in Settings.</summary>
    private void ShowOn()
    {
        var on = TeamsCalendar.On;
        _host.Root.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) _host.Close();
    }

    /// <summary>The dot and its words: the meeting that starts within 10 minutes, or the one going on.</summary>
    private void ShowMark()
    {
        var now = DateTimeOffset.Now;
        var soon = TeamsCalendar.On && TeamsCalendar.Connected ? CalendarAgenda.Soon(TeamsCalendar.Instance.Upcoming, now) : null;
        _host.SetMark(soon is null ? null : CalendarAgenda.Hint(soon, now));
    }

    /// <summary>
    /// A meeting's reminder, one way (<see cref="CalendarAgenda.ReminderWay"/>): in Crew, a toast with Join (the
    /// meeting in Teams) while Crew's window is in front and in use; else a Windows notification with Join, even while
    /// nobody is at the PC, which stays in Action Center until the meeting ends.
    /// </summary>
    private void Remind(CalendarEvent e)
    {
        var now = DateTimeOffset.Now;
        var way = CalendarAgenda.ReminderWay(WindowShown() && WindowHelpers.CrewInFront, UserIdle.For);
        Log.Write($"teams calendar: reminder ({(way == ChatNoticeWay.InWindow ? "in Crew" : "Windows")})"); // never the meeting's name
        if (way == ChatNoticeWay.InWindow)
        {
            CrewToast.Show(_host.Button, CalendarAgenda.Reminder(e, now), false,
                new CrewToast.Button("Join", () => _ = MeetingText.JoinAsync(_host.Button, e)));
            return;
        }
        if (e.JoinUrl is { } url)
            Toasts.ShowMeeting(CalendarAgenda.Short(e.Title), CalendarAgenda.TimeRange(e, TeamsCalendar.Zone) + (e.Where.Length > 0 ? " · " + e.Where : ""), url, e.End);
    }
}
