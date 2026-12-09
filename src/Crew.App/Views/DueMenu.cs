using Crew.Core.Issues;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The one due-date menu: quick picks (Today, Tomorrow, Fri, Next Mon) over a calendar, and Clear where a date can be
/// removed. New issue's Expected by pill and an issue's due date (under its title, its Details tile) all use it.
/// </summary>
public sealed class DueMenu
{
    private readonly CalendarView _calendar = new()
    {
        SelectionMode = CalendarViewSelectionMode.Single,
        FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday,
    };
    private readonly Func<DateOnly?> _current;
    private bool _setting;

    /// <param name="current">The date the menu marks when it opens.</param>
    /// <param name="clearable">Shows Clear, which picks null (no due date).</param>
    public DueMenu(Func<DateOnly?> current, bool clearable = false)
    {
        _current = current;
        var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var (label, word) in new[] { ("Today", "today"), ("Tomorrow", "tomorrow"), ("Fri", "fri"), ("Next Mon", "mon") })
        {
            var b = Style(new Button
            {
                Content = new TextBlock { Text = label, FontSize = 12.5 },
                Padding = new Thickness(10, 4, 10, 5),
                MinHeight = 0,
            }, ButtonKind.Outlined);
            b.Click += (_, _) => Pick(NoteTokens.DueDate(word, DateOnly.FromDateTime(DateTime.Today)));
            quick.Children.Add(b);
        }
        _calendar.SelectedDatesChanged += (_, e) =>
        {
            if (_setting || e.AddedDates.Count == 0) return;
            Pick(DateOnly.FromDateTime(e.AddedDates[0].Date));
        };
        var panel = new StackPanel { Spacing = 8, Children = { quick, _calendar } };
        if (clearable)
        {
            var clear = CrewButton("", "Clear", text: true);
            clear.HorizontalAlignment = HorizontalAlignment.Left;
            clear.Click += (_, _) => Pick(null);
            panel.Children.Add(clear);
        }
        Flyout.Content = panel;
        Flyout.Opening += (_, _) =>
        {
            _setting = true;
            _calendar.SelectedDates.Clear();
            if (_current() is { } d)
            {
                var at = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue));
                _calendar.SelectedDates.Add(at);
                _calendar.SetDisplayDate(at);
            }
            else _calendar.SetDisplayDate(DateTimeOffset.Now);
            _setting = false;
        };
    }

    public Flyout Flyout { get; } = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };

    /// <summary>A date was picked (null: Clear). The menu has closed.</summary>
    public event Action<DateOnly?>? Picked;

    public void ShowAt(FrameworkElement anchor) => Flyout.ShowAt(anchor);

    private void Pick(DateOnly? date)
    {
        Flyout.Hide();
        Picked?.Invoke(date);
    }
}
