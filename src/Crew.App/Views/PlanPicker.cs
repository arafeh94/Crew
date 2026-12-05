using Crew.App.Services;
using Crew.Core.Issues;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Difficulty tier (1 2 3 5 8 13 21) and expected completion date for a task being handed out.
/// Saved to Jira as Story Points and Due date. The tier is a slider that stops only on the tiers, each named under
/// its stop (click a number to jump to it). Two looks, one picker: labelled rows (the Assign action), or
/// <c>pills</c> (New issue): a Difficulty pill whose menu holds the slider, and an Expected by pill with quick picks
/// (Today, Tomorrow, Fri, Next Mon) over a calendar.
/// </summary>
public sealed class PlanPicker
{
    private const double SliderWidth = 280;
    private readonly Slider _slider = new()
    {
        Minimum = 0,
        Maximum = TaskPlan.Tiers.Length - 1,
        StepFrequency = 1,
        SmallChange = 1,
        LargeChange = 1,
        SnapsTo = SliderSnapsTo.StepValues,
        TickFrequency = 1,
        TickPlacement = TickPlacement.Inline,
        IsThumbToolTipEnabled = false,
        Width = SliderWidth,
    };
    private readonly Canvas _stops = new() { Height = 18, Width = SliderWidth };
    private readonly List<(int Points, TextBlock Label)> _tiers = [];
    private readonly TextBlock _value = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly CalendarDatePicker _due = new()
    {
        PlaceholderText = "Pick a date",
        MinWidth = 160,
        FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday,
    };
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
        var tiers = Tiers();
        _due.DateChanged += (_, e) => { if (!_setting) _date = e.NewDate is { } d ? DateOnly.FromDateTime(d.Date) : null; };
        Paint();

        if (!pills)
        {
            Root = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    tiers,
                    Field("Expected by", _due),
                },
            };
            return;
        }

        // Pills: the slider in a menu, and the date's quick picks over a calendar.
        _pointsMenu.Content = tiers;
        var pointsPill = PickerButton(new FontIcon { Glyph = "\uE7B8", FontSize = 13 }, _pointsLabel);
        pointsPill.Flyout = _pointsMenu;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pointsPill, "Difficulty");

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

    /// <summary>
    /// "Difficulty · 5 pt" over the slider, the tiers named under their stops. Dragging, the arrow keys or a click on
    /// a number pick a tier; the pill follows as it moves.
    /// </summary>
    private UIElement Tiers()
    {
        var p = Theme.Current;
        // The slider in Crew's colours: accent fill and thumb, the divider colour for the rest of the track.
        foreach (var key in new[] { "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                     "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed" })
            _slider.Resources[key] = Theme.B(p.Accent);
        foreach (var key in new[] { "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed", "SliderTickBarFill" })
            _slider.Resources[key] = Theme.B(p.Border);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_slider, "Difficulty");
        _slider.ValueChanged += (_, e) =>
        {
            if (_setting) return;
            Points = TaskPlan.Tiers[(int)Math.Round(e.NewValue)];
            Paint();
        };
        // A click on the thumb where it already is still picks that tier (when none was picked yet).
        _slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            if (Points is null) { Points = TaskPlan.Tiers[(int)Math.Round(_slider.Value)]; Paint(); }
        }), handledEventsToo: true);

        foreach (var t in TaskPlan.Tiers)
        {
            var label = new TextBlock { Text = t.ToString(), FontSize = 12, Width = 28, TextAlignment = TextAlignment.Center };
            var tier = t;
            label.Tapped += (_, _) => { Points = tier; Paint(); };
            _tiers.Add((t, label));
            _stops.Children.Add(label);
        }
        _slider.SizeChanged += (_, _) => PlaceStops();
        _slider.Loaded += (_, _) => PlaceStops();

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = "Difficulty", FontSize = 12, Foreground = Theme.B(p.Text2) });
        _value.Foreground = Theme.B(p.AccentText);
        Grid.SetColumn(_value, 1);
        head.Children.Add(_value);
        return new StackPanel { Width = SliderWidth, Children = { head, _slider, _stops } };
    }

    /// <summary>Each number under its stop: the thumb's centre runs from half a thumb in to half a thumb from the end.</summary>
    private void PlaceStops()
    {
        var w = _slider.ActualWidth > 0 ? _slider.ActualWidth : SliderWidth;
        var thumb = Application.Current.Resources.TryGetValue("SliderHorizontalThumbWidth", out var v) && v is double d ? d : 18;
        var step = (w - thumb) / (TaskPlan.Tiers.Length - 1);
        for (var i = 0; i < _tiers.Count; i++)
            Canvas.SetLeft(_tiers[i].Label, thumb / 2 + i * step - 14);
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
        _setting = true;
        var at = Points is { } n ? Array.IndexOf(TaskPlan.Tiers, n) : -1;
        _slider.Value = Math.Max(at, 0);
        _setting = false;
        _slider.Opacity = at < 0 ? 0.55 : 1; // nothing picked yet: the thumb waits at the start, dimmed
        foreach (var (points, label) in _tiers)
        {
            var on = points == Points;
            label.Foreground = Theme.B(on ? p.AccentText : p.Text2);
            label.FontWeight = on ? FontWeights.Bold : FontWeights.Normal;
        }
        _value.Text = Points is { } v ? $"{v} pt" : "Pick one";
        _pointsLabel.Text = Points is { } x ? $"{x} pt" : "Difficulty";
        _dueLabel.Text = _date is { } d ? NoteTokens.DueLabel(d, DateOnly.FromDateTime(DateTime.Today)) : "Expected by";
    }

    private static UIElement Field(string label, UIElement control)
    {
        var caption = new TextBlock { Text = label, FontSize = 12, Foreground = Theme.B(Theme.Current.Text2) };
        return new StackPanel { Spacing = 4, Children = { caption, control } };
    }
}
