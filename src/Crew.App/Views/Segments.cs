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
    private readonly List<(Button Box, FontIcon Icon, TextBlock Label)> _items = [];

    /// <param name="margin">Lines the row up with the cards under it.</param>
    public Segments(IReadOnlyList<(string Glyph, string Label)> items, Thickness margin)
    {
        var row = new Grid { ColumnSpacing = 2 };
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var icon = new FontIcon { Glyph = items[i].Glyph, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = items[i].Label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var box = Style(new Button
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 6),
                MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { icon, label } },
            }, ButtonKind.Text);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, items[i].Label.Length > 0 ? items[i].Label : "Back to top");
            Hover(box, () => { if (index != Selected) { icon.Foreground = Brush("TextFillColorPrimaryBrush"); label.Foreground = icon.Foreground; } }, Paint);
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
            _items.Add((box, icon, label));
        }
        Paint();
        Root = new Border
        {
            Margin = margin,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            Background = Brush("CardBackgroundFillColorSecondaryBrush"),
            Child = row,
        };
    }

    public Border Root { get; }

    public int Selected { get; private set; }

    /// <summary>The user picked a segment (not raised by <see cref="Select"/>).</summary>
    public event Action<int>? Picked;

    /// <summary>Shows segment <paramref name="index"/> as the picked one.</summary>
    public void Select(int index)
    {
        Selected = index;
        Paint();
    }

    /// <summary>A segment's new label (a count that arrived: "Comments (4)").</summary>
    public void SetLabel(int index, string text)
    {
        _items[index].Label.Text = text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_items[index].Box, text);
    }

    private void Paint()
    {
        for (var i = 0; i < _items.Count; i++)
        {
            var (box, icon, label) = _items[i];
            var on = i == Selected;
            box.Background = on ? Brush("CardBackgroundFillColorDefaultBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            box.BorderBrush = on ? Brush("CardStrokeColorDefaultBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var fg = Brush(on ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            icon.Foreground = fg;
            label.Foreground = fg;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(box, on ? "Current" : "");
        }
    }
}
