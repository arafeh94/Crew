using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.SettingsKit;

namespace Crew.App.Views;

/// <summary>
/// Settings → Microsoft → Calendar: the title bar's calendar on or off, and how long before a meeting its reminder
/// comes (Off, 1, 5 or 10 minutes; a toast, with Join when the meeting is online).
/// </summary>
public sealed partial class SettingsPage
{
    private readonly ToggleSwitch _calendarOn = new();
    private string _calendarRemind = "5";

    private Border CalendarSection()
    {
        var on = SRow("Calendar", "Your Teams meetings in the top bar, beside the chats: today's, Join, and invitations to answer.", Switch(_calendarOn, "Calendar"));
        var choices = Crew.Core.Teams.CalendarAgenda.RemindChoices
            .Select(m => (m.ToString(CultureInfo.InvariantCulture), m == 0 ? "Off" : $"{m} min"))
            .ToList();
        var (remind, select) = Segmented(choices, _calendarRemind, key => _calendarRemind = key);
        var remindRow = SRow("Remind before", "A toast before a meeting starts, with Join when it's online.", remind);
        void ShowRemind() => remindRow.Root.Visibility = _calendarOn.IsOn ? Visibility.Visible : Visibility.Collapsed;
        _calendarOn.Toggled += (_, _) => ShowRemind();
        _afterLoad.Add(() => { select(_calendarRemind); ShowRemind(); });
        Track(() => _calendarOn.IsOn, v => _calendarOn.IsOn = v);
        Track(() => _calendarRemind, v => { _calendarRemind = v; select(v); });
        return Group(on.Root, remindRow.Root);
    }

    private void LoadCalendar()
    {
        _calendarOn.IsOn = _s.CalendarOn;
        _calendarRemind = Crew.Core.Teams.CalendarAgenda.RemindChoices.Contains(_s.CalendarRemindMinutes)
            ? _s.CalendarRemindMinutes.ToString(CultureInfo.InvariantCulture) : "5";
    }

    private void SaveCalendar()
    {
        _s.CalendarOn = _calendarOn.IsOn;
        _s.CalendarRemindMinutes = int.TryParse(_calendarRemind, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : 5;
    }
}
