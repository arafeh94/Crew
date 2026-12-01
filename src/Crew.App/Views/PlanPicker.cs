using Crew.App.Services;
using Crew.Core.Issues;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Difficulty tier (1 2 3 5 8 13 21) and expected completion date for a task being handed out.
/// Saved to Jira as Story Points and Due date.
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

    public PlanPicker()
    {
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
            b.Click += (_, _) => { Points = Points == p ? null : p; Paint(); };
            _tiers.Add((p, b));
            row.Children.Add(b);
        }
        Paint();

        Root = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Field("Difficulty", row),
                Field("Expected by", _due),
            },
        };
    }

    public UIElement Root { get; }

    public int? Points { get; private set; }

    public DateOnly? Due => _due.Date is { } d ? DateOnly.FromDateTime(d.Date) : null;

    /// <summary>What's missing or wrong, or null when the plan is ready.</summary>
    public string? Problem => TaskPlan.Problem(Points, Due, DateOnly.FromDateTime(DateTime.Today));

    /// <summary>The chosen plan; check <see cref="Problem"/> first.</summary>
    public TaskPlan Plan => new(Points!.Value, Due!.Value);

    public void Reset() => Set(null, null);

    /// <summary>Preselects a tier and date (e.g. from @5 @3days in the New issue box).</summary>
    public void Set(int? points, DateOnly? due)
    {
        Points = points;
        _due.Date = due is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue)) : null;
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
    }

    private static UIElement Field(string label, UIElement control)
    {
        var caption = Text(label, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        return new StackPanel { Spacing = 4, Children = { caption, control } };
    }
}
