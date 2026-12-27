using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The segmented control: a row of equal segments (icon and label; one with no label is only as wide as its icon),
/// the picked one raised like a card. One look for every row of tabs in Crew: <see cref="WindowHelpers.SectionTabs"/>
/// (jump to a section of a scrolling column, Home's right column), the issue page's tabs (each shows its own
/// content), the Marketplace's categories. A label is never cut: when they don't all fit, each segment is as wide as
/// its label and the row scrolls sideways (<see cref="WindowHelpers.SidewaysScroll"/>: the wheel, touch, Tab), the
/// side that has more fading out, and the picked segment is kept in sight. Segments are buttons: Tab reaches each
/// one, Enter or Space picks it.
/// </summary>
public sealed class Segments
{
    /// <summary>A segment and its own brushes: put in its resources once (WinUI refuses a second set), recoloured after.</summary>
    private sealed record Item(Button Box, FontIcon Icon, TextBlock Label,
        Microsoft.UI.Xaml.Media.SolidColorBrush Bg, Microsoft.UI.Xaml.Media.SolidColorBrush BgHover,
        Microsoft.UI.Xaml.Media.SolidColorBrush Fg, Microsoft.UI.Xaml.Media.SolidColorBrush FgHover,
        Microsoft.UI.Xaml.Media.SolidColorBrush Border);

    /// <summary>How wide the fade at a scrolled row's edge is, and the room the picked segment keeps from that edge.</summary>
    private const double Fade = 24;

    private readonly List<Item> _items = [];
    private readonly Grid _row;
    private readonly ScrollViewer _scroll;
    private readonly Border _fadeLeft;
    private readonly Border _fadeRight;

    /// <param name="margin">Lines the row up with the cards under it.</param>
    /// <param name="iconsOnly">Icons without their labels (the file view's Preview · Code · Editor): each label is the
    /// segment's name, shown on a long hover.</param>
    /// <param name="marks">Something before a segment's label in place of an icon (a repository's letters).</param>
    public Segments(IReadOnlyList<(string Glyph, string Label)> items, Thickness margin, bool iconsOnly = false, IReadOnlyList<FrameworkElement?>? marks = null)
    {
        var p = Crew.App.Services.Theme.Current;
        _row = new Grid { ColumnSpacing = 2 };
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            // No Foreground of their own: they take the button's, which follows hover and the picked state.
            var icon = new FontIcon { Glyph = items[i].Glyph, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = items[i].Label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var box = new Button
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 6),
                MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                // The keyboard's focus ring inside the segment: the row's scroller would cut one drawn around it.
                FocusVisualMargin = new Thickness(0),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { icon, label } },
            };
            var item = new Item(box, icon, label, Hex(p.Card, 0), Hex(p.Card), Hex(p.Text2), Hex(p.Text1), Hex(p.Card, 0));
            // Pressed: the hover colour (a press doesn't flash another one); the border changes with the picked state only.
            Paint(box, item.Bg, item.BgHover, item.BgHover, item.Fg, item.FgHover, item.Border, item.Border);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, items[i].Label.Length > 0 ? items[i].Label : "Back to top");
            box.Click += (_, _) =>
            {
                Select(index);
                Picked?.Invoke(index);
            };
            if (marks?[i] is { } mark) ((StackPanel)box.Content).Children.Insert(0, mark);
            if (items[i].Glyph.Length == 0) icon.Visibility = Visibility.Collapsed; // a label-only segment
            // No label = an icon-only segment (the "back to top" arrow): as narrow as its icon.
            var bare = iconsOnly || items[i].Label.Length == 0;
            if (bare) { label.Visibility = Visibility.Collapsed; box.Padding = new Thickness(12, 5, 12, 6); }
            if (iconsOnly && items[i].Label.Length > 0) Hint(box, items[i].Label);
            _row.ColumnDefinitions.Add(new ColumnDefinition { Width = bare ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(box, i);
            _row.Children.Add(box);
            _items.Add(item);
        }
        Repaint();
        _scroll = SidewaysScroll(_row);
        _fadeLeft = FadeEdge(p.Page, left: true);
        _fadeRight = FadeEdge(p.Page, left: false);
        Root = new Border
        {
            Margin = margin,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Crew.App.Services.Theme.B(p.Border),
            Background = Crew.App.Services.Theme.B(p.Page),
            Child = new Grid { Children = { _scroll, _fadeLeft, _fadeRight } },
        };
        _scroll.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) Balance(); };
        _scroll.ViewChanged += (_, _) => ShowFades();
        _row.SizeChanged += (_, _) => ShowFades();
        // Tab onto a segment out of sight: WinUI scrolls it in; clear of the fade too, not just to the edge under it.
        _row.BringIntoViewRequested += (_, e) =>
        {
            var r = e.TargetRect;
            if (r.IsEmpty || double.IsInfinity(r.Width) || double.IsInfinity(r.X)) return;
            e.TargetRect =new Windows.Foundation.Rect(r.X - Fade, r.Y, r.Width + 2 * Fade, r.Height);
        };
    }

    /// <summary>
    /// Fits the segments to the row. Equal segments when every label fits its share; in a narrower row each takes room
    /// in proportion to its label, so "Comments" and "History (1)" aren't cut while "Git" has room to spare; when even
    /// that doesn't fit (the Marketplace's eight categories in a narrow list), each is as wide as its label and the row
    /// scrolls.
    /// </summary>
    private void Balance()
    {
        var view = _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : _scroll.ActualWidth;
        if (view <= 0) return;
        var needs = _items.Select(it => FeedRow.MeasuredWidth(it.Box.Content as UIElement ?? it.Label) + it.Box.Padding.Left + it.Box.Padding.Right + 2).ToList();
        var shown = Enumerable.Range(0, _items.Count).Where(i => _items[i].Box.Visibility == Visibility.Visible).ToList();
        var labelled = shown.Where(i => _items[i].Label.Visibility == Visibility.Visible).ToList();
        if (labelled.Count == 0)
        {
            // Icons only (the file view's Preview · Code · Editor): nothing stretches, so the row is as wide as its icons.
            // A width kept from before would leave a hidden segment's room empty.
            if (!double.IsNaN(_row.Width)) _row.Width = double.NaN;
            _scroll.DispatcherQueue.TryEnqueue(ShowFades);
            return;
        }
        var spacing = _row.ColumnSpacing * Math.Max(0, shown.Count - 1);
        var fits = shown.Sum(i => needs[i]) + spacing <= view + 0.5;
        if (fits && labelled.Count > 0)
        {
            var share = (view - spacing - shown.Except(labelled).Sum(i => needs[i])) / labelled.Count;
            var equal = labelled.All(i => needs[i] <= share);
            foreach (var i in labelled) SetWidth(i, new GridLength(equal ? 1 : needs[i], GridUnitType.Star));
        }
        else foreach (var i in labelled) SetWidth(i, GridLength.Auto);
        // Fitting, the row is exactly the scroller's width (its shares are of that); scrolling, it's as wide as its labels.
        if (fits ? _row.Width != view : !double.IsNaN(_row.Width)) _row.Width = fits ? view : double.NaN;
        // Once laid out again: keep the picked segment in sight and fade the side that has more.
        _scroll.DispatcherQueue.TryEnqueue(() =>
        {
            Reveal(animate: false);
            ShowFades();
        });
    }

    private void SetWidth(int item, GridLength width)
    {
        var definition = _row.ColumnDefinitions[Grid.GetColumn(_items[item].Box)];
        if (definition.Width != width) definition.Width = width;
    }

    /// <summary>
    /// Shows or hides a segment (one that doesn't apply to what's on screen: the file view's Editor for a type that has
    /// none). The shown ones close up: a hidden one leaves no gap.
    /// </summary>
    public void SetShown(int index, bool shown)
    {
        var box = _items[index].Box;
        if (box.Visibility == Visibility.Visible == shown) return;
        box.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        // A column per shown segment only: a hidden one's column would still take the row's spacing.
        _row.ColumnDefinitions.Clear();
        foreach (var it in _items.Where(it => it.Box.Visibility == Visibility.Visible))
        {
            Grid.SetColumn(it.Box, _row.ColumnDefinitions.Count);
            _row.ColumnDefinitions.Add(new ColumnDefinition { Width = it.Label.Visibility == Visibility.Visible ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        }
        Balance();
    }

    /// <summary>
    /// Holds the row to a fixed height, for a strip of tool buttons (<see cref="WindowHelpers.ToolSize"/>): the segments
    /// fill it and centre their icon and label, so showing or hiding the row (the file view's Preview · Code) never
    /// changes the strip's height.
    /// </summary>
    public void FitHeight(double height)
    {
        Root.Height = height;
        Root.Padding = new Thickness(2);
        foreach (var it in _items)
        {
            var side = it.Label.Visibility == Visibility.Visible ? 8 : 12;
            it.Box.Padding = new Thickness(side, 0, side, 0);
            it.Box.VerticalAlignment = VerticalAlignment.Stretch;
            it.Box.VerticalContentAlignment = VerticalAlignment.Center;
        }
        Balance(); // the side padding is part of each segment's measured width
    }

    /// <summary>Scrolls the row (only the row: not the page around it) to show the picked segment whole, clear of the fades.</summary>
    private void Reveal(bool animate)
    {
        var over = _scroll.ExtentWidth - _scroll.ViewportWidth;
        if (over <= 1 || Selected < 0 || Selected >= _items.Count || !_row.IsLoaded) return;
        var box = _items[Selected].Box;
        if (box.ActualWidth <= 0) return;
        var left = box.TransformToVisual(_row).TransformPoint(default).X;
        var right = left + box.ActualWidth;
        var from = _scroll.HorizontalOffset;
        var to = left - Fade < from ? left - Fade
            : right + Fade > from + _scroll.ViewportWidth ? right + Fade - _scroll.ViewportWidth
            : from;
        to = Math.Clamp(to, 0, over);
        if (Math.Abs(to - from) > 0.5) _scroll.ChangeView(to, null, null, disableAnimation: !animate);
    }

    /// <summary>The fades show only on a side the row goes on past: a segment cut there reads as "more", not as clipped.</summary>
    private void ShowFades()
    {
        var over = _scroll.ExtentWidth - _scroll.ViewportWidth;
        var x = _scroll.HorizontalOffset;
        _fadeLeft.Visibility = over > 1 && x > 1 ? Visibility.Visible : Visibility.Collapsed;
        _fadeRight.Visibility = over > 1 && x < over - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The row's own colour at the edge, clear inward. One smooth fade (not a repeating one: those dim the page).</summary>
    private static Border FadeEdge(string page, bool left) => new()
    {
        Width = Fade,
        HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
        Background = new Microsoft.UI.Xaml.Media.LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(left ? 1 : 0, 0.5),
            EndPoint = new Windows.Foundation.Point(left ? 0 : 1, 0.5),
            GradientStops =
            {
                new Microsoft.UI.Xaml.Media.GradientStop { Color = Color(page, 0), Offset = 0 },
                new Microsoft.UI.Xaml.Media.GradientStop { Color = Color(page), Offset = 1 },
            },
        },
    };

    public Border Root { get; }

    public int Selected { get; private set; }

    /// <summary>The user picked a segment (not raised by <see cref="Select"/>).</summary>
    public event Action<int>? Picked;

    /// <summary>Shows segment <paramref name="index"/> as the picked one (and scrolls a scrolling row to it).</summary>
    public void Select(int index)
    {
        Selected = index;
        Repaint();
        Reveal(animate: true);
    }

    /// <summary>Puts the keyboard on the picked segment.</summary>
    public void Focus() => _items[Selected].Box.Focus(FocusState.Programmatic);

    /// <summary>A segment's new label (a count that arrived: "Comments (4)").</summary>
    public void SetLabel(int index, string text)
    {
        if (_items[index].Label.Text == text) return;
        _items[index].Label.Text = text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_items[index].Box, text);
        Balance(); // a count can make a label outgrow its share
    }

    /// <summary>
    /// The picked segment raised (the card colour, a border, primary text), the others clear with secondary text that
    /// lights on hover. Only the segments' own brushes change colour: the hover and pressed states stay WinUI's, so they
    /// can't leave a segment painted wrong.
    /// </summary>
    private void Repaint()
    {
        var p = Crew.App.Services.Theme.Current;
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var on = i == Selected;
            it.Bg.Color = Color(p.Card, on ? (byte)255 : (byte)0);
            it.BgHover.Color = Color(on ? p.Card : p.Card2);
            it.Fg.Color = Color(on ? p.Text1 : p.Text2);
            it.Border.Color = Color(p.Border, on ? (byte)255 : (byte)0);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(it.Box, on ? "Current" : "");
        }
    }

    private static Windows.UI.Color Color(string hex, byte alpha = 255)
    {
        var c = Crew.App.Services.Theme.Parse(hex);
        return Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B);
    }
}
