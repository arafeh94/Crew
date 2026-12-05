using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A pill (the app's dropdown button) whose menu is a slider that stops on named steps, each step's short name under
/// its stop: "Check Jira every" (30s … 1h), Difficulty (1 … 21 pt). Dragging, the arrow keys or a click on a name pick
/// a step; the pill follows as it moves. A value that isn't a step (an older setting) shows as itself until a step is
/// picked. Inline, the slider sits in the page instead (<see cref="Body"/>; the Assign action's Difficulty).
/// </summary>
public sealed class StopsPicker
{
    private const double SliderWidth = 300;
    private readonly IReadOnlyList<Stop> _stops;
    private readonly Func<int, string> _describe;
    private readonly Slider _slider;
    private readonly Canvas _names = new() { Height = 18, Width = SliderWidth };
    private readonly List<TextBlock> _labels = [];
    private readonly TextBlock _value = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _pill = new();
    private readonly string? _empty;
    private bool _setting;

    /// <summary>One step: its value, its short name under the stop ("30s"), and how the pill says it ("30 seconds").</summary>
    public sealed record Stop(int Value, string Short, string Label);

    /// <param name="describe">How a value that isn't a step reads (e.g. "Every 45 seconds").</param>
    /// <param name="empty">The pill's text before anything is picked (default "Pick one", as over the slider).</param>
    /// <param name="inline">No menu: the caller places <see cref="Body"/> in the page (the pill isn't shown).</param>
    /// <param name="placement">Where the menu opens under the pill.</param>
    public StopsPicker(string glyph, string title, IReadOnlyList<Stop> stops, Func<int, string> describe, string? empty = null,
        bool inline = false, FlyoutPlacementMode placement = FlyoutPlacementMode.BottomEdgeAlignedRight)
    {
        _stops = stops;
        _describe = describe;
        _empty = empty;
        var p = Theme.Current;
        _slider = new Slider
        {
            Minimum = 0,
            Maximum = stops.Count - 1,
            StepFrequency = 1,
            SmallChange = 1,
            LargeChange = 1,
            SnapsTo = SliderSnapsTo.StepValues,
            TickFrequency = 1,
            TickPlacement = TickPlacement.Inline,
            IsThumbToolTipEnabled = false,
            Width = SliderWidth,
        };
        // Crew's colours: accent fill and thumb, the divider colour for the rest of the track.
        foreach (var key in new[] { "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                     "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed" })
            _slider.Resources[key] = Theme.B(p.Accent);
        foreach (var key in new[] { "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed", "SliderTickBarFill" })
            _slider.Resources[key] = Theme.B(p.Border);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_slider, title);
        _slider.ValueChanged += (_, e) => { if (!_setting) Pick(_stops[(int)Math.Round(e.NewValue)].Value); };
        // A click on the thumb where it already is still picks that step (when the value wasn't a step).
        _slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            var at = _stops[(int)Math.Round(_slider.Value)].Value;
            if (Value != at) Pick(at);
        }), handledEventsToo: true);

        foreach (var s in stops)
        {
            var name = new TextBlock { Text = s.Short, FontSize = 12, Width = 34, TextAlignment = TextAlignment.Center };
            var value = s.Value;
            name.Tapped += (_, _) => Pick(value);
            _labels.Add(name);
            _names.Children.Add(name);
        }
        _slider.SizeChanged += (_, _) => PlaceNames();
        _slider.Loaded += (_, _) => PlaceNames();

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = title, FontSize = 12, Foreground = Theme.B(p.Text2) });
        _value.Foreground = Theme.B(p.AccentText);
        Grid.SetColumn(_value, 1);
        head.Children.Add(_value);

        Body = new StackPanel { Width = SliderWidth, Children = { head, _slider, _names } };
        Root = PickerButton(new FontIcon { Glyph = glyph, FontSize = 13 }, _pill);
        if (!inline) Root.Flyout = new Flyout { Placement = placement, Content = Body };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, title);
        Paint();
    }

    /// <summary>The pill; its menu holds the slider.</summary>
    public Button Root { get; }

    /// <summary>The title, the chosen step and the slider with its names: the pill's menu, or the page's (inline).</summary>
    public FrameworkElement Body { get; }

    /// <summary>The chosen value, or null before one is set.</summary>
    public int? Value { get; private set; }

    /// <summary>Raised when the lead picks a step (not when <see cref="Set"/> is called).</summary>
    public event Action<int>? Changed;

    /// <summary>Shows a value (a step, or any other as itself).</summary>
    public void Set(int? value)
    {
        Value = value;
        Paint();
    }

    private void Pick(int value)
    {
        if (Value == value) { Paint(); return; }
        Value = value;
        Paint();
        Changed?.Invoke(value);
    }

    private void Paint()
    {
        var p = Theme.Current;
        var at = Value is { } v ? _stops.ToList().FindIndex(s => s.Value == v) : -1;
        _setting = true;
        _slider.Value = at >= 0 ? at : Nearest();
        _setting = false;
        _slider.Opacity = at < 0 ? 0.55 : 1; // not a step: the thumb waits at the nearest one, dimmed
        for (var i = 0; i < _labels.Count; i++)
        {
            var on = i == at;
            _labels[i].Foreground = Theme.B(on ? p.AccentText : p.Text2);
            _labels[i].FontWeight = on ? FontWeights.Bold : FontWeights.Normal;
        }
        var text = at >= 0 ? _stops[at].Label : Value is { } x ? _describe(x) : "Pick one";
        _value.Text = text;
        _pill.Text = Value is null && _empty is not null ? _empty : text;
    }

    private int Nearest()
    {
        if (Value is not { } v) return 0;
        var best = 0;
        for (var i = 1; i < _stops.Count; i++)
            if (Math.Abs(_stops[i].Value - v) < Math.Abs(_stops[best].Value - v)) best = i;
        return best;
    }

    /// <summary>Each name under its stop: the thumb's centre runs from half a thumb in to half a thumb from the end.</summary>
    private void PlaceNames()
    {
        var w = _slider.ActualWidth > 0 ? _slider.ActualWidth : SliderWidth;
        var thumb = Application.Current.Resources.TryGetValue("SliderHorizontalThumbWidth", out var t) && t is double d ? d : 18;
        var step = (w - thumb) / Math.Max(1, _stops.Count - 1);
        for (var i = 0; i < _labels.Count; i++)
            Canvas.SetLeft(_labels[i], thumb / 2 + i * step - 17);
    }
}
