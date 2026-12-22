using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A small month to pick a day from (the Calendar tab's Day view): the month and previous / next, the weekdays from
/// <see cref="CalendarRange.WeekStart"/>, and six weeks of days; today in an accent circle, the day shown tinted,
/// weekends and the other months' days quieter. The 42 day buttons are built once and changed in place.
/// </summary>
internal sealed class MiniMonth
{
    private const int Cells = 42;
    private readonly TextBlock _title;
    private readonly Button[] _cells = new Button[Cells];
    private readonly DateOnly[] _dates = new DateOnly[Cells];
    private DateOnly _month;
    private DateOnly _picked;
    private DateOnly _today;

    public MiniMonth()
    {
        var t = Theme.Current;
        _title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(t.Text1), VerticalAlignment = VerticalAlignment.Center };
        var previous = IconButton(CalendarGlyphs.Previous, "Previous month");
        previous.Click += (_, _) => Draw(_month.AddMonths(-1));
        var next = IconButton(CalendarGlyphs.Next, "Next month");
        next.Click += (_, _) => Draw(_month.AddMonths(1));
        var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(previous, 1);
        Grid.SetColumn(next, 2);
        head.Children.Add(_title);
        head.Children.Add(previous);
        head.Children.Add(next);

        var days = new Grid { RowSpacing = 2, ColumnSpacing = 2 };
        for (var c = 0; c < 7; c++) days.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < 7; r++) days.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < 7; c++)
        {
            var weekday = (DayOfWeek)(((int)CalendarRange.WeekStart + c) % 7);
            var letter = new TextBlock
            {
                Text = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetShortestDayName(weekday)[..1],
                FontSize = 11,
                Foreground = Theme.B(t.Text3),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4),
            };
            Grid.SetColumn(letter, c);
            days.Children.Add(letter);
        }
        for (var i = 0; i < Cells; i++)
        {
            var cell = new Button
            {
                Height = 30,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(15),
                BorderThickness = new Thickness(0),
                Content = new TextBlock { FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center },
            };
            var at = i;
            cell.Click += (_, _) => Picked?.Invoke(_dates[at]);
            Grid.SetRow(cell, i / 7 + 1);
            Grid.SetColumn(cell, i % 7);
            days.Children.Add(cell);
            _cells[i] = cell;
        }
        Root = new StackPanel { Children = { head, days } };
    }

    public FrameworkElement Root { get; }

    /// <summary>A day was clicked.</summary>
    public event Action<DateOnly>? Picked;

    /// <summary>The month of <paramref name="picked"/>, with it tinted and <paramref name="today"/> circled.</summary>
    public void Show(DateOnly picked, DateOnly today)
    {
        _picked = picked;
        _today = today;
        Draw(new DateOnly(picked.Year, picked.Month, 1));
    }

    private void Draw(DateOnly month)
    {
        _month = month;
        var t = Theme.Current;
        _title.Text = month.ToString("MMMM yyyy");
        var first = CalendarRange.WeekOf(month);
        for (var i = 0; i < Cells; i++)
        {
            var d = first.AddDays(i);
            _dates[i] = d;
            var cell = _cells[i];
            var words = (TextBlock)cell.Content;
            words.Text = d.Day.ToString();
            var isToday = d == _today;
            var isPicked = d == _picked;
            var weekend = d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var fore = isToday ? t.OnAccent : d.Month != month.Month ? t.Text3 : weekend ? t.Text2 : t.Text1;
            var back = isToday ? Theme.B(t.Accent) : isPicked ? Theme.B(t.Card2) : Theme.B(t.Card, 0);
            Paint(cell, back, isToday ? Theme.B(t.AccentHover) : Theme.B(t.Card2), isToday ? Theme.B(t.AccentPressed) : Theme.B(t.Card2),
                Theme.B(fore), Theme.B(fore), Theme.B(t.Card, 0), Theme.B(t.Card, 0));
            words.FontWeight = isToday || isPicked ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetName(cell, d.ToString("dddd d MMMM") + (isToday ? ", today" : ""));
        }
    }
}
