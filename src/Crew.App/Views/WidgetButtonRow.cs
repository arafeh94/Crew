using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The buttons widgets put in one place on Crew (crew.buttons, see <see cref="ButtonPlaces"/>), drawn like the
/// component's own buttons. Every place uses this row. A click goes back to its widget as the button event, with the
/// place's payload read at click time; the row is collapsed while it has no buttons.
/// </summary>
public sealed class WidgetButtonRow
{
    private readonly string _place;
    private readonly Func<object> _payload;
    private readonly Func<WidgetButton, Action, FrameworkElement> _make;
    private readonly WidgetView? _only;
    private readonly Func<WidgetButton, bool>? _where;

    public StackPanel Root { get; }

    /// <summary>Raised after the buttons were redrawn (the title bar re-measures its drag area).</summary>
    public event Action? Changed;

    /// <param name="make">Draws one button and calls the action on click; the component's own icon button by default.</param>
    /// <param name="only">Only this widget's buttons (its own tab).</param>
    /// <param name="where">Only the buttons this row shows (an Inbox row: those for its notification's kind).</param>
    /// <param name="live">
    /// Follows widgets adding and removing buttons while on screen. Off for rows rebuilt with their component (board
    /// cards), whose owner redraws them instead.
    /// </param>
    public WidgetButtonRow(string place, Func<object> payload, Func<WidgetButton, Action, FrameworkElement>? make = null,
        WidgetView? only = null, bool live = true, double spacing = 4, Func<WidgetButton, bool>? where = null)
    {
        _place = place;
        _payload = payload;
        _make = make ?? Icon(b => IconButton(IconOf(b, 16), b.Label));
        _only = only;
        _where = where;
        Root = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        if (live)
        {
            var host = WidgetHost.Instance;
            Root.Loaded += (_, _) =>
            {
                host.ButtonsChanged -= Fill;
                host.ButtonsChanged += Fill;
                Fill();
            };
            Root.Unloaded += (_, _) => host.ButtonsChanged -= Fill;
        }
        Fill();
    }

    public void Fill()
    {
        Root.Children.Clear();
        foreach (var (view, button) in WidgetHost.Instance.Buttons(_place, _only))
            if (_where?.Invoke(button) != false) Root.Children.Add(_make(button, () => view.ClickButton(button, _payload())));
        Root.Visibility = Root.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Changed?.Invoke();
    }

    /// <summary>
    /// A widget button's icon at a size: its own path when it gave one, else its glyph. A path that doesn't parse
    /// falls back to the glyph (or a blank square when there is none). The path is drawn like Crew's own vector icons:
    /// a PathIcon in a Viewbox (a PathIcon scaled by a geometry transform drew nothing).
    /// </summary>
    public static FrameworkElement IconOf(WidgetButton b, double size)
    {
        if (b.Path is { } path)
        {
            try
            {
                var g = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry), path);
                return new Viewbox
                {
                    Width = size,
                    Height = size,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new PathIcon { Data = g },
                };
            }
            catch (Exception ex) { Log.Write($"widget button {b.Id}: path: {ex.Message}"); }
        }
        return new FontIcon { Glyph = b.Icon.Length > 0 ? b.Icon : "□", FontSize = size };
    }

    /// <summary>A widget button's icon for a menu item: its path when it gave one that parses, else its glyph.</summary>
    public static IconElement MenuIconOf(WidgetButton b)
    {
        if (b.Path is { } path)
        {
            try { return new PathIcon { Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry), path) }; }
            catch (Exception ex) { Log.Write($"widget button {b.Id}: path: {ex.Message}"); }
        }
        return new FontIcon { Glyph = b.Icon.Length > 0 ? b.Icon : "□" };
    }

    /// <summary>A <c>make</c> from a plain button maker: the click goes on the button's Click.</summary>
    public static Func<WidgetButton, Action, FrameworkElement> Icon(Func<WidgetButton, Button> button) => (w, click) =>
    {
        var b = button(w);
        b.Click += (_, _) => click();
        return b;
    };
}
