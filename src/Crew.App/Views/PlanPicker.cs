using Crew.App.Services;
using Crew.Core.Issues;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Difficulty tier (1 2 3 5 8 13 21) and expected completion date for a task being handed out.
/// Saved to Jira as Story Points and Due date. Two looks, one picker: labelled rows (the Assign action), or
/// <c>pills</c> (New issue): a Difficulty pill whose menu holds the same tier buttons, and an Expected by pill with
/// quick picks (Today, Tomorrow, Fri, Next Mon) over a calendar.
/// </summary>
public sealed class PlanPicker
{
    private readonly List<(int Points, Button Button)> _tiers = [];
    private readonly CalendarDatePicker _due = new()
    {
        PlaceholderText = "Pick a date",
        MinWidth = 160,
        FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday,
    };
    private readonly bool _pills;
    private DateOnly? _date;
    private bool _setting;
    private readonly TextBlock _pointsLabel = new();
    private readonly TextBlock _dueLabel = new();
    private readonly Flyout _pointsMenu = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly Flyout _dueMenu = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly CalendarView _calendar = new()
    {
        SelectionMode = CalendarViewSelectionMode.Single,
        FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday,
    };

    /// <param name="pills">Two pill buttons with menus (New issue) instead of labelled rows.</param>
    public PlanPicker(bool pills = false)
    {
        _pills = pills;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var p in TaskPlan.Tiers)
        {
            var b = new Button
            {
                Content = new TextBlock { Text = p.ToString(), FontSize = 12.5, FontWeight = FontWeights.SemiBold },
                MinWidth = 34,
                MinHeight = 0,
                Height = 30,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
            };
            b.Click += (_, _) =>
            {
                // In a pill's menu a tier is a choice (the menu closes); in rows a second click clears it.
                Points = _pills ? p : Points == p ? null : p;
                Paint();
                if (_pills) _pointsMenu.Hide();
            };
            _tiers.Add((p, b));
            row.Children.Add(b);
        }
        _due.DateChanged += (_, e) => { if (!_setting) _date = e.NewDate is { } d ? DateOnly.FromDateTime(d.Date) : null; };
        Paint();

        if (!pills)
        {
            Root = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Field("Difficulty", row),
                    Field("Expected by", _due),
                },
            };
            return;
        }

        // Pills: the tiers in a menu, and the date's quick picks over a calendar.
        _pointsMenu.Content = new StackPanel { Spacing = 8, Children = { Text("Difficulty", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"), row } };
        var pointsPill = PickerButton(new FontIcon { Glyph = "\uE7B8", FontSize = 13 }, _pointsLabel);
        pointsPill.Flyout = _pointsMenu;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pointsPill, "Difficulty");

        var today = DateOnly.FromDateTime(DateTime.Today);
        var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var (label, word) in new[] { ("Today", "today"), ("Tomorrow", "tomorrow"), ("Fri", "fri"), ("Next Mon", "mon") })
        {
            var b = Style(new Button
            {
                Content = new TextBlock { Text = label, FontSize = 12.5 },
                Padding = new Thickness(10, 4, 10, 5),
                MinHeight = 0,
            }, ButtonKind.Outlined);
            b.Click += (_, _) =>
            {
                Set(Points, NoteTokens.DueDate(word, DateOnly.FromDateTime(DateTime.Today)));
                _dueMenu.Hide();
            };
            quick.Children.Add(b);
        }
        _calendar.SelectedDatesChanged += (_, e) =>
        {
            if (_setting || e.AddedDates.Count == 0) return;
            Set(Points, DateOnly.FromDateTime(e.AddedDates[0].Date));
            _dueMenu.Hide();
        };
        _dueMenu.Content = new StackPanel { Spacing = 8, Children = { quick, _calendar } };
        _dueMenu.Opening += (_, _) =>
        {
            _setting = true;
            _calendar.SelectedDates.Clear();
            if (_date is { } d)
            {
                var at = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue));
                _calendar.SelectedDates.Add(at);
                _calendar.SetDisplayDate(at);
            }
            _setting = false;
        };
        var duePill = PickerButton(new FontIcon { Glyph = "\uE787", FontSize = 13 }, _dueLabel);
        duePill.Flyout = _dueMenu;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(duePill, "Expected by");
        Pills = [pointsPill, duePill];
        Root = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { pointsPill, duePill } };
    }

    public UIElement Root { get; }

    /// <summary>In pill mode: the Difficulty and Expected by pills, to sit in a row with other pills.</summary>
    public IReadOnlyList<Button> Pills { get; } = [];

    public int? Points { get; private set; }

    public DateOnly? Due => _date;

    /// <summary>What's missing or wrong, or null when the plan is ready.</summary>
    public string? Problem => TaskPlan.Problem(Points, Due, DateOnly.FromDateTime(DateTime.Today));

    /// <summary>The chosen plan; check <see cref="Problem"/> first.</summary>
    public TaskPlan Plan => new(Points!.Value, Due!.Value);

    public void Reset() => Set(null, null);

    /// <summary>Preselects a tier and date (e.g. from @5 @fri in the New issue box).</summary>
    public void Set(int? points, DateOnly? due)
    {
        Points = points;
        _date = due;
        _setting = true;
        _due.Date = due is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue)) : null;
        _setting = false;
        Paint();
    }

    private void Paint()
    {
        var p = Theme.Current;
        foreach (var (points, b) in _tiers)
        {
            var on = points == Points;
            b.Background = on ? Theme.B(p.Accent) : Brush("CrewChipBackground");
            b.BorderBrush = on ? Theme.B(p.Accent) : Brush("CrewDivider");
            b.Foreground = on ? Theme.B(p.OnAccent) : Brush("CrewChipForeground");
        }
        _pointsLabel.Text = Points is { } n ? $"{n} pt" : "Difficulty";
        _dueLabel.Text = _date is { } d ? NoteTokens.DueLabel(d, DateOnly.FromDateTime(DateTime.Today)) : "Expected by";
    }

    private static UIElement Field(string label, UIElement control)
    {
        var caption = Text(label, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        return new StackPanel { Spacing = 4, Children = { caption, control } };
    }
}
