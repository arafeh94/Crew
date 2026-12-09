using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The segmented control: a row of equal segments (icon and label; one with no label is only as wide as its icon),
/// the picked one raised like a card. One look for every row of tabs in Crew: <see cref="WindowHelpers.SectionTabs"/>
/// (jump to a section of a scrolling column, Home's right column) and the issue page's tabs (each shows its own
/// content). Segments are buttons: Tab reaches each one, Enter or Space picks it.
/// </summary>
public sealed class Segments
{
    /// <summary>A segment and its own brushes: put in its resources once (WinUI refuses a second set), recoloured after.</summary>
    private sealed record Item(Button Box, FontIcon Icon, TextBlock Label,
        Microsoft.UI.Xaml.Media.SolidColorBrush Bg, Microsoft.UI.Xaml.Media.SolidColorBrush BgHover,
        Microsoft.UI.Xaml.Media.SolidColorBrush Fg, Microsoft.UI.Xaml.Media.SolidColorBrush FgHover,
        Microsoft.UI.Xaml.Media.SolidColorBrush Border);

    private readonly List<Item> _items = [];

    /// <param name="margin">Lines the row up with the cards under it.</param>
    public Segments(IReadOnlyList<(string Glyph, string Label)> items, Thickness margin)
    {
        var p = Crew.App.Services.Theme.Current;
        var row = new Grid { ColumnSpacing = 2 };
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            // No Foreground of their own: they take the button's, which follows hover and the picked state.
            var icon = new FontIcon { Glyph = items[i].Glyph, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = items[i].Label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var box = new Button
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 6),
                MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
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
            if (items[i].Glyph.Length == 0) icon.Visibility = Visibility.Collapsed; // a label-only segment
            // No label = an icon-only segment (the "back to top" arrow): as narrow as its icon.
            if (items[i].Label.Length == 0) { label.Visibility = Visibility.Collapsed; box.Padding = new Thickness(12, 5, 12, 6); }
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = items[i].Label.Length == 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(box, i);
            row.Children.Add(box);
            _items.Add(item);
        }
        Repaint();
        Root = new Border
        {
            Margin = margin,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Crew.App.Services.Theme.B(p.Border),
            Background = Crew.App.Services.Theme.B(p.Page),
            Child = row,
        };
        _row = row;
        row.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) Balance(); };
    }

    private readonly Grid _row;

    /// <summary>
    /// Equal segments when every label fits its share; in a narrow row (the issue in Home's side panel) each takes room
    /// in proportion to its label instead, so "Comments" and "History (1)" aren't cut while "Git" has room to spare.
    /// </summary>
    private void Balance()
    {
        var labelled = _items.Select((it, i) => (it, i)).Where(x => x.it.Label.Visibility == Visibility.Visible).ToList();
        if (labelled.Count == 0 || _row.ActualWidth <= 0) return;
        var needs = labelled.Select(x => FeedRow.MeasuredWidth(x.it.Box.Content as UIElement ?? x.it.Label) + x.it.Box.Padding.Left + x.it.Box.Padding.Right + 2).ToList();
        var others = _items.Where(it => it.Label.Visibility != Visibility.Visible).Sum(it => it.Box.ActualWidth);
        var share = (_row.ActualWidth - others - _row.ColumnSpacing * (_items.Count - 1)) / labelled.Count;
        var equal = needs.All(n => n <= share);
        for (var k = 0; k < labelled.Count; k++)
        {
            var width = new GridLength(equal ? 1 : needs[k], GridUnitType.Star);
            var column = _row.ColumnDefinitions[labelled[k].i];
            if (column.Width != width) column.Width = width;
        }
    }

    public Border Root { get; }

    public int Selected { get; private set; }

    /// <summary>The user picked a segment (not raised by <see cref="Select"/>).</summary>
    public event Action<int>? Picked;

    /// <summary>Shows segment <paramref name="index"/> as the picked one.</summary>
    public void Select(int index)
    {
        Selected = index;
        Repaint();
    }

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
