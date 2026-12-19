using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The look of a box you type to an agent in, the same for each: the widget builder's start (<see cref="WidgetComposer"/>)
/// and the ask bar of every agent page (<see cref="AgentBar"/>: Ask Claude, a widget, Self heal, Idea!). A prompt with no
/// box of its own inside a rounded frame, which takes an accent border and a soft accent ring while you type in it; and
/// round chips for what the agent works with.
/// </summary>
internal static class ComposerKit
{
    private static readonly string[] ClearKeys =
        ["TextControlBackgroundFocused", "TextControlBackgroundPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver", "TextControlBorderBrush"];

    /// <summary>The prompt: no box of its own (the frame is its box), <paramref name="minLines"/> lines tall, growing to <paramref name="maxLines"/>.</summary>
    public static TextBox Prompt(string placeholder, double fontSize, double lineHeight, int minLines, int maxLines)
    {
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var box = new TextBox
        {
            PlaceholderText = placeholder,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = fontSize,
            BorderThickness = new Thickness(0),
            Background = clear,
            Padding = new Thickness(4, 2, 4, 2),
            MinHeight = minLines * lineHeight + 8,
            MaxHeight = maxLines * lineHeight + 8,
        };
        foreach (var key in ClearKeys) box.Resources[key] = clear;
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        return box;
    }

    /// <summary>
    /// The rounded frame around <paramref name="content"/>, on <paramref name="background"/>: while
    /// <paramref name="prompt"/> has focus, an accent border and a soft accent ring <paramref name="ring"/> wide outside
    /// it. Returns the ring (the element to place: it keeps the ring's room when it's off) and the box inside it.
    /// </summary>
    public static (Border Ring, Border Box) Frame(UIElement content, TextBox prompt, string background, double radius, Thickness padding, double ring)
    {
        var p = Theme.Current;
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var box = new Border
        {
            Background = Theme.B(background),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(radius),
            Padding = padding,
            Child = content,
        };
        var outer = new Border { CornerRadius = new CornerRadius(radius + ring), Padding = new Thickness(ring), Background = clear, Child = box };
        prompt.GotFocus += (_, _) => { box.BorderBrush = Theme.B(p.Accent); outer.Background = Theme.Soft(p.Accent); };
        prompt.LostFocus += (_, _) => { box.BorderBrush = Theme.B(p.Border); outer.Background = clear; };
        return (outer, box);
    }

    /// <summary>
    /// A round chip: outlined (+ Jira), filled (an example), or accent-filled (what the agent works with: a context
    /// added or picked, a mode turned on); with <paramref name="glyph"/> an icon before the text. <paramref name="small"/>:
    /// the ask bar's size.
    /// </summary>
    public static Button Chip(string text, bool filled = false, bool accent = false, string? glyph = null, bool small = false) =>
        MakeChip(text, glyph is null ? null : new FontIcon { Glyph = glyph, FontSize = small ? 12 : 13 }, filled, accent, small);

    /// <summary>A <see cref="Chip(string, bool, bool, string?, bool)"/> with a drawn icon (Claude's mark on a follow-up), sized by the caller.</summary>
    public static Button Chip(string text, UIElement icon, bool filled = false, bool accent = false, bool small = false) =>
        MakeChip(text, icon, filled, accent, small);

    private static Button MakeChip(string text, UIElement? icon, bool filled, bool accent, bool small)
    {
        var label = new TextBlock { Text = text, FontSize = small ? 12 : 13, VerticalAlignment = VerticalAlignment.Center };
        if (icon is FrameworkElement f) f.VerticalAlignment = VerticalAlignment.Center;
        var b = new Button
        {
            Content = icon is null ? label : new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = small ? 5 : 6,
                Children = { icon, label },
            },
            Padding = small ? new Thickness(10, 3, 11, 4) : new Thickness(14, 6, 14, 7),
            MinHeight = 0,
            CornerRadius = new CornerRadius(small ? 13 : 16),
            BorderThickness = new Thickness(1),
        };
        PaintChip(b, filled, accent);
        return b;
    }

    /// <summary>Changes a <see cref="Chip"/>'s words, and its icon if it was made with one, in place.</summary>
    public static void SetChip(Button chip, string? glyph, string text)
    {
        if (chip.Content is TextBlock alone) alone.Text = text;
        else if (chip.Content is StackPanel { Children: [var icon, TextBlock label] })
        {
            if (glyph is not null && icon is FontIcon font) font.Glyph = glyph;
            label.Text = text;
        }
    }

    /// <summary>A mode chip (Self heal, Idea!): accent-filled while picked, outlined otherwise.</summary>
    public static void PaintChip(Button b, bool selected) => PaintChip(b, filled: false, accent: selected);

    public static void PaintChip(Button b, bool filled, bool accent)
    {
        var p = Theme.Current;
        var bg = accent ? Theme.Soft(p.Accent) : filled ? Theme.B(p.Card2) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var hover = accent ? Theme.B(p.Accent, 0x55) : Theme.B(p.Card2);
        var fg = Theme.B(accent ? p.AccentText : p.Text1);
        var border = accent || filled ? bg : Theme.B(p.Border);
        Paint(b, bg, hover, hover, fg, fg, border, accent ? Theme.B(p.Accent) : Theme.B(p.Text3));
    }
}
