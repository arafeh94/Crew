using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Someone's state on the Teams time clock (Shifts), drawn one way everywhere: the clock's rows and chips, and chat
/// (each face in the chat list, a conversation's header, the details' members). In is the success green, a break the
/// warning yellow, out a hollow grey ring.
/// </summary>
internal static class Presence
{
    /// <summary>Pause: on a break (the clock's own Start break icon).</summary>
    public const string BreakGlyph = "\uE769";

    public static string StateColor(ClockState s) => s switch
    {
        ClockState.In => Theme.Current.Success,
        ClockState.Break => Theme.Current.Warning,
        _ => Theme.Current.Text3,
    };

    /// <summary>The state in a word or two, for screen readers ("online", "on break", "offline").</summary>
    public static string Words(ClockState s) => s switch
    {
        ClockState.In => "online",
        ClockState.Break => "on break",
        _ => "offline",
    };

    /// <summary>
    /// The marker before a name: a filled dot (in), a pause (on a break), a hollow ring (out, in
    /// <paramref name="outStroke"/> when given).
    /// </summary>
    public static FrameworkElement Marker(ClockState s, string? outStroke = null)
    {
        var color = StateColor(s);
        FrameworkElement marker = s switch
        {
            ClockState.Break => new FontIcon { Glyph = BreakGlyph, FontSize = 11, Foreground = Theme.B(color) },
            ClockState.In => new Ellipse { Width = 9, Height = 9, Fill = Theme.B(color) },
            _ => new Ellipse { Width = 9, Height = 9, Stroke = Theme.B(outStroke ?? color), StrokeThickness = 1.5 },
        };
        marker.VerticalAlignment = VerticalAlignment.Center;
        marker.HorizontalAlignment = HorizontalAlignment.Center;
        return marker;
    }

    /// <summary>A small dot before a line of words (a chat's "Online · Office since 9:12"): the state's colour, hollow when out.</summary>
    public static Ellipse Dot(double size = 7) => new() { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Paints a <see cref="Dot"/> for a state; none hides it.</summary>
    public static void PaintDot(Ellipse dot, ClockState? s)
    {
        dot.Visibility = s is null ? Visibility.Collapsed : Visibility.Visible;
        if (s is not { } state) return;
        var brush = Theme.B(StateColor(state));
        dot.Fill = state == ClockState.Out ? null : brush;
        dot.Stroke = state == ClockState.Out ? brush : null;
        dot.StrokeThickness = state == ClockState.Out ? 1.5 : 0;
    }
}

/// <summary>
/// A person's face (their initials) with their clock state as a dot on its bottom right, ringed in the colour behind
/// it; no dot when the clock doesn't have them. Kept: <see cref="Show"/> changes the dot in place.
/// </summary>
internal sealed class PresenceFace
{
    private readonly Grid _root;
    private readonly Border _dot;
    private readonly Border _core;
    private readonly double _size;
    private string? _name;
    private ClockState? _state;

    public PresenceFace(string? name, double size, string behind)
    {
        _size = size;
        _name = name;
        var d = Math.Round(Math.Max(9, size * 0.3));
        _core = new Border { CornerRadius = new CornerRadius(d / 2) };
        _dot = new Border
        {
            Width = d,
            Height = d,
            CornerRadius = new CornerRadius(d / 2),
            Padding = new Thickness(2),
            Background = Theme.B(behind),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -1, -1),
            Child = _core,
            Visibility = Visibility.Collapsed,
        };
        _root = new Grid { Width = size, Height = size, Children = { Avatar(name, size), _dot } };
        Name();
    }

    public FrameworkElement Root => _root;

    /// <summary>The state from the clock; null (not on the clock) hides the dot.</summary>
    public void Show(TeamClock? clock)
    {
        var state = clock?.State;
        if (state == _state) return;
        _state = state;
        _dot.Visibility = state is null ? Visibility.Collapsed : Visibility.Visible;
        if (state is { } s)
        {
            var color = Theme.B(Presence.StateColor(s));
            _core.Background = s == ClockState.Out ? null : color;
            _core.BorderBrush = s == ClockState.Out ? color : null;
            _core.BorderThickness = new Thickness(s == ClockState.Out ? 1.5 : 0);
        }
        Name();
    }

    /// <summary>Another name (a chat's other person changed): new initials.</summary>
    public void Rename(string? name)
    {
        if (name == _name) return;
        _name = name;
        _root.Children[0] = Avatar(name, _size);
        Name();
    }

    /// <summary>The dot's ring follows the colour behind the face (a row lit on hover or picked).</summary>
    public void Behind(string color) => _dot.Background = Theme.B(color);

    private void Name() =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_root, (_name ?? "") + (_state is { } s ? ", " + Presence.Words(s) : ""));
}

/// <summary>
/// A group's look: two members' smaller faces offset diagonally inside the face's square, the first at its top left,
/// the second at its bottom right over it, ringed in the colour behind. Both stay inside the square, and the second
/// covers only the first's corner, so neither's initials are cut.
/// </summary>
internal sealed class GroupFaces
{
    private const double Ring = 2;
    private readonly Grid _root;
    private readonly Border _back;
    private readonly Border _front;
    private readonly double _face;
    private (string?, string?) _names;

    public GroupFaces(IReadOnlyList<ChatPerson> members, double size, string behind)
    {
        _face = Math.Round(size * 0.58);
        _back = new Border { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _front = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(Ring),
            CornerRadius = new CornerRadius(_face / 2 + Ring),
            Background = Theme.B(behind),
            Margin = new Thickness(0, 0, -Ring, -Ring), // the ring may pass the square; the face itself ends at its edge
        };
        _root = new Grid { Width = size, Height = size, Children = { _back, _front } };
        Show(members);
    }

    public FrameworkElement Root => _root;

    /// <summary>The first two members (new initials only when they changed).</summary>
    public void Show(IReadOnlyList<ChatPerson> members)
    {
        var names = (members.ElementAtOrDefault(0)?.Name, members.ElementAtOrDefault(1)?.Name);
        if (names == _names && _back.Child is not null) return;
        _names = names;
        _back.Child = Avatar(names.Item1, _face);
        _front.Child = Avatar(names.Item2 ?? "+", _face);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_root, string.Join(", ", members.Select(m => m.Name)));
    }

    /// <summary>The front face's ring follows the colour behind it.</summary>
    public void Behind(string color) => _front.Background = Theme.B(color);
}
