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
/// Saved to Jira as Story Points and Due date. The tier is the shared slider with named stops (<see cref="StopsPicker"/>,
/// as "Check Jira every"; click a number to jump to it). Two looks, one picker: labelled rows (the Assign action), or
/// <c>pills</c> (New issue): a Difficulty pill whose menu holds the slider, and an Expected by pill with the shared
/// due-date menu (<see cref="DueMenu"/>).
/// </summary>
public sealed class PlanPicker
{
    /// <summary>Difficulty: the tiers on the shared slider (a pill with its menu, or inline in the Assign action).</summary>
    private readonly StopsPicker _points;
    private readonly CalendarDatePicker _due = DateBox("Pick a date", minWidth: 160);
    private DateOnly? _date;
    private bool _setting;
    private readonly TextBlock _dueLabel = new();
    private readonly DueMenu _dueMenu;

    /// <param name="pills">Two pill buttons with menus (New issue) instead of labelled rows.</param>
    public PlanPicker(bool pills = false)
    {
        _points = new StopsPicker("\uE7B8", "Difficulty", [.. TaskPlan.Tiers.Select(t => new StopsPicker.Stop(t, t.ToString(), $"{t} pt"))],
            v => $"{v} pt", empty: "Difficulty", inline: !pills, placement: FlyoutPlacementMode.BottomEdgeAlignedLeft);
        _dueMenu = new DueMenu(() => _date);
        _due.DateChanged += (_, e) => { if (!_setting) _date = e.NewDate is { } d ? DateOnly.FromDateTime(d.Date) : null; };
        Paint();

        if (!pills)
        {
            Root = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    _points.Body,
                    Field("Expected by", _due),
                },
            };
            return;
        }

        // Pills: the slider in a menu, and the date's quick picks over a calendar.
        var pointsPill = _points.Root;

        _dueMenu.Picked += d => Set(Points, d);
        var duePill = PickerButton(new FontIcon { Glyph = "\uE787", FontSize = 13 }, _dueLabel);
        duePill.Flyout = _dueMenu.Flyout;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(duePill, "Expected by");
        Pills = [pointsPill, duePill];
        Root = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { pointsPill, duePill } };
    }

    public UIElement Root { get; }

    /// <summary>In pill mode: the Difficulty and Expected by pills, to sit in a row with other pills.</summary>
    public IReadOnlyList<Button> Pills { get; } = [];

    public int? Points => _points.Value;

    public DateOnly? Due => _date;

    /// <summary>What's missing or wrong, or null when the plan is ready.</summary>
    public string? Problem => TaskPlan.Problem(Points, Due, DateOnly.FromDateTime(DateTime.Today));

    /// <summary>The chosen plan; check <see cref="Problem"/> first.</summary>
    public TaskPlan Plan => new(Points!.Value, Due!.Value);

    public void Reset() => Set(null, null);

    /// <summary>Preselects a tier and date (e.g. from @5 @fri in the New issue box).</summary>
    public void Set(int? points, DateOnly? due)
    {
        _points.Set(points);
        _date = due;
        _setting = true;
        _due.Date = due is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue)) : null;
        _setting = false;
        Paint();
    }

    private void Paint()
    {
        _dueLabel.Text = _date is { } d ? NoteTokens.DueLabel(d, DateOnly.FromDateTime(DateTime.Today)) : "Expected by";
    }

}
