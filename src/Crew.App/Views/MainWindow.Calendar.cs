using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// The Calendar tab: the day or the week of Teams meetings as a time grid, beside the title bar's dropdown. It opens
/// from the dropdown's Open in a tab and from a double-click on the title bar's calendar button. One page for the
/// window's life, in a kept holder (as the Chats tab); not reopened at the next start (that would read Outlook on its
/// own).
/// </summary>
public sealed partial class MainWindow
{
    private CalendarButton _calendarButton = null!;
    private TabViewItem? _calendarTab;
    private CalendarPage? _calendarPage;
    private UIElement? _calendarHolder;

    /// <summary>The calendar's title-bar button (for <see cref="AddTitlePanel"/>), its way into the tab, and the tab following what's in front.</summary>
    private TitleBarPanelButton SetupCalendar()
    {
        _calendarButton = new CalendarButton(() => AppWindow.IsVisible);
        Closed += (_, _) => _calendarButton.Unhook();
        var host = _calendarButton.Host;
        host.OpenTab = () => OpenCalendarTab();
        host.InFront = CalendarInFront;
        _calendarButton.Panel.AddAction(host.PopOut());
        _tabs.SelectionChanged += (_, _) => _calendarPage?.Shown(CalendarInFront());
        AppWindow.Changed += (_, e) => { if (e.DidVisibilityChange) _calendarPage?.Shown(CalendarInFront()); };
        return host;
    }

    /// <summary>The Calendar tab is the one in front, in a window on screen.</summary>
    private bool CalendarInFront() =>
        _calendarTab is not null && _tabs.TabItems.Contains(_calendarTab) && ReferenceEquals(_tabs.SelectedItem, _calendarTab) && AppWindow.IsVisible;

    /// <summary>How a pinned or reopened Calendar tab is saved.</summary>
    private const string CalendarTabId = "calendar";

    /// <summary>Opens the Calendar tab or switches to it; the dropdown closes. <paramref name="select"/> false: a pin reopening at start, in the background.</summary>
    public void OpenCalendarTab(bool select = true)
    {
        _calendarButton.Close();
        if (_calendarPage is null)
        {
            _calendarPage = new CalendarPage();
            _calendarButton.Add(_calendarPage);
        }
        if (_calendarTab is null || !_tabs.TabItems.Contains(_calendarTab))
        {
            _calendarHolder ??= Page(_calendarPage.Root);
            _calendarTab = new TabViewItem
            {
                Header = _calendarPage.Header,
                IconSource = new FontIconSource { Glyph = CalendarGlyphs.Calendar },
                Content = Opening(_calendarHolder),
                IsClosable = false,
                Visibility = Visibility.Collapsed, // no tab: its title-bar button shows it's open (UpdateGuards)
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_calendarTab, "Calendar");
            _tabs.TabItems.Add(_calendarTab);
        }
        if (select) _tabs.SelectedItem = _calendarTab;
        _calendarPage.Shown(CalendarInFront());
    }
}
